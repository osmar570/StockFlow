using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using StockFlow.Application;

namespace StockFlow.IntegrationTests;

[Collection(IntegrationCollection.Name)]
public class HttpPipelineIntegrationTests
{
    // Valid 1x1 transparent PNG
    private static readonly byte[] ValidPng1x1 = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    private readonly IntegrationTestFixture _fixture;

    public HttpPipelineIntegrationTests(IntegrationTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task AuthAndRbac_Enforces401ForAnonymous_403ForCustomer_And200ForAdmin()
    {
        using var anonClient = _fixture.CreateClient();

        // Public catalog & health endpoints are accessible anonymously
        using (var productsResp = await anonClient.GetAsync("/api/products"))
            Assert.Equal(HttpStatusCode.OK, productsResp.StatusCode);

        // Protected Admin endpoints return 401 when unauthenticated
        using (var dashResp = await anonClient.GetAsync("/api/dashboard"))
            Assert.Equal(HttpStatusCode.Unauthorized, dashResp.StatusCode);

        using (var usersResp = await anonClient.GetAsync("/api/users"))
            Assert.Equal(HttpStatusCode.Unauthorized, usersResp.StatusCode);

        // Customer JWT gets 403 Forbidden on Admin-only endpoints, 200 on own profile/orders
        var customer = await _fixture.RegisterCustomerAsync("rbac");
        using var customerClient = _fixture.CreateAuthenticatedClient(customer.Token);

        using (var meResp = await customerClient.GetAsync("/api/auth/me"))
            Assert.Equal(HttpStatusCode.OK, meResp.StatusCode);

        using (var dashCustomerResp = await customerClient.GetAsync("/api/dashboard"))
            Assert.Equal(HttpStatusCode.Forbidden, dashCustomerResp.StatusCode);

        using (var createProdCustomerResp = await customerClient.PostAsJsonAsync(
            "/api/products",
            new CreateProductRequest("Forbidden", "FORB-1", "Accessories", 10m, 5, 1)))
            Assert.Equal(HttpStatusCode.Forbidden, createProdCustomerResp.StatusCode);

        // Admin JWT gets 200 OK on Admin-only endpoints
        var admin = await _fixture.LoginAsAdminAsync();
        using var adminClient = _fixture.CreateAuthenticatedClient(admin.Token);

        using (var dashAdminResp = await adminClient.GetAsync("/api/dashboard"))
            Assert.Equal(HttpStatusCode.OK, dashAdminResp.StatusCode);

        using (var usersAdminResp = await adminClient.GetAsync("/api/users"))
            Assert.Equal(HttpStatusCode.OK, usersAdminResp.StatusCode);
    }

    [Fact]
    public async Task MultipartImageUpload_EnforcesRoleAndMagicBytes_AndServesUploadedPng()
    {
        var customer = await _fixture.RegisterCustomerAsync("uploadcust");
        using var customerClient = _fixture.CreateAuthenticatedClient(customer.Token);

        // Customer cannot upload product images (403)
        using (var custUpload = await UploadFileAsync(customerClient, "sample.png", ValidPng1x1, "image/png"))
            Assert.Equal(HttpStatusCode.Forbidden, custUpload.StatusCode);

        var admin = await _fixture.LoginAsAdminAsync();
        using var adminClient = _fixture.CreateAuthenticatedClient(admin.Token);

        // Spoofed HTML disguised as .jpg -> 400 BadRequest
        using (var htmlSpoof = await UploadFileAsync(adminClient, "evil.jpg", Encoding.UTF8.GetBytes("<script>alert(1)</script>"), "image/jpeg"))
            Assert.Equal(HttpStatusCode.BadRequest, htmlSpoof.StatusCode);

        // PNG bytes disguised as .jpg -> 400 BadRequest
        using (var mismatch = await UploadFileAsync(adminClient, "fake.jpg", ValidPng1x1, "image/jpeg"))
            Assert.Equal(HttpStatusCode.BadRequest, mismatch.StatusCode);

        // Valid PNG upload -> 200 OK & downloadable byte-for-byte from returned imageUrl
        using var validResp = await UploadFileAsync(adminClient, "valid.png", ValidPng1x1, "image/png");
        Assert.Equal(HttpStatusCode.OK, validResp.StatusCode);

        var payload = await validResp.Content.ReadFromJsonAsync<UploadImageResponse>();
        Assert.NotNull(payload);
        Assert.StartsWith("/uploads/", payload!.ImageUrl, StringComparison.Ordinal);
        Assert.Equal("image/png", payload.ContentType);

        using var anonClient = _fixture.CreateClient();
        using var downloadedResp = await anonClient.GetAsync(payload.ImageUrl);
        Assert.Equal(HttpStatusCode.OK, downloadedResp.StatusCode);
        var downloadedBytes = await downloadedResp.Content.ReadAsByteArrayAsync();
        Assert.Equal(ValidPng1x1, downloadedBytes);
    }

    [Fact]
    public async Task CheckoutHttpPipeline_SupportsIdempotencyKeyReplay_ConflictDetection_AndPaymentConfirmation()
    {
        var admin = await _fixture.LoginAsAdminAsync();
        using var adminClient = _fixture.CreateAuthenticatedClient(admin.Token);

        var sku = $"CHK-{Guid.NewGuid():N}"[..16];
        using var createProdResp = await adminClient.PostAsJsonAsync(
            "/api/products",
            new CreateProductRequest("Checkout Widget", sku, "Accessories", 89.90m, 5, 1));
        Assert.Equal(HttpStatusCode.Created, createProdResp.StatusCode);
        var product = (await createProdResp.Content.ReadFromJsonAsync<ProductDto>())!;

        var customer = await _fixture.RegisterCustomerAsync("buyer");
        using var customerClient = _fixture.CreateAuthenticatedClient(customer.Token);

        // 1. Initiate checkout with Idempotency-Key
        var idempotencyKey = $"it-chk-{Guid.NewGuid():N}";
        var checkoutReq = new InitiateCheckoutRequest("Pix", [new CreateOrderItemRequest(product.Id, 2)]);

        CheckoutResponseDto firstCheckout;
        using (var req1 = new HttpRequestMessage(HttpMethod.Post, "/api/checkout/initiate")
        {
            Content = JsonContent.Create(checkoutReq)
        })
        {
            req1.Headers.Add("Idempotency-Key", idempotencyKey);
            using var resp1 = await customerClient.SendAsync(req1);
            Assert.Equal(HttpStatusCode.Created, resp1.StatusCode);
            Assert.False(resp1.Headers.Contains("X-Idempotent-Replayed"));
            firstCheckout = (await resp1.Content.ReadFromJsonAsync<CheckoutResponseDto>())!;
            Assert.Equal("AwaitingPayment", firstCheckout.Order.Status);
        }

        // 2. Replay same Idempotency-Key + same payload -> same OrderId, X-Idempotent-Replayed: true, no double stock hold
        using (var req2 = new HttpRequestMessage(HttpMethod.Post, "/api/checkout/initiate")
        {
            Content = JsonContent.Create(checkoutReq)
        })
        {
            req2.Headers.Add("Idempotency-Key", idempotencyKey);
            using var resp2 = await customerClient.SendAsync(req2);
            Assert.Equal(HttpStatusCode.Created, resp2.StatusCode);
            Assert.True(resp2.Headers.TryGetValues("X-Idempotent-Replayed", out var vals) && vals.Contains("true"));
            var replayed = (await resp2.Content.ReadFromJsonAsync<CheckoutResponseDto>())!;
            Assert.Equal(firstCheckout.Order.Id, replayed.Order.Id);
        }

        // 3. Reusing same Idempotency-Key with different payload -> 409 Conflict
        using (var req3 = new HttpRequestMessage(HttpMethod.Post, "/api/checkout/initiate")
        {
            Content = JsonContent.Create(new InitiateCheckoutRequest("Boleto", [new CreateOrderItemRequest(product.Id, 1)]))
        })
        {
            req3.Headers.Add("Idempotency-Key", idempotencyKey);
            using var resp3 = await customerClient.SendAsync(req3);
            Assert.Equal(HttpStatusCode.Conflict, resp3.StatusCode);
        }

        // Verify stock is reserved once (2 units held, 3 available)
        using (var afterReserve = await customerClient.GetAsync($"/api/products/{product.Id}"))
        {
            var p = (await afterReserve.Content.ReadFromJsonAsync<ProductDto>())!;
            Assert.Equal(5, p.StockQuantity);
            Assert.Equal(2, p.ReservedQuantity);
            Assert.Equal(3, p.AvailableStock);
        }

        // 4. Confirm payment -> permanently deducts stock (3 remaining, 0 reserved)
        using (var confirmResp = await customerClient.PostAsJsonAsync(
            $"/api/checkout/{firstCheckout.Order.Id}/confirm-payment",
            new ConfirmPaymentRequest("Buyer Test", null, "123.456.789-00")))
        {
            Assert.Equal(HttpStatusCode.OK, confirmResp.StatusCode);
            var paidOrder = (await confirmResp.Content.ReadFromJsonAsync<OrderDto>())!;
            Assert.Equal("Paid", paidOrder.Status);
        }

        using (var afterPay = await customerClient.GetAsync($"/api/products/{product.Id}"))
        {
            var p = (await afterPay.Content.ReadFromJsonAsync<ProductDto>())!;
            Assert.Equal(3, p.StockQuantity);
            Assert.Equal(0, p.ReservedQuantity);
            Assert.Equal(3, p.AvailableStock);
        }

        // 5. Order appears in customer's /api/checkout/my-orders
        using (var myOrdersResp = await customerClient.GetAsync("/api/checkout/my-orders"))
        {
            Assert.Equal(HttpStatusCode.OK, myOrdersResp.StatusCode);
            var paged = (await myOrdersResp.Content.ReadFromJsonAsync<PagedResult<OrderDto>>())!;
            Assert.Contains(paged.Items, o => o.Id == firstCheckout.Order.Id && o.Status == "Paid");
        }
    }

    private static async Task<HttpResponseMessage> UploadFileAsync(
        HttpClient client,
        string fileName,
        byte[] content,
        string contentType)
    {
        using var form = new MultipartFormDataContent();
        using var fileContent = new ByteArrayContent(content);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        form.Add(fileContent, "file", fileName);
        return await client.PostAsync("/api/products/upload-image", form);
    }

    private sealed record UploadImageResponse(string ImageUrl, string ContentType);
}
