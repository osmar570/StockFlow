using StockFlow.Domain.Entities;

namespace StockFlow.Application;

public record ProductDto(
    Guid Id,
    string Name,
    string Sku,
    string Category,
    decimal Price,
    int StockQuantity,
    int MinimumStock,
    bool IsLowStock,
    DateTime CreatedAt)
{
    public static ProductDto From(Product p) => new(
        p.Id, p.Name, p.Sku, p.Category, p.Price,
        p.StockQuantity, p.MinimumStock, p.IsLowStock, p.CreatedAt);
}

public record CreateProductRequest(
    string Name,
    string Sku,
    string Category,
    decimal Price,
    int StockQuantity,
    int MinimumStock);

public record UpdateProductRequest(
    string Name,
    string Sku,
    string Category,
    decimal Price,
    int StockQuantity,
    int MinimumStock);

public record OrderItemDto(
    Guid ProductId,
    string ProductName,
    decimal UnitPrice,
    int Quantity,
    decimal Subtotal);

public record OrderDto(
    Guid Id,
    string OrderNumber,
    string Status,
    DateTime CreatedAt,
    decimal TotalAmount,
    List<OrderItemDto> Items)
{
    public static OrderDto From(Order o) => new(
        o.Id, o.OrderNumber, o.Status.ToString(), o.CreatedAt, o.TotalAmount,
        o.Items.Select(i => new OrderItemDto(i.ProductId, i.ProductName, i.UnitPrice, i.Quantity, i.Subtotal)).ToList());
}

public record CreateOrderItemRequest(Guid ProductId, int Quantity);
public record CreateOrderRequest(List<CreateOrderItemRequest> Items);

public record DashboardDto(
    int ProductsCount,
    int LowStockCount,
    int OrdersCount,
    decimal TotalStockValue,
    List<ProductDto> LowStockProducts);

public record LoginRequest(string Username, string Password);
public record AuthResponse(string Token, DateTime ExpiresAt, string Username);
