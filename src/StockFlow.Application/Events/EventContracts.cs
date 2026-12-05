using System.Globalization;
using System.Text.Json;
using StockFlow.Domain.Entities;
using StockFlow.Domain.Events;

namespace StockFlow.Application.Events;

/// <summary>Serialized transport envelope published to and consumed from RabbitMQ with tracing metadata.</summary>
public sealed record EventEnvelope(
    Guid EventId,
    string EventType,
    string RoutingKey,
    string Payload,
    DateTime OccurredAt,
    string? CorrelationId = null,
    string? TraceParent = null);

/// <summary>Abstraction for publishing domain event envelopes to the message broker.</summary>
public interface IEventBus
{
    Task PublishAsync(EventEnvelope envelope, CancellationToken ct = default);
}

/// <summary>Reports current message broker health status.</summary>
public interface IBrokerHealthChecker
{
    string GetStatus();
    bool IsHealthy();
}

/// <summary>Scoped real-time notification pushed exclusively to an order's owning user.</summary>
public sealed record UserOrderNotificationDto(
    Guid OrderId,
    string OrderNumber,
    string EventType,
    string Summary,
    DateTime OccurredAt);

/// <summary>Pushes real-time updates (e.g., via SignalR WebSockets) to segmented role/user groups.</summary>
public interface IRealtimeNotifier
{
    Task BroadcastEventAsync(EventLogDto eventLog, CancellationToken ct = default);
    Task BroadcastAlertAsync(StockAlertDto alert, CancellationToken ct = default);
    Task BroadcastDashboardUpdatedAsync(CancellationToken ct = default);
    Task NotifyUserOrderUpdatedAsync(Guid userId, UserOrderNotificationDto notification, CancellationToken ct = default);
}

/// <summary>Default no-op notifier used in unit tests or when no real-time transport is registered.</summary>
public sealed class NullRealtimeNotifier : IRealtimeNotifier
{
    public static readonly NullRealtimeNotifier Instance = new();
    public Task BroadcastEventAsync(EventLogDto eventLog, CancellationToken ct = default) => Task.CompletedTask;
    public Task BroadcastAlertAsync(StockAlertDto alert, CancellationToken ct = default) => Task.CompletedTask;
    public Task BroadcastDashboardUpdatedAsync(CancellationToken ct = default) => Task.CompletedTask;
    public Task NotifyUserOrderUpdatedAsync(Guid userId, UserOrderNotificationDto notification, CancellationToken ct = default) => Task.CompletedTask;
}

/// <summary>Central application handlers invoked by RabbitMQ consumers (or in-process fallback).</summary>
public class EventProcessingService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly IEventLogRepository _eventLogs;
    private readonly IStockAlertRepository _alerts;
    private readonly IProductRepository _products;
    private readonly IOrderRepository _orders;
    private readonly IDashboardSnapshotRepository _snapshots;
    private readonly IUnitOfWork _uow;
    private readonly IRealtimeNotifier _notifier;

    public EventProcessingService(
        IEventLogRepository eventLogs,
        IStockAlertRepository alerts,
        IProductRepository products,
        IOrderRepository orders,
        IDashboardSnapshotRepository snapshots,
        IUnitOfWork uow,
        IRealtimeNotifier? notifier = null)
    {
        _eventLogs = eventLogs;
        _alerts = alerts;
        _products = products;
        _orders = orders;
        _snapshots = snapshots;
        _uow = uow;
        _notifier = notifier ?? NullRealtimeNotifier.Instance;
    }

    public async Task HandleAuditAsync(EventEnvelope envelope, string queueName, CancellationToken ct = default)
    {
        var log = await RecordAuditIfNewAsync(envelope, queueName, ct);
        if (log is not null)
            await _notifier.BroadcastEventAsync(EventLogDto.From(log), ct);
    }

    private async Task<EventLog?> RecordAuditIfNewAsync(EventEnvelope envelope, string queueName, CancellationToken ct)
    {
        if (await _eventLogs.ExistsAsync(envelope.EventId, queueName, ct))
            return null;

        var log = new EventLog
        {
            EventId = envelope.EventId,
            EventType = envelope.EventType,
            RoutingKey = envelope.RoutingKey,
            QueueName = queueName,
            Summary = BuildSummary(envelope),
            Payload = envelope.Payload,
            OccurredAt = envelope.OccurredAt,
            ProcessedAt = DateTime.UtcNow
        };

        await _eventLogs.AddAsync(log, ct);
        await _uow.SaveChangesAsync(ct);
        return log;
    }

    public async Task HandleStockAlertAsync(EventEnvelope envelope, CancellationToken ct = default)
    {
        StockAlert? changed = null;

        switch (envelope.RoutingKey)
        {
            case "stock.low":
                {
                    var evt = JsonSerializer.Deserialize<LowStockAlertEvent>(envelope.Payload, JsonOptions);
                    if (evt is null) return;

                    var existing = await _alerts.GetActiveByProductIdAsync(evt.ProductId, ct);
                    if (existing is null)
                    {
                        changed = new StockAlert
                        {
                            ProductId = evt.ProductId,
                            ProductName = evt.ProductName,
                            Sku = evt.Sku,
                            CurrentStock = evt.CurrentStock,
                            MinimumStock = evt.MinimumStock,
                            Status = StockAlertStatus.Active,
                            TriggeredAt = envelope.OccurredAt
                        };
                        await _alerts.AddAsync(changed, ct);
                    }
                    else
                    {
                        existing.ProductName = evt.ProductName;
                        existing.Sku = evt.Sku;
                        existing.CurrentStock = evt.CurrentStock;
                        existing.MinimumStock = evt.MinimumStock;
                        await _alerts.UpdateAsync(existing, ct);
                        changed = existing;
                    }
                    await _uow.SaveChangesAsync(ct);
                    break;
                }
            case "stock.restored":
                {
                    var evt = JsonSerializer.Deserialize<StockRestoredEvent>(envelope.Payload, JsonOptions);
                    if (evt is null) return;

                    var existing = await _alerts.GetActiveByProductIdAsync(evt.ProductId, ct);
                    if (existing is not null)
                    {
                        if (evt.NewStockQuantity > evt.MinimumStock)
                            existing.Resolve(evt.NewStockQuantity);
                        else
                            existing.CurrentStock = evt.NewStockQuantity;

                        await _alerts.UpdateAsync(existing, ct);
                        await _uow.SaveChangesAsync(ct);
                        changed = existing;
                    }
                    break;
                }
            case "product.updated":
                {
                    var evt = JsonSerializer.Deserialize<ProductUpdatedEvent>(envelope.Payload, JsonOptions);
                    if (evt is null) return;

                    var existing = await _alerts.GetActiveByProductIdAsync(evt.ProductId, ct);
                    if (existing is not null && !evt.IsLowStock)
                    {
                        existing.Resolve(evt.StockQuantity);
                        await _alerts.UpdateAsync(existing, ct);
                        await _uow.SaveChangesAsync(ct);
                        changed = existing;
                    }
                    else if (existing is not null && evt.IsLowStock)
                    {
                        existing.ProductName = evt.Name;
                        existing.Sku = evt.Sku;
                        existing.CurrentStock = evt.StockQuantity;
                        existing.MinimumStock = evt.MinimumStock;
                        await _alerts.UpdateAsync(existing, ct);
                        await _uow.SaveChangesAsync(ct);
                        changed = existing;
                    }
                    break;
                }
            case "product.deleted":
                {
                    var evt = JsonSerializer.Deserialize<ProductDeletedEvent>(envelope.Payload, JsonOptions);
                    if (evt is null) return;

                    var existing = await _alerts.GetActiveByProductIdAsync(evt.ProductId, ct);
                    if (existing is not null)
                    {
                        existing.Resolve(0);
                        await _alerts.UpdateAsync(existing, ct);
                        await _uow.SaveChangesAsync(ct);
                        changed = existing;
                    }
                    break;
                }
        }

        if (changed is not null)
            await _notifier.BroadcastAlertAsync(StockAlertDto.From(changed), ct);
    }

    public async Task HandleDashboardProjectionAsync(EventEnvelope envelope, CancellationToken ct = default)
    {
        var metrics = await _products.GetInventoryMetricsAsync(ct);
        var ordersCount = await _orders.CountAsync(null, null, ct);
        var activeAlerts = await _alerts.CountActiveAsync(ct);

        var snapshot = new DashboardSnapshot
        {
            Id = 1,
            ProductsCount = metrics.ProductsCount,
            LowStockCount = metrics.LowStockCount,
            OrdersCount = ordersCount,
            ActiveAlertsCount = activeAlerts,
            TotalStockValue = metrics.TotalStockValue,
            UpdatedAt = DateTime.UtcNow
        };

        await _snapshots.UpsertAsync(snapshot, ct);
        await _uow.SaveChangesAsync(ct);
        await _notifier.BroadcastDashboardUpdatedAsync(ct);
    }

    public async Task HandleOrderLifecycleAsync(EventEnvelope envelope, string queueName, CancellationToken ct = default)
    {
        var log = await RecordAuditIfNewAsync(envelope, queueName, ct);
        if (log is null)
            return;

        await _notifier.BroadcastEventAsync(EventLogDto.From(log), ct);

        var target = await ResolveOrderNotificationTargetAsync(envelope, ct);
        if (target is { UserId: var userId, OrderId: var orderId, OrderNumber: var orderNumber } && userId != Guid.Empty)
        {
            await _notifier.NotifyUserOrderUpdatedAsync(
                userId,
                new UserOrderNotificationDto(orderId, orderNumber, envelope.EventType, log.Summary, envelope.OccurredAt),
                ct);
        }
    }

    private async Task<(Guid UserId, Guid OrderId, string OrderNumber)?> ResolveOrderNotificationTargetAsync(
        EventEnvelope envelope, CancellationToken ct)
    {
        try
        {
            switch (envelope.RoutingKey)
            {
                case "checkout.initiated":
                    if (Deserialize<CheckoutInitiatedEvent>(envelope.Payload) is { } ci)
                        return (ci.UserId, ci.OrderId, ci.OrderNumber);
                    break;
                case "payment.confirmed":
                    if (Deserialize<PaymentConfirmedEvent>(envelope.Payload) is { } pc)
                        return (pc.UserId, pc.OrderId, pc.OrderNumber);
                    break;
                case "checkout.expired":
                    if (Deserialize<CheckoutExpiredEvent>(envelope.Payload) is { } ce)
                        return (ce.UserId, ce.OrderId, ce.OrderNumber);
                    break;
                case "order.created":
                    if (Deserialize<OrderCreatedEvent>(envelope.Payload) is { } oc)
                    {
                        var order = await _orders.GetByIdAsync(oc.OrderId, ct);
                        if (order?.UserId is { } uid) return (uid, oc.OrderId, oc.OrderNumber);
                    }
                    break;
                case "order.completed":
                    if (Deserialize<OrderCompletedEvent>(envelope.Payload) is { } oco)
                    {
                        var order = await _orders.GetByIdAsync(oco.OrderId, ct);
                        if (order?.UserId is { } uid) return (uid, oco.OrderId, oco.OrderNumber);
                    }
                    break;
                case "order.cancelled":
                    if (Deserialize<OrderCancelledEvent>(envelope.Payload) is { } oca)
                    {
                        var order = await _orders.GetByIdAsync(oca.OrderId, ct);
                        if (order?.UserId is { } uid) return (uid, oca.OrderId, oca.OrderNumber);
                    }
                    break;
            }
        }
        catch
        {
            // Ignore malformed payloads for notification enrichment
        }

        return null;
    }

    private static string BuildSummary(EventEnvelope envelope)
    {
        try
        {
            return envelope.RoutingKey switch
            {
                "product.created" => Deserialize<ProductCreatedEvent>(envelope.Payload) is { } e
                    ? $"Product created: {e.Name} ({e.Sku}), stock {e.StockQuantity}"
                    : "Product created",
                "product.updated" => Deserialize<ProductUpdatedEvent>(envelope.Payload) is { } e
                    ? $"Product updated: {e.Name} ({e.Sku}), stock {e.StockQuantity}"
                    : "Product updated",
                "product.deleted" => Deserialize<ProductDeletedEvent>(envelope.Payload) is { } e
                    ? $"Product deleted: {e.Name} ({e.Sku})"
                    : "Product deleted",
                "stock.deducted" => Deserialize<StockDeductedEvent>(envelope.Payload) is { } e
                    ? $"Stock deducted: -{e.QuantityDeducted} of {e.ProductName} ({e.Sku}) → {e.NewStockQuantity}"
                    : "Stock deducted",
                "stock.restored" => Deserialize<StockRestoredEvent>(envelope.Payload) is { } e
                    ? $"Stock restored: +{e.QuantityRestored} of {e.ProductName} ({e.Sku}) → {e.NewStockQuantity}"
                    : "Stock restored",
                "stock.low" => Deserialize<LowStockAlertEvent>(envelope.Payload) is { } e
                    ? $"Low stock alert: {e.ProductName} ({e.Sku}) at {e.CurrentStock} (min {e.MinimumStock})"
                    : "Low stock alert",
                "order.created" => Deserialize<OrderCreatedEvent>(envelope.Payload) is { } e
                    ? $"Order {e.OrderNumber} created ({e.Items.Count} item(s), total ${e.TotalAmount.ToString("N2", CultureInfo.InvariantCulture)})"
                    : "Order created",
                "order.completed" => Deserialize<OrderCompletedEvent>(envelope.Payload) is { } e
                    ? $"Order {e.OrderNumber} completed (total ${e.TotalAmount.ToString("N2", CultureInfo.InvariantCulture)})"
                    : "Order completed",
                "order.cancelled" => Deserialize<OrderCancelledEvent>(envelope.Payload) is { } e
                    ? $"Order {e.OrderNumber} cancelled ({e.Items.Count} item(s) restored)"
                    : "Order cancelled",
                "category.created" => Deserialize<CategoryCreatedEvent>(envelope.Payload) is { } e
                    ? $"Category created: {e.Name}"
                    : "Category created",
                "category.updated" => Deserialize<CategoryUpdatedEvent>(envelope.Payload) is { } e
                    ? $"Category updated: {e.Name}"
                    : "Category updated",
                "category.deleted" => Deserialize<CategoryDeletedEvent>(envelope.Payload) is { } e
                    ? $"Category deleted: {e.Name}"
                    : "Category deleted",
                "user.registered" => Deserialize<UserRegisteredEvent>(envelope.Payload) is { } e
                    ? $"User registered: {e.Username} ({e.Email}) [{e.Role}]"
                    : "User registered",
                "user.role_changed" => Deserialize<UserRoleChangedEvent>(envelope.Payload) is { } e
                    ? $"User role changed: {e.Username} {e.PreviousRole} → {e.NewRole} (by {e.ChangedBy})"
                    : "User role changed",
                "stock.reserved" => Deserialize<StockReservedEvent>(envelope.Payload) is { } e
                    ? $"Stock held: {e.QuantityReserved} of {e.ProductName} ({e.Sku}), available {e.AvailableStock} until {e.ExpiresAt:HH:mm} UTC"
                    : "Stock reserved",
                "stock.reservation_released" => Deserialize<StockReservationReleasedEvent>(envelope.Payload) is { } e
                    ? $"Stock hold released: +{e.QuantityReleased} of {e.ProductName} ({e.Sku}) → available {e.AvailableStock} ({e.Reason})"
                    : "Stock reservation released",
                "checkout.initiated" => Deserialize<CheckoutInitiatedEvent>(envelope.Payload) is { } e
                    ? $"Checkout started: {e.OrderNumber} via {e.PaymentMethod} (${e.TotalAmount.ToString("N2", CultureInfo.InvariantCulture)})"
                    : "Checkout initiated",
                "payment.confirmed" => Deserialize<PaymentConfirmedEvent>(envelope.Payload) is { } e
                    ? $"Payment confirmed: {e.OrderNumber} via {e.PaymentMethod} (${e.TotalAmount.ToString("N2", CultureInfo.InvariantCulture)})"
                    : "Payment confirmed",
                "checkout.expired" => Deserialize<CheckoutExpiredEvent>(envelope.Payload) is { } e
                    ? $"Checkout expired: {e.OrderNumber} (${e.TotalAmount.ToString("N2", CultureInfo.InvariantCulture)}) — stock released"
                    : "Checkout expired",
                _ => $"{envelope.EventType} ({envelope.RoutingKey})"
            };
        }
        catch
        {
            return $"{envelope.EventType} ({envelope.RoutingKey})";
        }
    }

    private static T? Deserialize<T>(string payload) =>
        JsonSerializer.Deserialize<T>(payload, JsonOptions);
}
