using Microsoft.EntityFrameworkCore;
using StockFlow.Application;
using StockFlow.Domain.Entities;
using StockFlow.Infrastructure;

namespace StockFlow.Tests;

public class ConcurrencyAndIdempotencyTests : IDisposable
{
    private readonly string _dbName = Guid.NewGuid().ToString();
    private readonly AppDbContext _db;
    private readonly ProductService _products;
    private readonly CheckoutService _checkout;
    private readonly IdempotencyService _idempotency;

    public ConcurrencyAndIdempotencyTests()
    {
        _db = CreateContext();
        var catRepo = new CategoryRepository(_db);
        var prodRepo = new ProductRepository(_db);
        var orderRepo = new OrderRepository(_db);
        var settingsRepo = new SystemSettingRepository(_db);
        var idempRepo = new IdempotencyRepository(_db);
        var uow = new UnitOfWork(_db);

        _products = new ProductService(prodRepo, uow, catRepo);
        _checkout = new CheckoutService(orderRepo, prodRepo, settingsRepo, uow);
        _idempotency = new IdempotencyService(idempRepo, uow);
    }

    private AppDbContext CreateContext() => new(
        new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(_dbName)
            .Options);

    public void Dispose() => _db.Dispose();

    [Fact]
    public void Product_ConcurrencyStamp_RefreshesOnEveryMutation()
    {
        var p = new Product { Name = "Mouse", Sku = "MS-1", Category = "Peripherals", Price = 50m, StockQuantity = 10, MinimumStock = 2 };
        var s0 = p.ConcurrencyStamp;

        p.UpdateDetails("Mouse Pro", "MS-1", "Peripherals", 60m, 10, 2);
        var s1 = p.ConcurrencyStamp;
        Assert.NotEqual(s0, s1);

        var orderId = Guid.NewGuid();
        p.ReserveStock(3, orderId, DateTime.UtcNow.AddHours(1));
        var s2 = p.ConcurrencyStamp;
        Assert.NotEqual(s1, s2);

        p.ConfirmReservedStock(2, orderId);
        var s3 = p.ConcurrencyStamp;
        Assert.NotEqual(s2, s3);

        p.ReleaseReservedStock(1, orderId, "Cancelled");
        var s4 = p.ConcurrencyStamp;
        Assert.NotEqual(s3, s4);

        p.DeductStock(1, orderId);
        var s5 = p.ConcurrencyStamp;
        Assert.NotEqual(s4, s5);

        p.RestoreStock(1, orderId);
        Assert.NotEqual(s5, p.ConcurrencyStamp);
    }

    [Fact]
    public async Task UnitOfWork_StaleConcurrencyStamp_ThrowsConcurrencyConflictException()
    {
        var created = await _products.CreateAsync(new CreateProductRequest("Keyboard", "KB-C1", "Peripherals", 100m, 5, 1));

        using var ctx1 = CreateContext();
        using var ctx2 = CreateContext();

        var p1 = await ctx1.Products.FirstAsync(p => p.Id == created.Id);
        var p2 = await ctx2.Products.FirstAsync(p => p.Id == created.Id);

        p1.ReserveStock(3, Guid.NewGuid(), DateTime.UtcNow.AddHours(1));
        await new UnitOfWork(ctx1).SaveChangesAsync();

        // p2 still holds the stale ConcurrencyStamp and must fail with ConcurrencyConflictException
        p2.ReserveStock(3, Guid.NewGuid(), DateTime.UtcNow.AddHours(1));
        await Assert.ThrowsAsync<ConcurrencyConflictException>(() => new UnitOfWork(ctx2).SaveChangesAsync());
    }

    [Fact]
    public async Task IdempotencyService_ReplaysIdenticalCheckoutWithoutDoubleReservingStock()
    {
        var prod = await _products.CreateAsync(new CreateProductRequest("Monitor", "MN-ID1", "Displays", 500m, 5, 1));
        var userId = Guid.NewGuid();
        var req = new InitiateCheckoutRequest("Pix", [new(prod.Id, 2)]);
        var executions = 0;

        var first = await _idempotency.ExecuteAsync(
            "idem-key-001",
            userId,
            "POST:/api/checkout/initiate",
            req,
            async ct =>
            {
                executions++;
                return (201, await _checkout.InitiateCheckoutAsync(userId, req, ct));
            });

        var second = await _idempotency.ExecuteAsync(
            "idem-key-001",
            userId,
            "POST:/api/checkout/initiate",
            req,
            async ct =>
            {
                executions++;
                return (201, await _checkout.InitiateCheckoutAsync(userId, req, ct));
            });

        Assert.False(first.Replayed);
        Assert.True(second.Replayed);
        Assert.Equal(201, second.StatusCode);
        Assert.Equal(1, executions);
        Assert.Equal(first.Data.Order.Id, second.Data.Order.Id);
        Assert.Equal(first.Data.Order.OrderNumber, second.Data.Order.OrderNumber);

        // Stock was reserved only ONCE (2 units, not 4)
        var after = await _products.GetAsync(prod.Id);
        Assert.Equal(2, after.ReservedQuantity);
        Assert.Equal(3, after.AvailableStock);
    }

    [Fact]
    public async Task IdempotencyService_SameKeyWithDifferentPayload_ThrowsConflict()
    {
        var prod = await _products.CreateAsync(new CreateProductRequest("Hub", "HB-ID1", "Accessories", 80m, 10, 1));
        var userId = Guid.NewGuid();

        var req1 = new InitiateCheckoutRequest("Pix", [new(prod.Id, 1)]);
        var req2 = new InitiateCheckoutRequest("Boleto", [new(prod.Id, 2)]);

        await _idempotency.ExecuteAsync(
            "same-key",
            userId,
            "POST:/api/checkout/initiate",
            req1,
            async ct => (201, await _checkout.InitiateCheckoutAsync(userId, req1, ct)));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _idempotency.ExecuteAsync(
                "same-key",
                userId,
                "POST:/api/checkout/initiate",
                req2,
                async ct => (201, await _checkout.InitiateCheckoutAsync(userId, req2, ct))));
    }

    [Fact]
    public async Task IdempotencyService_IsolatesKeysByUserAndEndpoint_AndValidatesLength()
    {
        var user1 = Guid.NewGuid();
        var user2 = Guid.NewGuid();

        var r1 = await _idempotency.ExecuteAsync("shared-key", user1, "POST:/a", new { x = 1 }, _ => Task.FromResult((200, "u1")));
        var r2 = await _idempotency.ExecuteAsync("shared-key", user2, "POST:/a", new { x = 1 }, _ => Task.FromResult((200, "u2")));
        var r3 = await _idempotency.ExecuteAsync("shared-key", user1, "POST:/b", new { x = 1 }, _ => Task.FromResult((200, "u1-b")));
        var direct = await _idempotency.ExecuteAsync(null, user1, "POST:/a", new { x = 1 }, _ => Task.FromResult((200, "direct")));

        Assert.False(r1.Replayed);
        Assert.False(r2.Replayed);
        Assert.False(r3.Replayed);
        Assert.False(direct.Replayed);
        Assert.Equal("u1", r1.Data);
        Assert.Equal("u2", r2.Data);
        Assert.Equal("u1-b", r3.Data);
        Assert.Equal("direct", direct.Data);

        var tooLongKey = new string('k', 121);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            _idempotency.ExecuteAsync(tooLongKey, user1, "POST:/a", new { }, _ => Task.FromResult((200, "x"))));
    }
}
