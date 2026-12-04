namespace StockFlow.Domain.Entities;

/// <summary>A sellable product tracked in stock.</summary>
public class Product
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public string Sku { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public decimal Price { get; set; }
    public int StockQuantity { get; set; }
    public int MinimumStock { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>True when the current stock is at or below the minimum level.</summary>
    public bool IsLowStock => StockQuantity <= MinimumStock;

    public void DeductStock(int quantity)
    {
        if (quantity <= 0)
            throw new ArgumentException("Quantity must be greater than zero.", nameof(quantity));
        if (quantity > StockQuantity)
            throw new InvalidOperationException(
                $"Insufficient stock for '{Name}' (SKU {Sku}). Requested {quantity}, available {StockQuantity}.");
        StockQuantity -= quantity;
        UpdatedAt = DateTime.UtcNow;
    }

    public void RestoreStock(int quantity)
    {
        if (quantity <= 0)
            throw new ArgumentException("Quantity must be greater than zero.", nameof(quantity));
        StockQuantity += quantity;
        UpdatedAt = DateTime.UtcNow;
    }
}
