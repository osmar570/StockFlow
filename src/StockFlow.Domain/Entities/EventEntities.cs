namespace StockFlow.Domain.Entities;

public enum StockAlertStatus
{
    Active = 0,
    Resolved = 1
}

/// <summary>Audit record persisted asynchronously by the RabbitMQ audit consumer for every domain event.</summary>
public class EventLog
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid EventId { get; set; }
    public string EventType { get; set; } = string.Empty;
    public string RoutingKey { get; set; } = string.Empty;
    public string QueueName { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public string Payload { get; set; } = string.Empty;
    public DateTime OccurredAt { get; set; }
    public DateTime ProcessedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>Stock alert managed asynchronously by the RabbitMQ stock-alerts consumer.</summary>
public class StockAlert
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProductId { get; set; }
    public string ProductName { get; set; } = string.Empty;
    public string Sku { get; set; } = string.Empty;
    public int CurrentStock { get; set; }
    public int MinimumStock { get; set; }
    public StockAlertStatus Status { get; set; } = StockAlertStatus.Active;
    public DateTime TriggeredAt { get; set; } = DateTime.UtcNow;
    public DateTime? ResolvedAt { get; set; }

    public void Resolve(int currentStock)
    {
        CurrentStock = currentStock;
        Status = StockAlertStatus.Resolved;
        ResolvedAt = DateTime.UtcNow;
    }
}

/// <summary>Materialized read-model projection updated asynchronously via RabbitMQ events.</summary>
public class DashboardSnapshot
{
    public int Id { get; set; } = 1;
    public int ProductsCount { get; set; }
    public int LowStockCount { get; set; }
    public int OrdersCount { get; set; }
    public int ActiveAlertsCount { get; set; }
    public decimal TotalStockValue { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
