using StockFlow.Domain.Events;

namespace StockFlow.Domain.Entities;

public enum OrderStatus
{
    Created = 0,
    Completed = 1,
    Cancelled = 2,
    AwaitingPayment = 3,
    Paid = 4,
    Expired = 5
}

public enum PaymentMethod
{
    Boleto = 0,
    BankDeposit = 1,
    Pix = 2,
    CreditCard = 3
}

/// <summary>An order for one or more products. Supports both direct orders and checkout orders with payment holds.</summary>
public class Order : AggregateRoot
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string OrderNumber { get; set; } = string.Empty;
    public Guid? UserId { get; set; }
    public OrderStatus Status { get; private set; } = OrderStatus.Created;
    public PaymentMethod? PaymentMethod { get; set; }
    public DateTime? PaymentExpiresAt { get; set; }
    public DateTime? PaidAt { get; set; }
    public string? PaymentReference { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public List<OrderItem> Items { get; set; } = new();

    public decimal TotalAmount => Items.Sum(i => i.Subtotal);

    public bool IsPaymentExpired => Status == OrderStatus.AwaitingPayment
        && PaymentExpiresAt is not null
        && DateTime.UtcNow >= PaymentExpiresAt.Value;

    public void MarkCreated()
    {
        RaiseEvent(new OrderCreatedEvent(
            Id,
            OrderNumber,
            TotalAmount,
            Items.Select(i => new OrderItemSnapshot(i.ProductId, i.ProductName, i.UnitPrice, i.Quantity)).ToList()));
    }

    public void InitiateCheckout(Guid userId, PaymentMethod paymentMethod, DateTime expiresAt, string paymentReference)
    {
        UserId = userId;
        Status = OrderStatus.AwaitingPayment;
        PaymentMethod = paymentMethod;
        PaymentExpiresAt = expiresAt;
        PaymentReference = paymentReference;

        RaiseEvent(new CheckoutInitiatedEvent(
            Id,
            OrderNumber,
            userId,
            paymentMethod.ToString(),
            TotalAmount,
            expiresAt,
            Items.Select(i => new OrderItemSnapshot(i.ProductId, i.ProductName, i.UnitPrice, i.Quantity)).ToList()));
    }

    public void ConfirmPayment()
    {
        if (Status != OrderStatus.AwaitingPayment)
            throw new InvalidOperationException($"Order {OrderNumber} is not awaiting payment (current status: {Status}).");
        if (IsPaymentExpired)
            throw new InvalidOperationException($"Payment window for order {OrderNumber} has expired.");

        Status = OrderStatus.Paid;
        PaidAt = DateTime.UtcNow;

        var snapshots = Items.Select(i => new OrderItemSnapshot(i.ProductId, i.ProductName, i.UnitPrice, i.Quantity)).ToList();
        RaiseEvent(new PaymentConfirmedEvent(
            Id,
            OrderNumber,
            UserId ?? Guid.Empty,
            PaymentMethod?.ToString() ?? "Unknown",
            TotalAmount,
            PaymentReference ?? string.Empty));
        RaiseEvent(new OrderCreatedEvent(Id, OrderNumber, TotalAmount, snapshots));
        RaiseEvent(new OrderCompletedEvent(Id, OrderNumber, TotalAmount));
    }

    public void ExpirePayment()
    {
        if (Status != OrderStatus.AwaitingPayment)
            throw new InvalidOperationException("Only orders awaiting payment can expire.");

        Status = OrderStatus.Expired;
        RaiseEvent(new CheckoutExpiredEvent(Id, OrderNumber, UserId ?? Guid.Empty, TotalAmount));
    }

    public void Cancel()
    {
        if (Status == OrderStatus.Cancelled)
            throw new InvalidOperationException("Order is already cancelled.");
        if (Status is OrderStatus.Completed or OrderStatus.Paid)
            throw new InvalidOperationException("A completed or paid order cannot be cancelled.");
        if (Status == OrderStatus.Expired)
            throw new InvalidOperationException("An expired order is already closed.");

        Status = OrderStatus.Cancelled;

        RaiseEvent(new OrderCancelledEvent(
            Id,
            OrderNumber,
            TotalAmount,
            Items.Select(i => new OrderItemSnapshot(i.ProductId, i.ProductName, i.UnitPrice, i.Quantity)).ToList()));
    }

    public void Complete()
    {
        if (Status == OrderStatus.Cancelled)
            throw new InvalidOperationException("A cancelled order cannot be completed.");
        if (Status == OrderStatus.Completed)
            throw new InvalidOperationException("Order is already completed.");
        if (Status == OrderStatus.Expired)
            throw new InvalidOperationException("An expired order cannot be completed.");

        Status = OrderStatus.Completed;

        RaiseEvent(new OrderCompletedEvent(Id, OrderNumber, TotalAmount));
    }
}

/// <summary>One line of an order. Product name and unit price are snapshots taken at order time.</summary>
public class OrderItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrderId { get; set; }
    public Guid ProductId { get; set; }
    public string ProductName { get; set; } = string.Empty;
    public decimal UnitPrice { get; set; }
    public int Quantity { get; set; }

    public decimal Subtotal => UnitPrice * Quantity;
}
