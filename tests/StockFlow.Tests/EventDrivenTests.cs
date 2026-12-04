using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StockFlow.Application;
using StockFlow.Application.Events;
using StockFlow.Domain.Entities;
using StockFlow.Domain.Events;
using StockFlow.Infrastructure;

namespace StockFlow.Tests;

public class EventDrivenTests : IDisposable
{
    private readonly AppDbContext _db;
    private readonly ProductService _products;
    private readonly OrderService _orders;
    private readonly EventProcessingService _processor;
    private readonly EventQueryService _queries;

    public EventDrivenTests()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        _db = new AppDbContext(options);

        var productRepo = new ProductRepository(_db);
        var orderRepo = new OrderRepository(_db);
        var eventLogRepo = new EventLogRepository(_db);
        var alertRepo = new StockAlertRepository(_db);
        var snapshotRepo = new DashboardSnapshotRepository(_db);
        var uow = new UnitOfWork(_db);

        _products = new ProductService(productRepo, uow);
        _orders = new OrderService(orderRepo, productRepo, uow);
        _processor = new EventProcessingService(eventLogRepo, alertRepo, productRepo, orderRepo, snapshotRepo, uow);
        _queries = new EventQueryService(eventLogRepo, alertRepo);
    }

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task CreateProduct_WithLowStock_StagesProductCreatedAndLowStockEventsInOutbox()
    {
        await _products.CreateAsync(new CreateProductRequest("Mouse", "MS-100", "Peripherals", 99m, 2, 5));

        var outbox = await _db.OutboxMessages.OrderBy(m => m.OccurredAt).ToListAsync();
        Assert.Equal(2, outbox.Count);
        Assert.Contains(outbox, m => m.RoutingKey == "product.created" && m.EventType == nameof(ProductCreatedEvent));
        Assert.Contains(outbox, m => m.RoutingKey == "stock.low" && m.EventType == nameof(LowStockAlertEvent));
    }

    [Fact]
    public async Task CreateAndCancelOrder_StagesOrderAndStockEventsInOutbox()
    {
        var product = await _products.CreateAsync(new CreateProductRequest("Keyboard", "KB-100", "Peripherals", 200m, 10, 8));
        var order = await _orders.CreateAsync(new CreateOrderRequest(new List<CreateOrderItemRequest> { new(product.Id, 3) }));

        var afterCreate = await _db.OutboxMessages.ToListAsync();
        Assert.Contains(afterCreate, m => m.RoutingKey == "stock.deducted");
        Assert.Contains(afterCreate, m => m.RoutingKey == "stock.low"); // stock 10 -> 7 <= min 8
        Assert.Contains(afterCreate, m => m.RoutingKey == "order.created");

        await _orders.CancelAsync(order.Id);

        var afterCancel = await _db.OutboxMessages.ToListAsync();
        Assert.Contains(afterCancel, m => m.RoutingKey == "order.cancelled");
        Assert.Contains(afterCancel, m => m.RoutingKey == "stock.restored");
    }

    [Fact]
    public async Task CompleteOrder_StagesOrderCompletedEvent()
    {
        var product = await _products.CreateAsync(new CreateProductRequest("Monitor", "MN-100", "Displays", 900m, 10, 2));
        var order = await _orders.CreateAsync(new CreateOrderRequest(new List<CreateOrderItemRequest> { new(product.Id, 1) }));

        await _orders.CompleteAsync(order.Id);

        Assert.Contains(await _db.OutboxMessages.ToListAsync(), m => m.RoutingKey == "order.completed");
    }

    [Fact]
    public async Task EventProcessing_AuditIsIdempotent_AndGeneratesSummary()
    {
        var evt = new ProductCreatedEvent(Guid.NewGuid(), "Hub", "HB-1", "Accessories", 50m, 10, 2);
        var envelope = new EventEnvelope(evt.EventId, evt.EventType, evt.RoutingKey, JsonSerializer.Serialize(evt), evt.OccurredAt);

        await _processor.HandleAuditAsync(envelope, "stockflow.audit.queue");
        await _processor.HandleAuditAsync(envelope, "stockflow.audit.queue"); // duplicate redelivery

        var logs = await _queries.ListEventsAsync(null, 50);
        Assert.Single(logs);
        Assert.Contains("Hub", logs[0].Summary);
        Assert.Equal("product.created", logs[0].RoutingKey);
    }

    [Fact]
    public async Task EventProcessing_LowStockCreatesAlert_AndStockRestoredResolvesIt()
    {
        var productId = Guid.NewGuid();
        var lowEvt = new LowStockAlertEvent(productId, "MS-9", "Mouse", 2, 5);
        var lowEnvelope = new EventEnvelope(lowEvt.EventId, lowEvt.EventType, lowEvt.RoutingKey, JsonSerializer.Serialize(lowEvt), lowEvt.OccurredAt);

        await _processor.HandleStockAlertAsync(lowEnvelope);

        var activeAlerts = await _queries.ListAlertsAsync(activeOnly: true);
        Assert.Single(activeAlerts);
        Assert.Equal("Active", activeAlerts[0].Status);
        Assert.Equal(2, activeAlerts[0].CurrentStock);

        var restoreEvt = new StockRestoredEvent(productId, "MS-9", "Mouse", 6, 8, 5, Guid.NewGuid());
        var restoreEnvelope = new EventEnvelope(restoreEvt.EventId, restoreEvt.EventType, restoreEvt.RoutingKey, JsonSerializer.Serialize(restoreEvt), restoreEvt.OccurredAt);

        await _processor.HandleStockAlertAsync(restoreEnvelope);

        Assert.Empty(await _queries.ListAlertsAsync(activeOnly: true));
        var allAlerts = await _queries.ListAlertsAsync(activeOnly: false);
        Assert.Single(allAlerts);
        Assert.Equal("Resolved", allAlerts[0].Status);
        Assert.NotNull(allAlerts[0].ResolvedAt);
    }

    [Fact]
    public async Task EventProcessing_DashboardProjectionUpdatesSnapshot()
    {
        await _products.CreateAsync(new CreateProductRequest("Webcam", "WC-10", "Peripherals", 100m, 5, 2));
        var evt = new ProductCreatedEvent(Guid.NewGuid(), "Webcam", "WC-10", "Peripherals", 100m, 5, 2);
        var envelope = new EventEnvelope(evt.EventId, evt.EventType, evt.RoutingKey, JsonSerializer.Serialize(evt), evt.OccurredAt);

        await _processor.HandleDashboardProjectionAsync(envelope);

        var snapshot = await _db.DashboardSnapshots.FirstOrDefaultAsync(s => s.Id == 1);
        Assert.NotNull(snapshot);
        Assert.Equal(1, snapshot!.ProductsCount);
        Assert.Equal(500m, snapshot.TotalStockValue);
    }
}
