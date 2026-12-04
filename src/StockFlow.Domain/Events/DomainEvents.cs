namespace StockFlow.Domain.Events;

/// <summary>Base contract for all domain events raised by aggregates.</summary>
public interface IDomainEvent
{
    Guid EventId { get; }
    DateTime OccurredAt { get; }
    string EventType { get; }
    string RoutingKey { get; }
}

/// <summary>Implemented by domain aggregates that raise domain events.</summary>
public interface IHasDomainEvents
{
    IReadOnlyCollection<IDomainEvent> DomainEvents { get; }
    void ClearDomainEvents();
}

/// <summary>Base class for domain aggregates supporting domain event collection.</summary>
public abstract class AggregateRoot : IHasDomainEvents
{
    private readonly List<IDomainEvent> _domainEvents = new();

    public IReadOnlyCollection<IDomainEvent> DomainEvents => _domainEvents.AsReadOnly();

    protected void RaiseEvent(IDomainEvent domainEvent) => _domainEvents.Add(domainEvent);

    public void ClearDomainEvents() => _domainEvents.Clear();
}

public sealed record ProductCreatedEvent(
    Guid ProductId,
    string Name,
    string Sku,
    string Category,
    decimal Price,
    int StockQuantity,
    int MinimumStock) : IDomainEvent
{
    public Guid EventId { get; init; } = Guid.NewGuid();
    public DateTime OccurredAt { get; init; } = DateTime.UtcNow;
    public string EventType => nameof(ProductCreatedEvent);
    public string RoutingKey => "product.created";
}

public sealed record ProductUpdatedEvent(
    Guid ProductId,
    string Name,
    string Sku,
    string Category,
    decimal Price,
    int StockQuantity,
    int MinimumStock,
    bool IsLowStock) : IDomainEvent
{
    public Guid EventId { get; init; } = Guid.NewGuid();
    public DateTime OccurredAt { get; init; } = DateTime.UtcNow;
    public string EventType => nameof(ProductUpdatedEvent);
    public string RoutingKey => "product.updated";
}

public sealed record ProductDeletedEvent(
    Guid ProductId,
    string Name,
    string Sku) : IDomainEvent
{
    public Guid EventId { get; init; } = Guid.NewGuid();
    public DateTime OccurredAt { get; init; } = DateTime.UtcNow;
    public string EventType => nameof(ProductDeletedEvent);
    public string RoutingKey => "product.deleted";
}

public sealed record StockDeductedEvent(
    Guid ProductId,
    string Sku,
    string ProductName,
    int QuantityDeducted,
    int NewStockQuantity,
    int MinimumStock,
    Guid? OrderId) : IDomainEvent
{
    public Guid EventId { get; init; } = Guid.NewGuid();
    public DateTime OccurredAt { get; init; } = DateTime.UtcNow;
    public string EventType => nameof(StockDeductedEvent);
    public string RoutingKey => "stock.deducted";
}

public sealed record StockRestoredEvent(
    Guid ProductId,
    string Sku,
    string ProductName,
    int QuantityRestored,
    int NewStockQuantity,
    int MinimumStock,
    Guid? OrderId) : IDomainEvent
{
    public Guid EventId { get; init; } = Guid.NewGuid();
    public DateTime OccurredAt { get; init; } = DateTime.UtcNow;
    public string EventType => nameof(StockRestoredEvent);
    public string RoutingKey => "stock.restored";
}

public sealed record LowStockAlertEvent(
    Guid ProductId,
    string Sku,
    string ProductName,
    int CurrentStock,
    int MinimumStock) : IDomainEvent
{
    public Guid EventId { get; init; } = Guid.NewGuid();
    public DateTime OccurredAt { get; init; } = DateTime.UtcNow;
    public string EventType => nameof(LowStockAlertEvent);
    public string RoutingKey => "stock.low";
}

public sealed record OrderItemSnapshot(
    Guid ProductId,
    string ProductName,
    decimal UnitPrice,
    int Quantity);

public sealed record OrderCreatedEvent(
    Guid OrderId,
    string OrderNumber,
    decimal TotalAmount,
    List<OrderItemSnapshot> Items) : IDomainEvent
{
    public Guid EventId { get; init; } = Guid.NewGuid();
    public DateTime OccurredAt { get; init; } = DateTime.UtcNow;
    public string EventType => nameof(OrderCreatedEvent);
    public string RoutingKey => "order.created";
}

public sealed record OrderCompletedEvent(
    Guid OrderId,
    string OrderNumber,
    decimal TotalAmount) : IDomainEvent
{
    public Guid EventId { get; init; } = Guid.NewGuid();
    public DateTime OccurredAt { get; init; } = DateTime.UtcNow;
    public string EventType => nameof(OrderCompletedEvent);
    public string RoutingKey => "order.completed";
}

public sealed record OrderCancelledEvent(
    Guid OrderId,
    string OrderNumber,
    decimal TotalAmount,
    List<OrderItemSnapshot> Items) : IDomainEvent
{
    public Guid EventId { get; init; } = Guid.NewGuid();
    public DateTime OccurredAt { get; init; } = DateTime.UtcNow;
    public string EventType => nameof(OrderCancelledEvent);
    public string RoutingKey => "order.cancelled";
}

public sealed record CategoryCreatedEvent(
    Guid CategoryId,
    string Name,
    string Description) : IDomainEvent
{
    public Guid EventId { get; init; } = Guid.NewGuid();
    public DateTime OccurredAt { get; init; } = DateTime.UtcNow;
    public string EventType => nameof(CategoryCreatedEvent);
    public string RoutingKey => "category.created";
}

public sealed record CategoryUpdatedEvent(
    Guid CategoryId,
    string Name,
    string Description) : IDomainEvent
{
    public Guid EventId { get; init; } = Guid.NewGuid();
    public DateTime OccurredAt { get; init; } = DateTime.UtcNow;
    public string EventType => nameof(CategoryUpdatedEvent);
    public string RoutingKey => "category.updated";
}

public sealed record CategoryDeletedEvent(
    Guid CategoryId,
    string Name) : IDomainEvent
{
    public Guid EventId { get; init; } = Guid.NewGuid();
    public DateTime OccurredAt { get; init; } = DateTime.UtcNow;
    public string EventType => nameof(CategoryDeletedEvent);
    public string RoutingKey => "category.deleted";
}

public sealed record UserRegisteredEvent(
    Guid UserId,
    string Username,
    string Email,
    string Role) : IDomainEvent
{
    public Guid EventId { get; init; } = Guid.NewGuid();
    public DateTime OccurredAt { get; init; } = DateTime.UtcNow;
    public string EventType => nameof(UserRegisteredEvent);
    public string RoutingKey => "user.registered";
}

public sealed record UserRoleChangedEvent(
    Guid UserId,
    string Username,
    string PreviousRole,
    string NewRole,
    string ChangedBy) : IDomainEvent
{
    public Guid EventId { get; init; } = Guid.NewGuid();
    public DateTime OccurredAt { get; init; } = DateTime.UtcNow;
    public string EventType => nameof(UserRoleChangedEvent);
    public string RoutingKey => "user.role_changed";
}

public sealed record StockReservedEvent(
    Guid ProductId,
    string Sku,
    string ProductName,
    int QuantityReserved,
    int TotalReservedQuantity,
    int AvailableStock,
    Guid OrderId,
    DateTime ExpiresAt) : IDomainEvent
{
    public Guid EventId { get; init; } = Guid.NewGuid();
    public DateTime OccurredAt { get; init; } = DateTime.UtcNow;
    public string EventType => nameof(StockReservedEvent);
    public string RoutingKey => "stock.reserved";
}

public sealed record StockReservationReleasedEvent(
    Guid ProductId,
    string Sku,
    string ProductName,
    int QuantityReleased,
    int TotalReservedQuantity,
    int AvailableStock,
    Guid OrderId,
    string Reason) : IDomainEvent
{
    public Guid EventId { get; init; } = Guid.NewGuid();
    public DateTime OccurredAt { get; init; } = DateTime.UtcNow;
    public string EventType => nameof(StockReservationReleasedEvent);
    public string RoutingKey => "stock.reservation_released";
}

public sealed record CheckoutInitiatedEvent(
    Guid OrderId,
    string OrderNumber,
    Guid UserId,
    string PaymentMethod,
    decimal TotalAmount,
    DateTime PaymentExpiresAt,
    List<OrderItemSnapshot> Items) : IDomainEvent
{
    public Guid EventId { get; init; } = Guid.NewGuid();
    public DateTime OccurredAt { get; init; } = DateTime.UtcNow;
    public string EventType => nameof(CheckoutInitiatedEvent);
    public string RoutingKey => "checkout.initiated";
}

public sealed record PaymentConfirmedEvent(
    Guid OrderId,
    string OrderNumber,
    Guid UserId,
    string PaymentMethod,
    decimal TotalAmount,
    string PaymentReference) : IDomainEvent
{
    public Guid EventId { get; init; } = Guid.NewGuid();
    public DateTime OccurredAt { get; init; } = DateTime.UtcNow;
    public string EventType => nameof(PaymentConfirmedEvent);
    public string RoutingKey => "payment.confirmed";
}

public sealed record CheckoutExpiredEvent(
    Guid OrderId,
    string OrderNumber,
    Guid UserId,
    decimal TotalAmount) : IDomainEvent
{
    public Guid EventId { get; init; } = Guid.NewGuid();
    public DateTime OccurredAt { get; init; } = DateTime.UtcNow;
    public string EventType => nameof(CheckoutExpiredEvent);
    public string RoutingKey => "checkout.expired";
}
