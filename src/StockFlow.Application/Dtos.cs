using StockFlow.Domain.Entities;

namespace StockFlow.Application;

public record PagedResult<T>(
    List<T> Items,
    int Page,
    int PageSize,
    int TotalCount,
    int TotalPages);

public static class PagedResult
{
    public static PagedResult<T> Create<T>(List<T> items, int page, int pageSize, int totalCount)
    {
        var totalPages = totalCount == 0 ? 1 : (int)Math.Ceiling(totalCount / (double)pageSize);
        return new PagedResult<T>(items, page, pageSize, totalCount, totalPages);
    }
}

public record CategoryDto(
    Guid Id,
    string Name,
    string Description,
    int ProductsCount,
    DateTime CreatedAt)
{
    public static CategoryDto From(Category c, int productsCount = 0) => new(
        c.Id, c.Name, c.Description, productsCount, c.CreatedAt);
}

public record CreateCategoryRequest(string Name, string Description = "");
public record UpdateCategoryRequest(string Name, string Description = "");

public record ProductDto(
    Guid Id,
    string Name,
    string Sku,
    string Category,
    decimal Price,
    int StockQuantity,
    int MinimumStock,
    bool IsLowStock,
    DateTime CreatedAt,
    Guid? CategoryId = null,
    string? ImageUrl = null,
    int ReservedQuantity = 0,
    int AvailableStock = 0)
{
    public static ProductDto From(Product p) => new(
        p.Id, p.Name, p.Sku, p.CategoryEntity?.Name ?? p.Category, p.Price,
        p.StockQuantity, p.MinimumStock, p.IsLowStock, p.CreatedAt,
        p.CategoryId, p.ImageUrl, p.ReservedQuantity, p.AvailableStock);
}

public record CreateProductRequest(
    string Name,
    string Sku,
    string Category,
    decimal Price,
    int StockQuantity,
    int MinimumStock,
    Guid? CategoryId = null,
    string? ImageUrl = null);

public record UpdateProductRequest(
    string Name,
    string Sku,
    string Category,
    decimal Price,
    int StockQuantity,
    int MinimumStock,
    Guid? CategoryId = null,
    string? ImageUrl = null);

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
    List<OrderItemDto> Items,
    Guid? UserId = null,
    string? PaymentMethod = null,
    DateTime? PaymentExpiresAt = null,
    DateTime? PaidAt = null,
    string? PaymentReference = null)
{
    public static OrderDto From(Order o) => new(
        o.Id, o.OrderNumber, o.Status.ToString(), o.CreatedAt, o.TotalAmount,
        o.Items.Select(i => new OrderItemDto(i.ProductId, i.ProductName, i.UnitPrice, i.Quantity, i.Subtotal)).ToList(),
        o.UserId, o.PaymentMethod?.ToString(), o.PaymentExpiresAt, o.PaidAt, o.PaymentReference);
}

public record CreateOrderItemRequest(Guid ProductId, int Quantity);
public record CreateOrderRequest(List<CreateOrderItemRequest> Items);

public record CheckoutSettingsDto(
    int ReservationTimeoutMinutes,
    List<string> PaymentMethods);

public record UpdateCheckoutSettingsRequest(int ReservationTimeoutMinutes);

public record InitiateCheckoutRequest(
    string PaymentMethod,
    List<CreateOrderItemRequest> Items);

public record ConfirmPaymentRequest(
    string? CardHolderName = null,
    string? CardLast4 = null,
    string? PayerDocument = null);

public record PaymentInstructionsDto(
    string Method,
    string Reference,
    string Title,
    string Instructions,
    DateTime ExpiresAtUtc);

public record CheckoutResponseDto(
    OrderDto Order,
    PaymentInstructionsDto Payment);

public record DashboardDto(
    int ProductsCount,
    int LowStockCount,
    int OrdersCount,
    decimal TotalStockValue,
    List<ProductDto> LowStockProducts,
    int ActiveAlertsCount = 0,
    int ProcessedEventsCount = 0,
    string BrokerStatus = "Unknown");

public record EventLogDto(
    Guid Id,
    Guid EventId,
    string EventType,
    string RoutingKey,
    string QueueName,
    string Summary,
    string Payload,
    DateTime OccurredAt,
    DateTime ProcessedAt)
{
    public static EventLogDto From(EventLog e) => new(
        e.Id, e.EventId, e.EventType, e.RoutingKey, e.QueueName,
        e.Summary, e.Payload, e.OccurredAt, e.ProcessedAt);
}

public record StockAlertDto(
    Guid Id,
    Guid ProductId,
    string ProductName,
    string Sku,
    int CurrentStock,
    int MinimumStock,
    string Status,
    DateTime TriggeredAt,
    DateTime? ResolvedAt)
{
    public static StockAlertDto From(StockAlert a) => new(
        a.Id, a.ProductId, a.ProductName, a.Sku, a.CurrentStock,
        a.MinimumStock, a.Status.ToString(), a.TriggeredAt, a.ResolvedAt);
}

public record SystemHealthDto(
    string Status,
    string Database,
    string RabbitMq,
    DateTime Timestamp);

public record LoginRequest(string Username, string Password);
public record RegisterRequest(string Username, string Email, string Password);
public record RefreshTokenRequest(string RefreshToken);

public record UserProfileDto(
    Guid Id,
    string Username,
    string Email,
    string Role,
    DateTime CreatedAt)
{
    public static UserProfileDto From(User u) => new(u.Id, u.Username, u.Email, u.Role, u.CreatedAt);
}

public record UserAdminDto(
    Guid Id,
    string Username,
    string Email,
    string Role,
    bool IsActive,
    DateTime CreatedAt)
{
    public static UserAdminDto From(User u) => new(u.Id, u.Username, u.Email, u.Role, u.IsActive, u.CreatedAt);
}

public record UpdateUserRoleRequest(string Role);

public record AuthResponse(
    string Token,
    DateTime ExpiresAt,
    string Username,
    string Email,
    string Role,
    string RefreshToken,
    DateTime RefreshTokenExpiresAt);
