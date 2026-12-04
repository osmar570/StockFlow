using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StockFlow.Application;
using StockFlow.Application.Events;
using StockFlow.Domain.Entities;
using StockFlow.Domain.Events;
using StockFlow.Infrastructure;
using StockFlow.Infrastructure.Messaging;

namespace StockFlow.Tests;

public class EventPipelineAndOutboxTests : IDisposable
{
    private readonly AppDbContext _db;
    private readonly EventProcessingService _processor;
    private readonly StockAlertRepository _alertRepo;
    private readonly EventLogRepository _eventLogRepo;

    public EventPipelineAndOutboxTests()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        _db = new AppDbContext(options);

        _eventLogRepo = new EventLogRepository(_db);
        _alertRepo = new StockAlertRepository(_db);
        _processor = new EventProcessingService(
            _eventLogRepo,
            _alertRepo,
            new ProductRepository(_db),
            new OrderRepository(_db),
            new DashboardSnapshotRepository(_db),
            new UnitOfWork(_db));
    }

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task HandleAuditAsync_GeneratesSummariesForAllDomainEvents_AndHandlesFallback()
    {
        var pid = Guid.NewGuid();
        var oid = Guid.NewGuid();
        var cid = Guid.NewGuid();
        var uid = Guid.NewGuid();

        IDomainEvent[] events =
        [
            new ProductCreatedEvent(pid, "Keyboard", "KB-1", "Peripherals", 100m, 10, 2),
            new ProductUpdatedEvent(pid, "Keyboard Pro", "KB-1", "Peripherals", 120m, 8, 2, false),
            new ProductDeletedEvent(pid, "Keyboard Pro", "KB-1"),
            new StockDeductedEvent(pid, "KB-1", "Keyboard", 2, 8, 2, oid),
            new StockRestoredEvent(pid, "KB-1", "Keyboard", 2, 10, 2, oid),
            new LowStockAlertEvent(pid, "KB-1", "Keyboard", 1, 2),
            new OrderCreatedEvent(oid, "SF-0001", 250.50m, [new OrderItemSnapshot(pid, "Keyboard", 250.50m, 1)]),
            new OrderCompletedEvent(oid, "SF-0001", 250.50m),
            new OrderCancelledEvent(oid, "SF-0001", 250.50m, [new OrderItemSnapshot(pid, "Keyboard", 250.50m, 1)]),
            new CategoryCreatedEvent(cid, "Audio", "Headsets"),
            new CategoryUpdatedEvent(cid, "Pro Audio", "Studio"),
            new CategoryDeletedEvent(cid, "Pro Audio"),
            new UserRegisteredEvent(uid, "ana", "ana@example.com", "User")
        ];

        foreach (var evt in events)
        {
            var envelope = new EventEnvelope(evt.EventId, evt.EventType, evt.RoutingKey, JsonSerializer.Serialize(evt, evt.GetType()), evt.OccurredAt);
            await _processor.HandleAuditAsync(envelope, RabbitMqQueues.Audit);
        }

        // Malformed payload falls back safely without throwing
        await _processor.HandleAuditAsync(
            new EventEnvelope(Guid.NewGuid(), "UnknownEvent", "custom.unknown", "{not-json", DateTime.UtcNow),
            RabbitMqQueues.Audit);

        var logs = await _eventLogRepo.ListAsync(null, 50);
        Assert.Equal(14, logs.Count);
        Assert.Contains(logs, l => l.RoutingKey == "order.created" && l.Summary.Contains("$250.50"));
        Assert.Contains(logs, l => l.RoutingKey == "order.completed" && l.Summary.Contains("$250.50"));
        Assert.Contains(logs, l => l.RoutingKey == "category.created" && l.Summary.Contains("Audio"));
        Assert.Contains(logs, l => l.RoutingKey == "user.registered" && l.Summary.Contains("ana"));
        Assert.Contains(logs, l => l.RoutingKey == "custom.unknown" && l.Summary.Contains("UnknownEvent"));
    }

    [Fact]
    public async Task HandleAuditAsync_IsIdempotentPerQueue_AllowsSameEventOnDifferentQueues()
    {
        var evt = new OrderCompletedEvent(Guid.NewGuid(), "SF-0099", 99m);
        var envelope = new EventEnvelope(evt.EventId, evt.EventType, evt.RoutingKey, JsonSerializer.Serialize(evt), evt.OccurredAt);

        await _processor.HandleAuditAsync(envelope, RabbitMqQueues.Audit);
        await _processor.HandleAuditAsync(envelope, RabbitMqQueues.Audit); // duplicate on same queue -> ignored
        await _processor.HandleOrderLifecycleAsync(envelope, RabbitMqQueues.Orders); // different queue -> recorded

        var logs = await _eventLogRepo.ListAsync(null, 50);
        Assert.Equal(2, logs.Count);
        Assert.Contains(logs, l => l.QueueName == RabbitMqQueues.Audit);
        Assert.Contains(logs, l => l.QueueName == RabbitMqQueues.Orders);
    }

    [Fact]
    public async Task HandleStockAlertAsync_FullLifecycle_UpdatesPartialRestoreAndResolvesOnUpdateOrDelete()
    {
        var productId = Guid.NewGuid();

        // 1. Low stock triggers active alert
        var low1 = new LowStockAlertEvent(productId, "SKU-1", "Widget", 3, 5);
        await _processor.HandleStockAlertAsync(ToEnvelope(low1));

        // 2. Repeated low stock updates existing alert instead of creating duplicate
        var low2 = new LowStockAlertEvent(productId, "SKU-1", "Widget v2", 1, 5);
        await _processor.HandleStockAlertAsync(ToEnvelope(low2));

        var active = await _alertRepo.ListAsync(activeOnly: true);
        Assert.Single(active);
        Assert.Equal(1, active[0].CurrentStock);
        Assert.Equal("Widget v2", active[0].ProductName);

        // 3. Partial restore still <= minimum keeps alert active with updated stock
        var partialRestore = new StockRestoredEvent(productId, "SKU-1", "Widget v2", 3, 4, 5, Guid.NewGuid());
        await _processor.HandleStockAlertAsync(ToEnvelope(partialRestore));
        active = await _alertRepo.ListAsync(activeOnly: true);
        Assert.Single(active);
        Assert.Equal(4, active[0].CurrentStock);

        // 4. ProductUpdated above minimum resolves alert
        var updatedOk = new ProductUpdatedEvent(productId, "Widget v2", "SKU-1", "Cat", 10m, 12, 5, IsLowStock: false);
        await _processor.HandleStockAlertAsync(ToEnvelope(updatedOk));
        Assert.Empty(await _alertRepo.ListAsync(activeOnly: true));

        // 5. New low stock alert gets resolved on ProductDeleted
        var product2Id = Guid.NewGuid();
        await _processor.HandleStockAlertAsync(ToEnvelope(new LowStockAlertEvent(product2Id, "SKU-2", "Temp", 0, 2)));
        Assert.Single(await _alertRepo.ListAsync(activeOnly: true));

        await _processor.HandleStockAlertAsync(ToEnvelope(new ProductDeletedEvent(product2Id, "Temp", "SKU-2")));
        Assert.Empty(await _alertRepo.ListAsync(activeOnly: true));
    }

    [Fact]
    public async Task OutboxSignalAndUnitOfWork_NotifiesImmediatelyWithoutThrowingOnBurst()
    {
        var signal = new OutboxSignal();
        signal.Notify();
        signal.Notify(); // burst must not throw SemaphoreFullException

        var signaled = await signal.WaitAsync(TimeSpan.FromMilliseconds(50), CancellationToken.None);
        Assert.True(signaled);

        // UnitOfWork notifies OutboxSignal when domain events are staged
        var uow = new UnitOfWork(_db, signal);
        var cat = new Category { Name = "Signaled" };
        cat.MarkCreated();
        await _db.Categories.AddAsync(cat);
        await uow.SaveChangesAsync();

        Assert.True(await signal.WaitAsync(TimeSpan.FromMilliseconds(50), CancellationToken.None));
        Assert.Empty(cat.DomainEvents);
        Assert.Single(await _db.OutboxMessages.ToListAsync());
    }

    [Fact]
    public async Task DbSeeder_SeedsOnceAndIsIdempotent()
    {
        var hasher = new Pbkdf2PasswordHasher();
        var signal = new OutboxSignal();

        await DbSeeder.SeedAsync(_db, hasher, new DemoUserSettings(), signal);
        var outboxAfterFirst = await _db.OutboxMessages.CountAsync();

        Assert.Equal(2, await _db.Users.CountAsync());
        Assert.Equal(3, await _db.Categories.CountAsync());
        Assert.Equal(6, await _db.Products.CountAsync());
        Assert.Equal(1, await _db.Orders.CountAsync());
        Assert.True(outboxAfterFirst >= 10);

        // Second run must not duplicate any records or outbox events
        await DbSeeder.SeedAsync(_db, hasher, new DemoUserSettings(), signal);
        Assert.Equal(2, await _db.Users.CountAsync());
        Assert.Equal(3, await _db.Categories.CountAsync());
        Assert.Equal(6, await _db.Products.CountAsync());
        Assert.Equal(1, await _db.Orders.CountAsync());
        Assert.Equal(outboxAfterFirst, await _db.OutboxMessages.CountAsync());
    }

    private static EventEnvelope ToEnvelope(IDomainEvent evt) =>
        new(evt.EventId, evt.EventType, evt.RoutingKey, JsonSerializer.Serialize(evt, evt.GetType()), evt.OccurredAt);
}
