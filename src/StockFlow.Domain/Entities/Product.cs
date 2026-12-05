using StockFlow.Domain.Events;

namespace StockFlow.Domain.Entities;

/// <summary>A sellable product tracked in stock, supporting optional image and checkout stock reservations.</summary>
public class Product : AggregateRoot
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public string Sku { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public Guid? CategoryId { get; set; }
    public Category? CategoryEntity { get; set; }
    public string? ImageUrl { get; set; }
    public decimal Price { get; set; }
    public int StockQuantity { get; private set; }
    public int ReservedQuantity { get; private set; }
    public int MinimumStock { get; set; }
    public Guid ConcurrencyStamp { get; set; } = Guid.NewGuid();
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Factory enforcing domain invariants when creating a new product.</summary>
    public static Product Create(
        string name,
        string sku,
        string category,
        decimal price,
        int stockQuantity,
        int minimumStock,
        Guid? categoryId = null,
        string? imageUrl = null)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Name is required.", nameof(name));
        if (string.IsNullOrWhiteSpace(sku))
            throw new ArgumentException("SKU is required.", nameof(sku));
        if (price < 0)
            throw new ArgumentException("Price cannot be negative.", nameof(price));
        if (stockQuantity < 0)
            throw new ArgumentException("Stock quantity cannot be negative.", nameof(stockQuantity));
        if (minimumStock < 0)
            throw new ArgumentException("Minimum stock cannot be negative.", nameof(minimumStock));

        return new Product
        {
            Name = name.Trim(),
            Sku = sku.Trim(),
            Category = category?.Trim() ?? string.Empty,
            CategoryId = categoryId,
            ImageUrl = string.IsNullOrWhiteSpace(imageUrl) ? null : imageUrl.Trim(),
            Price = price,
            StockQuantity = stockQuantity,
            ReservedQuantity = 0,
            MinimumStock = minimumStock
        };
    }

    /// <summary>Refreshes the optimistic concurrency token whenever mutable state changes.</summary>
    private void Touch()
    {
        UpdatedAt = DateTime.UtcNow;
        ConcurrencyStamp = Guid.NewGuid();
    }

    /// <summary>Units currently available for new purchases (physical stock minus active checkout reservations).</summary>
    public int AvailableStock => Math.Max(0, StockQuantity - ReservedQuantity);

    /// <summary>True when available stock is at or below the minimum level.</summary>
    public bool IsLowStock => AvailableStock <= MinimumStock;

    public void MarkCreated()
    {
        RaiseEvent(new ProductCreatedEvent(Id, Name, Sku, Category, Price, StockQuantity, MinimumStock));
        if (IsLowStock)
            RaiseEvent(new LowStockAlertEvent(Id, Sku, Name, AvailableStock, MinimumStock));
    }

    public void UpdateDetails(
        string name,
        string sku,
        string category,
        decimal price,
        int stockQuantity,
        int minimumStock,
        Guid? categoryId = null,
        string? imageUrl = null,
        bool updateImage = false)
    {
        if (stockQuantity < ReservedQuantity)
            throw new InvalidOperationException(
                $"Stock quantity ({stockQuantity}) cannot be lower than currently reserved quantity ({ReservedQuantity}).");

        Name = name.Trim();
        Sku = sku.Trim();
        Category = category.Trim();
        if (categoryId is not null)
            CategoryId = categoryId;
        if (updateImage)
            ImageUrl = string.IsNullOrWhiteSpace(imageUrl) ? null : imageUrl.Trim();
        Price = price;
        StockQuantity = stockQuantity;
        MinimumStock = minimumStock;
        Touch();

        RaiseEvent(new ProductUpdatedEvent(Id, Name, Sku, Category, Price, StockQuantity, MinimumStock, IsLowStock));
        if (IsLowStock)
            RaiseEvent(new LowStockAlertEvent(Id, Sku, Name, AvailableStock, MinimumStock));
    }

    public void MarkDeleted()
    {
        RaiseEvent(new ProductDeletedEvent(Id, Name, Sku));
    }

    public void DeductStock(int quantity, Guid? orderId = null)
    {
        if (quantity <= 0)
            throw new ArgumentException("Quantity must be greater than zero.", nameof(quantity));
        if (quantity > AvailableStock)
            throw new InvalidOperationException(
                $"Insufficient stock for '{Name}' (SKU {Sku}). Requested {quantity}, available {AvailableStock}.");

        StockQuantity -= quantity;
        Touch();

        RaiseEvent(new StockDeductedEvent(Id, Sku, Name, quantity, StockQuantity, MinimumStock, orderId));
        if (IsLowStock)
            RaiseEvent(new LowStockAlertEvent(Id, Sku, Name, AvailableStock, MinimumStock));
    }

    public void RestoreStock(int quantity, Guid? orderId = null)
    {
        if (quantity <= 0)
            throw new ArgumentException("Quantity must be greater than zero.", nameof(quantity));

        StockQuantity += quantity;
        Touch();

        RaiseEvent(new StockRestoredEvent(Id, Sku, Name, quantity, StockQuantity, MinimumStock, orderId));
    }

    /// <summary>Holds stock temporarily during checkout payment window without permanently deducting physical stock.</summary>
    public void ReserveStock(int quantity, Guid orderId, DateTime expiresAt)
    {
        if (quantity <= 0)
            throw new ArgumentException("Quantity must be greater than zero.", nameof(quantity));
        if (quantity > AvailableStock)
            throw new InvalidOperationException(
                $"Insufficient available stock for '{Name}' (SKU {Sku}). Requested {quantity}, available {AvailableStock}.");

        ReservedQuantity += quantity;
        Touch();

        RaiseEvent(new StockReservedEvent(Id, Sku, Name, quantity, ReservedQuantity, AvailableStock, orderId, expiresAt));
    }

    /// <summary>Converts previously held stock into a permanent stock deduction when payment is confirmed.</summary>
    public void ConfirmReservedStock(int quantity, Guid orderId)
    {
        if (quantity <= 0)
            throw new ArgumentException("Quantity must be greater than zero.", nameof(quantity));
        if (quantity > ReservedQuantity)
            throw new InvalidOperationException($"Cannot confirm {quantity} reserved units for '{Name}'; only {ReservedQuantity} reserved.");
        if (quantity > StockQuantity)
            throw new InvalidOperationException($"Insufficient physical stock for '{Name}'.");

        ReservedQuantity -= quantity;
        StockQuantity -= quantity;
        Touch();

        RaiseEvent(new StockDeductedEvent(Id, Sku, Name, quantity, StockQuantity, MinimumStock, orderId));
        if (IsLowStock)
            RaiseEvent(new LowStockAlertEvent(Id, Sku, Name, AvailableStock, MinimumStock));
    }

    /// <summary>Releases temporarily held stock when payment is cancelled or its time window expires.</summary>
    public void ReleaseReservedStock(int quantity, Guid orderId, string reason)
    {
        if (quantity <= 0)
            throw new ArgumentException("Quantity must be greater than zero.", nameof(quantity));

        var toRelease = Math.Min(quantity, ReservedQuantity);
        ReservedQuantity -= toRelease;
        Touch();

        RaiseEvent(new StockReservationReleasedEvent(Id, Sku, Name, toRelease, ReservedQuantity, AvailableStock, orderId, reason));
    }
}
