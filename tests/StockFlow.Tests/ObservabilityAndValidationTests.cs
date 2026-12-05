using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using StockFlow.Application;
using StockFlow.Application.Events;
using StockFlow.Domain.Entities;
using StockFlow.Infrastructure;

namespace StockFlow.Tests;

public class ObservabilityAndValidationTests : IDisposable
{
    private readonly AppDbContext _db;

    public ObservabilityAndValidationTests()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        _db = new AppDbContext(options);
    }

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task CorrelationContext_PropagatesIntoOutboxMessages_AndRestoresPreviousScope()
    {
        using var listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == StockFlowTelemetry.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData
        };
        ActivitySource.AddActivityListener(listener);

        Assert.Null(CorrelationContext.Current);

        using (CorrelationContext.BeginScope("corr-outer-001"))
        {
            Assert.Equal("corr-outer-001", CorrelationContext.Current);

            using (CorrelationContext.BeginScope("corr-inner-002"))
            using (var activity = StockFlowTelemetry.Source.StartActivity("test.operation"))
            {
                Assert.Equal("corr-inner-002", CorrelationContext.Current);

                var product = Product.Create("Traced Mouse", "TRC-1", "Peripherals", 80m, 10, 2);
                product.MarkCreated();
                await _db.Products.AddAsync(product);
                var uow = new UnitOfWork(_db);
                await uow.SaveChangesAsync();

                var outbox = await _db.OutboxMessages.SingleAsync();
                Assert.Equal("corr-inner-002", outbox.CorrelationId);
                Assert.Equal(activity?.Id, outbox.TraceParent);
            }

            Assert.Equal("corr-outer-001", CorrelationContext.Current);
        }

        Assert.Null(CorrelationContext.Current);
    }

    [Fact]
    public void FluentValidation_ProductAndCheckoutValidators_RejectInvalidPayloads()
    {
        var productValidator = new CreateProductRequestValidator();
        var invalidProd = productValidator.Validate(new CreateProductRequest("", "", "Cat", -5m, -1, -2));
        Assert.False(invalidProd.IsValid);
        Assert.Contains(invalidProd.Errors, e => e.PropertyName == nameof(CreateProductRequest.Name));
        Assert.Contains(invalidProd.Errors, e => e.PropertyName == nameof(CreateProductRequest.Sku));
        Assert.Contains(invalidProd.Errors, e => e.PropertyName == nameof(CreateProductRequest.Price));
        Assert.Contains(invalidProd.Errors, e => e.PropertyName == nameof(CreateProductRequest.StockQuantity));

        var validProd = productValidator.Validate(new CreateProductRequest("Mouse", "MS-1", "Peripherals", 50m, 10, 2));
        Assert.True(validProd.IsValid);

        var checkoutValidator = new InitiateCheckoutRequestValidator();
        var invalidCheckout = checkoutValidator.Validate(new InitiateCheckoutRequest("Bitcoin", []));
        Assert.False(invalidCheckout.IsValid);
        Assert.Contains(invalidCheckout.Errors, e => e.PropertyName == nameof(InitiateCheckoutRequest.PaymentMethod));
        Assert.Contains(invalidCheckout.Errors, e => e.PropertyName == nameof(InitiateCheckoutRequest.Items));

        var validCheckout = checkoutValidator.Validate(new InitiateCheckoutRequest("Pix", [new(Guid.NewGuid(), 2)]));
        Assert.True(validCheckout.IsValid);
    }

    [Fact]
    public void FluentValidation_AuthRoleAndSettingsValidators_EnforceBusinessRules()
    {
        var regValidator = new RegisterRequestValidator();
        Assert.False(regValidator.Validate(new RegisterRequest("ab", "bad-email", "123")).IsValid);
        Assert.True(regValidator.Validate(new RegisterRequest("validuser", "valid@stockflow.local", "secret123")).IsValid);

        var roleValidator = new UpdateUserRoleRequestValidator();
        Assert.False(roleValidator.Validate(new UpdateUserRoleRequest("Root")).IsValid);
        Assert.True(roleValidator.Validate(new UpdateUserRoleRequest("Admin")).IsValid);
        Assert.True(roleValidator.Validate(new UpdateUserRoleRequest("Customer")).IsValid);

        var settingsValidator = new UpdateCheckoutSettingsRequestValidator();
        Assert.False(settingsValidator.Validate(new UpdateCheckoutSettingsRequest(0)).IsValid);
        Assert.False(settingsValidator.Validate(new UpdateCheckoutSettingsRequest(1441)).IsValid);
        Assert.True(settingsValidator.Validate(new UpdateCheckoutSettingsRequest(60)).IsValid);
    }

    [Fact]
    public void DbSeeder_AdvisoryLockKey_IsPositiveAndDeterministic()
    {
        Assert.True(DbSeeder.MigrationAdvisoryLockKey > 0);
        Assert.Equal(782_654_321L, DbSeeder.MigrationAdvisoryLockKey);
    }

    [Fact]
    public void EventEnvelope_CarriesCorrelationIdAndTraceParent()
    {
        var env = new EventEnvelope(
            Guid.NewGuid(),
            "ProductCreatedEvent",
            "product.created",
            "{}",
            DateTime.UtcNow,
            CorrelationId: "corr-xyz",
            TraceParent: "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01");

        Assert.Equal("corr-xyz", env.CorrelationId);
        Assert.StartsWith("00-4bf92f35", env.TraceParent, StringComparison.Ordinal);
    }
}
