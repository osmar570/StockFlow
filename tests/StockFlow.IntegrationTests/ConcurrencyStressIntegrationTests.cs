using System.Net;
using System.Net.Http.Json;
using StockFlow.Application;

namespace StockFlow.IntegrationTests;

[Collection(IntegrationCollection.Name)]
public class ConcurrencyStressIntegrationTests
{
    private readonly IntegrationTestFixture _fixture;

    public ConcurrencyStressIntegrationTests(IntegrationTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task ParallelCheckouts_CompetingForLastUnitInStock_NeverOversell()
    {
        var admin = await _fixture.LoginAsAdminAsync();
        using var adminClient = _fixture.CreateAuthenticatedClient(admin.Token);

        // Create a product with exactly 1 unit in stock
        var sku = $"LAST1-{Guid.NewGuid():N}"[..16];
        using var createResp = await adminClient.PostAsJsonAsync(
            "/api/products",
            new CreateProductRequest("Limited Edition GPU", sku, "Peripherals", 1999.90m, 1, 0));
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        var product = (await createResp.Content.ReadFromJsonAsync<ProductDto>())!;

        var buyer = await _fixture.RegisterCustomerAsync("race1");

        // Fire 12 concurrent checkouts competing for the single last unit
        const int contenders = 12;
        using var startGate = new ManualResetEventSlim(false);
        var tasks = Enumerable.Range(0, contenders).Select(_ => Task.Run(async () =>
        {
            using var client = _fixture.CreateAuthenticatedClient(buyer.Token);
            startGate.Wait();
            using var resp = await client.PostAsJsonAsync(
                "/api/checkout/initiate",
                new InitiateCheckoutRequest("Pix", [new CreateOrderItemRequest(product.Id, 1)]));
            CheckoutResponseDto? body = resp.StatusCode == HttpStatusCode.Created
                ? await resp.Content.ReadFromJsonAsync<CheckoutResponseDto>()
                : null;
            return (resp.StatusCode, body);
        })).ToArray();

        startGate.Set();
        var results = await Task.WhenAll(tasks);

        var created = results.Where(r => r.StatusCode == HttpStatusCode.Created).ToList();
        var conflicts = results.Where(r => r.StatusCode == HttpStatusCode.Conflict).ToList();

        Assert.Single(created);
        Assert.Equal(contenders - 1, conflicts.Count);
        Assert.DoesNotContain(results, r => (int)r.StatusCode >= 500);

        // Verify exact stock state in PostgreSQL: 1 physical, 1 reserved, 0 available
        using var verifyResp = await adminClient.GetAsync($"/api/products/{product.Id}");
        var finalProduct = (await verifyResp.Content.ReadFromJsonAsync<ProductDto>())!;
        Assert.Equal(1, finalProduct.StockQuantity);
        Assert.Equal(1, finalProduct.ReservedQuantity);
        Assert.Equal(0, finalProduct.AvailableStock);
    }

    [Fact]
    public async Task ParallelCheckouts_CompetingForLimitedStock_AssignUniqueOrderNumbersWithoutOverselling()
    {
        var admin = await _fixture.LoginAsAdminAsync();
        using var adminClient = _fixture.CreateAuthenticatedClient(admin.Token);

        const int initialStock = 5;
        const int contenders = 15;
        var sku = $"RACE5-{Guid.NewGuid():N}"[..16];

        using var createResp = await adminClient.PostAsJsonAsync(
            "/api/products",
            new CreateProductRequest("Flash Sale Keyboard", sku, "Peripherals", 299.90m, initialStock, 1));
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        var product = (await createResp.Content.ReadFromJsonAsync<ProductDto>())!;

        var buyer = await _fixture.RegisterCustomerAsync("race5");

        using var startGate = new ManualResetEventSlim(false);
        var tasks = Enumerable.Range(0, contenders).Select(_ => Task.Run(async () =>
        {
            using var client = _fixture.CreateAuthenticatedClient(buyer.Token);
            startGate.Wait();
            using var resp = await client.PostAsJsonAsync(
                "/api/checkout/initiate",
                new InitiateCheckoutRequest("CreditCard", [new CreateOrderItemRequest(product.Id, 1)]));
            CheckoutResponseDto? body = resp.StatusCode == HttpStatusCode.Created
                ? await resp.Content.ReadFromJsonAsync<CheckoutResponseDto>()
                : null;
            return (resp.StatusCode, body);
        })).ToArray();

        startGate.Set();
        var results = await Task.WhenAll(tasks);

        var created = results.Where(r => r.StatusCode == HttpStatusCode.Created).ToList();
        var conflicts = results.Where(r => r.StatusCode == HttpStatusCode.Conflict).ToList();

        Assert.Equal(initialStock, created.Count);
        Assert.Equal(contenders - initialStock, conflicts.Count);
        Assert.DoesNotContain(results, r => (int)r.StatusCode >= 500);

        // Every winning order must have received a unique PostgreSQL sequence OrderNumber
        var orderNumbers = created.Select(r => r.body!.Order.OrderNumber).ToList();
        Assert.Equal(initialStock, orderNumbers.Distinct().Count());

        using var verifyResp = await adminClient.GetAsync($"/api/products/{product.Id}");
        var finalProduct = (await verifyResp.Content.ReadFromJsonAsync<ProductDto>())!;
        Assert.Equal(initialStock, finalProduct.StockQuantity);
        Assert.Equal(initialStock, finalProduct.ReservedQuantity);
        Assert.Equal(0, finalProduct.AvailableStock);
    }
}
