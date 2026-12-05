using System.Text;
using Microsoft.EntityFrameworkCore;
using StockFlow.Application;
using StockFlow.Application.Events;
using StockFlow.Domain.Entities;
using StockFlow.Infrastructure;
using StockFlow.Infrastructure.Messaging;

namespace StockFlow.Tests;

public class ArchitectureAndScaleTests : IDisposable
{
    private readonly AppDbContext _db;

    public ArchitectureAndScaleTests()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        _db = new AppDbContext(options);
    }

    public void Dispose() => _db.Dispose();

    [Fact]
    public void DddEncapsulation_CriticalSettersArePrivate_AndFactoriesEnforceInvariants()
    {
        Assert.True(typeof(Product).GetProperty(nameof(Product.StockQuantity))!.SetMethod!.IsPrivate);
        Assert.True(typeof(Product).GetProperty(nameof(Product.ReservedQuantity))!.SetMethod!.IsPrivate);
        Assert.True(typeof(Order).GetProperty(nameof(Order.Status))!.SetMethod!.IsPrivate);
        Assert.True(typeof(User).GetProperty(nameof(User.Role))!.SetMethod!.IsPrivate);

        Assert.Throws<ArgumentException>(() => Product.Create("", "SKU-1", "Cat", 10m, 5, 1));
        Assert.Throws<ArgumentException>(() => Product.Create("Item", "", "Cat", 10m, 5, 1));
        Assert.Throws<ArgumentException>(() => Product.Create("Item", "SKU-1", "Cat", -1m, 5, 1));
        Assert.Throws<ArgumentException>(() => Product.Create("Item", "SKU-1", "Cat", 10m, -1, 1));
        Assert.Throws<ArgumentException>(() => Product.Create("Item", "SKU-1", "Cat", 10m, 5, -1));

        Assert.Throws<ArgumentException>(() => User.Create("u1", "u1@local", "hash", role: "SuperAdmin"));
        var validUser = User.Create("  alice  ", "  ALICE@LOCAL  ", "hash", role: "Admin");
        Assert.Equal("alice", validUser.Username);
        Assert.Equal("alice@local", validUser.Email);
        Assert.Equal("Admin", validUser.Role);
    }

    [Fact]
    public async Task DashboardService_ServesUnfilteredMetricsFromSnapshot_AndDateFilteredFromSqlAggregates()
    {
        var p1 = Product.Create("Keyboard", "KB-1", "Peripherals", 100m, 10, 2);
        var p2 = Product.Create("Mouse", "MS-1", "Peripherals", 50m, 2, 5);
        await _db.Products.AddRangeAsync(p1, p2);

        var snapshotRepo = new DashboardSnapshotRepository(_db);
        await snapshotRepo.UpsertAsync(new DashboardSnapshot
        {
            Id = 1,
            ProductsCount = 42,
            LowStockCount = 7,
            OrdersCount = 19,
            ActiveAlertsCount = 5,
            TotalStockValue = 99_999.50m,
            UpdatedAt = DateTime.UtcNow
        });
        await _db.SaveChangesAsync();

        var service = new DashboardService(
            new ProductRepository(_db),
            new OrderRepository(_db),
            new StockAlertRepository(_db),
            new EventLogRepository(_db),
            new StubBrokerHealthChecker(),
            snapshotRepo);

        // Unfiltered call reads directly from materialized DashboardSnapshot read model
        var fromSnapshot = await service.GetAsync(null, null);
        Assert.Equal(42, fromSnapshot.ProductsCount);
        Assert.Equal(7, fromSnapshot.LowStockCount);
        Assert.Equal(19, fromSnapshot.OrdersCount);
        Assert.Equal(5, fromSnapshot.ActiveAlertsCount);
        Assert.Equal(99_999.50m, fromSnapshot.TotalStockValue);
        Assert.Single(fromSnapshot.LowStockProducts);
        Assert.Equal("MS-1", fromSnapshot.LowStockProducts[0].Sku);

        // Date-filtered call uses database-side SQL aggregations instead of snapshot
        var filtered = await service.GetAsync(DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(1));
        Assert.Equal(2, filtered.ProductsCount);
        Assert.Equal(1, filtered.LowStockCount);
        Assert.Equal(1100m, filtered.TotalStockValue);
    }

    [Fact]
    public async Task ProductRepository_GetInventoryMetricsAsync_ComputesCountsAndValueAccurately()
    {
        var normal = Product.Create("Monitor", "MN-1", "Displays", 500m, 10, 2);
        var reservedToLow = Product.Create("Webcam", "WC-1", "Peripherals", 200m, 5, 2);
        reservedToLow.ReserveStock(3, Guid.NewGuid(), DateTime.UtcNow.AddHours(1)); // available = 2 <= min 2
        var zero = Product.Create("Cable", "CB-1", "Accessories", 25m, 0, 1);

        await _db.Products.AddRangeAsync(normal, reservedToLow, zero);
        await _db.SaveChangesAsync();

        var repo = new ProductRepository(_db);
        var metrics = await repo.GetInventoryMetricsAsync();

        Assert.Equal(3, metrics.ProductsCount);
        Assert.Equal(2, metrics.LowStockCount);
        Assert.Equal(6000m, metrics.TotalStockValue);
    }

    [Fact]
    public void RabbitMqRetryPolicy_ComputesExponentialBackoff_ParsesHeaders_AndPreservesRoutingKey()
    {
        Assert.Equal(2000, RabbitMqRetryPolicy.ComputeBackoffDelayMs(1, 2000));
        Assert.Equal(4000, RabbitMqRetryPolicy.ComputeBackoffDelayMs(2, 2000));
        Assert.Equal(8000, RabbitMqRetryPolicy.ComputeBackoffDelayMs(3, 2000));
        Assert.Equal(10000, RabbitMqRetryPolicy.ComputeBackoffDelayMs(5, 2000, maxDelayMs: 10000));

        Assert.True(RabbitMqRetryPolicy.ShouldRetry(0, 3));
        Assert.True(RabbitMqRetryPolicy.ShouldRetry(2, 3));
        Assert.False(RabbitMqRetryPolicy.ShouldRetry(3, 3));

        Assert.Equal(0, RabbitMqRetryPolicy.GetRetryCount(null));
        Assert.Equal(2, RabbitMqRetryPolicy.GetRetryCount(new Dictionary<string, object> { [RabbitMqRetryPolicy.RetryCountHeader] = 2 }));
        Assert.Equal(3, RabbitMqRetryPolicy.GetRetryCount(new Dictionary<string, object> { [RabbitMqRetryPolicy.RetryCountHeader] = 3L }));
        Assert.Equal(4, RabbitMqRetryPolicy.GetRetryCount(new Dictionary<string, object>
        {
            [RabbitMqRetryPolicy.RetryCountHeader] = Encoding.UTF8.GetBytes("4")
        }));

        var redeliveredHeaders = new Dictionary<string, object>
        {
            [RabbitMqRetryPolicy.OriginalRoutingKeyHeader] = Encoding.UTF8.GetBytes("payment.confirmed")
        };
        Assert.Equal("payment.confirmed", RabbitMqRetryPolicy.ResolveOriginalRoutingKey("stockflow.orders.queue", redeliveredHeaders));
        Assert.Equal("order.created", RabbitMqRetryPolicy.ResolveOriginalRoutingKey("order.created", null));
    }

    [Fact]
    public void RabbitMqQueues_RetryQueueFor_ReturnsCompanionRetryQueueName()
    {
        Assert.Equal("stockflow.audit.queue.retry", RabbitMqQueues.RetryQueueFor(RabbitMqQueues.Audit));
        Assert.Equal("stockflow.orders.queue.retry", RabbitMqQueues.RetryQueueFor(RabbitMqQueues.Orders));
    }

    [Fact]
    public async Task OutboxSignal_InvokesExternalHook_AndToleratesTransientExternalErrors()
    {
        var externalCalls = 0;
        using var healthySignal = new OutboxSignal(() => externalCalls++);
        healthySignal.Notify();

        Assert.Equal(1, externalCalls);
        Assert.True(await healthySignal.WaitAsync(TimeSpan.FromMilliseconds(50), CancellationToken.None));

        using var faultySignal = new OutboxSignal(() => throw new InvalidOperationException("redis down"));
        faultySignal.Notify(); // must not throw
        Assert.True(await faultySignal.WaitAsync(TimeSpan.FromMilliseconds(50), CancellationToken.None));
    }

    private sealed class StubBrokerHealthChecker : IBrokerHealthChecker
    {
        public string GetStatus() => "Connected";
        public bool IsHealthy() => true;
    }
}
