using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StockFlow.Application;
using StockFlow.Infrastructure;

namespace StockFlow.IntegrationTests;

[Collection(IntegrationCollection.Name)]
public class ObservabilityIntegrationTests
{
    private readonly IntegrationTestFixture _fixture;

    public ObservabilityIntegrationTests(IntegrationTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task HealthProbes_LivenessHasZeroExternalChecks_AndReadinessVerifiesPostgresAndRabbitMq()
    {
        using var client = _fixture.CreateClient();

        // /health/live: process alive, zero external dependency checks
        using var liveResp = await client.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, liveResp.StatusCode);
        using var liveDoc = JsonDocument.Parse(await liveResp.Content.ReadAsStringAsync());
        Assert.Equal("liveness", liveDoc.RootElement.GetProperty("probe").GetString());
        Assert.Equal("Healthy", liveDoc.RootElement.GetProperty("status").GetString());
        Assert.Empty(liveDoc.RootElement.GetProperty("checks").EnumerateObject());

        // /health/ready: verifies PostgreSQL + RabbitMQ (+ Redis status)
        using var readyResp = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.OK, readyResp.StatusCode);
        using var readyDoc = JsonDocument.Parse(await readyResp.Content.ReadAsStringAsync());
        Assert.Equal("readiness", readyDoc.RootElement.GetProperty("probe").GetString());
        Assert.Equal("Healthy", readyDoc.RootElement.GetProperty("status").GetString());

        var checks = readyDoc.RootElement.GetProperty("checks");
        Assert.Equal("Healthy", checks.GetProperty("postgresql").GetProperty("status").GetString());
        Assert.Equal("Healthy", checks.GetProperty("rabbitmq").GetProperty("status").GetString());
        Assert.Equal("Healthy", checks.GetProperty("redis").GetProperty("status").GetString());
    }

    [Fact]
    public async Task CorrelationIdAndTraceId_PropagateFromHttpRequestToResponseAndOutbox()
    {
        var admin = await _fixture.LoginAsAdminAsync();
        using var adminClient = _fixture.CreateAuthenticatedClient(admin.Token);

        var correlationId = $"it-corr-{Guid.NewGuid():N}";
        var sku = $"OBS-{Guid.NewGuid():N}"[..16];

        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/products")
        {
            Content = JsonContent.Create(new CreateProductRequest("Observed Product", sku, "Accessories", 45m, 8, 2))
        };
        req.Headers.Add(StockFlowTelemetry.CorrelationIdHeader, correlationId);

        using var resp = await adminClient.SendAsync(req);
        Assert.Equal(HttpStatusCode.Created, resp.StatusCode);

        Assert.True(resp.Headers.TryGetValues(StockFlowTelemetry.CorrelationIdHeader, out var corrValues));
        Assert.Equal(correlationId, corrValues.Single());
        Assert.True(resp.Headers.TryGetValues(StockFlowTelemetry.TraceIdHeader, out var traceValues));
        Assert.False(string.IsNullOrWhiteSpace(traceValues.Single()));

        // Verify OutboxMessage persisted the exact CorrelationId and W3C traceparent
        using var scope = _fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var outboxMsg = await db.OutboxMessages
            .OrderByDescending(m => m.OccurredAt)
            .FirstOrDefaultAsync(m => m.CorrelationId == correlationId && m.RoutingKey == "product.created");

        Assert.NotNull(outboxMsg);
        Assert.Equal(correlationId, outboxMsg!.CorrelationId);
        Assert.False(string.IsNullOrWhiteSpace(outboxMsg.TraceParent));
    }

    [Fact]
    public async Task GlobalExceptionHandlerAndFluentValidation_ReturnRfc7807ProblemDetails()
    {
        var admin = await _fixture.LoginAsAdminAsync();
        using var adminClient = _fixture.CreateAuthenticatedClient(admin.Token);

        // 1. FluentValidation -> 400 Bad Request with RFC 7807 application/problem+json + errors dictionary
        using (var invalidResp = await adminClient.PostAsJsonAsync(
            "/api/products",
            new CreateProductRequest("", "", "Accessories", -10m, -1, 0)))
        {
            Assert.Equal(HttpStatusCode.BadRequest, invalidResp.StatusCode);
            Assert.Equal("application/problem+json", invalidResp.Content.Headers.ContentType?.MediaType);

            using var doc = JsonDocument.Parse(await invalidResp.Content.ReadAsStringAsync());
            Assert.Equal(400, doc.RootElement.GetProperty("status").GetInt32());
            Assert.True(doc.RootElement.TryGetProperty("errors", out var errors));
            Assert.True(errors.TryGetProperty("Name", out _));
            Assert.True(errors.TryGetProperty("Price", out _));
            Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("correlationId").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("traceId").GetString()));
        }

        // 2. KeyNotFoundException -> 404 Not Found with RFC 7807 ProblemDetails
        using (var notFoundResp = await adminClient.GetAsync($"/api/products/{Guid.NewGuid()}"))
        {
            Assert.Equal(HttpStatusCode.NotFound, notFoundResp.StatusCode);
            Assert.Equal("application/problem+json", notFoundResp.Content.Headers.ContentType?.MediaType);

            using var doc = JsonDocument.Parse(await notFoundResp.Content.ReadAsStringAsync());
            Assert.Equal(404, doc.RootElement.GetProperty("status").GetInt32());
            Assert.Equal("Not Found", doc.RootElement.GetProperty("title").GetString());
            Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("correlationId").GetString()));
        }
    }
}
