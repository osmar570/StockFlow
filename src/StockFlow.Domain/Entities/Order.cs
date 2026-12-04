namespace StockFlow.Domain.Entities;

public enum OrderStatus
{
    Created = 0,
    Completed = 1,
    Cancelled = 2
}

/// <summary>An order for one or more products. Stock is deducted when the order is created.</summary>
public class Order
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string OrderNumber { get; set; } = string.Empty;
    public OrderStatus Status { get; set; } = OrderStatus.Created;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public List<OrderItem> Items { get; set; } = new();

    public decimal TotalAmount => Items.Sum(i => i.Subtotal);

    public void Cancel()
    {
        if (Status == OrderStatus.Cancelled)
            throw new InvalidOperationException("Order is already cancelled.");
        if (Status == OrderStatus.Completed)
            throw new InvalidOperationException("A completed order cannot be cancelled.");
        Status = OrderStatus.Cancelled;
    }

    public void Complete()
    {
        if (Status == OrderStatus.Cancelled)
            throw new InvalidOperationException("A cancelled order cannot be completed.");
        if (Status == OrderStatus.Completed)
            throw new InvalidOperationException("Order is already completed.");
        Status = OrderStatus.Completed;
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
