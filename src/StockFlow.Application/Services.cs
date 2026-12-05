using StockFlow.Application.Events;
using StockFlow.Domain.Entities;

namespace StockFlow.Application;

public class CategoryService
{
    private readonly ICategoryRepository _categories;
    private readonly IUnitOfWork _uow;

    public CategoryService(ICategoryRepository categories, IUnitOfWork uow)
    {
        _categories = categories;
        _uow = uow;
    }

    public async Task<List<CategoryDto>> ListAsync(CancellationToken ct = default)
    {
        var list = await _categories.ListWithCountsAsync(ct);
        return list.Select(x => CategoryDto.From(x.Category, x.ProductsCount)).ToList();
    }

    public async Task<CategoryDto> GetAsync(Guid id, CancellationToken ct = default)
    {
        var category = await _categories.GetByIdAsync(id, ct)
            ?? throw new KeyNotFoundException($"Category {id} not found.");
        return CategoryDto.From(category, category.Products.Count);
    }

    public async Task<CategoryDto> CreateAsync(CreateCategoryRequest request, CancellationToken ct = default)
    {
        var name = request.Name?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Category name is required.");
        if (await _categories.GetByNameAsync(name, ct) is not null)
            throw new InvalidOperationException($"A category named '{name}' already exists.");

        var category = new Category
        {
            Name = name,
            Description = request.Description?.Trim() ?? string.Empty
        };
        category.MarkCreated();

        await _categories.AddAsync(category, ct);
        await _uow.SaveChangesAsync(ct);
        return CategoryDto.From(category, 0);
    }

    public async Task<CategoryDto> UpdateAsync(Guid id, UpdateCategoryRequest request, CancellationToken ct = default)
    {
        var name = request.Name?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Category name is required.");

        var category = await _categories.GetByIdAsync(id, ct)
            ?? throw new KeyNotFoundException($"Category {id} not found.");

        var duplicate = await _categories.GetByNameAsync(name, ct);
        if (duplicate is not null && duplicate.Id != id)
            throw new InvalidOperationException($"A category named '{name}' already exists.");

        category.UpdateDetails(name, request.Description ?? string.Empty);
        await _categories.UpdateAsync(category, ct);
        await _uow.SaveChangesAsync(ct);
        return CategoryDto.From(category, category.Products.Count);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var category = await _categories.GetByIdAsync(id, ct)
            ?? throw new KeyNotFoundException($"Category {id} not found.");
        if (await _categories.HasProductsAsync(id, ct))
            throw new InvalidOperationException($"Category '{category.Name}' cannot be deleted because it has assigned products.");

        category.MarkDeleted();
        await _categories.DeleteAsync(category, ct);
        await _uow.SaveChangesAsync(ct);
    }
}

public class ProductService
{
    private readonly IProductRepository _products;
    private readonly IUnitOfWork _uow;
    private readonly ICategoryRepository? _categories;

    public ProductService(IProductRepository products, IUnitOfWork uow, ICategoryRepository? categories = null)
    {
        _products = products;
        _uow = uow;
        _categories = categories;
    }

    public async Task<List<ProductDto>> ListAsync(string? search, string? category, bool lowStockOnly, CancellationToken ct = default)
    {
        var products = await _products.ListAsync(search, category, lowStockOnly, ct);
        return products.Select(ProductDto.From).ToList();
    }

    public async Task<PagedResult<ProductDto>> ListPagedAsync(
        string? search,
        string? category,
        Guid? categoryId,
        bool lowStockOnly,
        int page = 1,
        int pageSize = 20,
        CancellationToken ct = default)
    {
        var safePage = Math.Max(1, page);
        var safeSize = Math.Clamp(pageSize, 1, 100);
        var (items, total) = await _products.ListPagedAsync(search, category, categoryId, lowStockOnly, safePage, safeSize, ct);
        return PagedResult.Create(items.Select(ProductDto.From).ToList(), safePage, safeSize, total);
    }

    public async Task<ProductDto> GetAsync(Guid id, CancellationToken ct = default)
    {
        var product = await _products.GetByIdAsync(id, ct)
            ?? throw new KeyNotFoundException($"Product {id} not found.");
        return ProductDto.From(product);
    }

    public async Task<ProductDto> CreateAsync(CreateProductRequest request, CancellationToken ct = default)
    {
        Validate(request.Name, request.Sku, request.Price, request.StockQuantity, request.MinimumStock);
        if (await _products.GetBySkuAsync(request.Sku, ct) is not null)
            throw new InvalidOperationException($"A product with SKU '{request.Sku}' already exists.");

        var (categoryId, categoryName) = await ResolveCategoryAsync(request.CategoryId, request.Category, ct);

        var product = Product.Create(
            request.Name,
            request.Sku,
            categoryName,
            request.Price,
            request.StockQuantity,
            request.MinimumStock,
            categoryId,
            request.ImageUrl);
        product.MarkCreated();

        await _products.AddAsync(product, ct);
        await _uow.SaveChangesAsync(ct);
        return ProductDto.From(product);
    }

    public async Task<ProductDto> UpdateAsync(Guid id, UpdateProductRequest request, CancellationToken ct = default)
    {
        Validate(request.Name, request.Sku, request.Price, request.StockQuantity, request.MinimumStock);
        var product = await _products.GetByIdAsync(id, ct)
            ?? throw new KeyNotFoundException($"Product {id} not found.");

        var other = await _products.GetBySkuAsync(request.Sku, ct);
        if (other is not null && other.Id != id)
            throw new InvalidOperationException($"A product with SKU '{request.Sku}' already exists.");

        var (categoryId, categoryName) = await ResolveCategoryAsync(request.CategoryId, request.Category, ct);

        product.UpdateDetails(
            request.Name,
            request.Sku,
            categoryName,
            request.Price,
            request.StockQuantity,
            request.MinimumStock,
            categoryId,
            request.ImageUrl,
            updateImage: true);

        await _products.UpdateAsync(product, ct);
        await _uow.SaveChangesAsync(ct);
        return ProductDto.From(product);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var product = await _products.GetByIdAsync(id, ct)
            ?? throw new KeyNotFoundException($"Product {id} not found.");
        product.MarkDeleted();
        await _products.DeleteAsync(product, ct);
        await _uow.SaveChangesAsync(ct);
    }

    private async Task<(Guid? CategoryId, string CategoryName)> ResolveCategoryAsync(Guid? categoryId, string? categoryName, CancellationToken ct)
    {
        var trimmed = categoryName?.Trim() ?? string.Empty;
        if (_categories is null)
            return (categoryId, trimmed);

        if (categoryId is not null)
        {
            var byId = await _categories.GetByIdAsync(categoryId.Value, ct)
                ?? throw new KeyNotFoundException($"Category {categoryId} not found.");
            return (byId.Id, byId.Name);
        }

        if (string.IsNullOrWhiteSpace(trimmed))
            return (null, string.Empty);

        var existing = await _categories.GetByNameAsync(trimmed, ct);
        if (existing is not null)
            return (existing.Id, existing.Name);

        var created = new Category { Name = trimmed };
        created.MarkCreated();
        await _categories.AddAsync(created, ct);
        return (created.Id, created.Name);
    }

    private static void Validate(string name, string sku, decimal price, int stock, int minimumStock)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Name is required.");
        if (string.IsNullOrWhiteSpace(sku)) throw new ArgumentException("SKU is required.");
        if (price < 0) throw new ArgumentException("Price cannot be negative.");
        if (stock < 0) throw new ArgumentException("Stock quantity cannot be negative.");
        if (minimumStock < 0) throw new ArgumentException("Minimum stock cannot be negative.");
    }
}

public class OrderService
{
    private readonly IOrderRepository _orders;
    private readonly IProductRepository _products;
    private readonly IUnitOfWork _uow;

    public OrderService(IOrderRepository orders, IProductRepository products, IUnitOfWork uow)
    {
        _orders = orders;
        _products = products;
        _uow = uow;
    }

    public async Task<List<OrderDto>> ListAsync(OrderStatus? status, DateTime? from, DateTime? to, CancellationToken ct = default)
    {
        var orders = await _orders.ListAsync(status, from, to, ct);
        return orders.Select(OrderDto.From).ToList();
    }

    public async Task<PagedResult<OrderDto>> ListPagedAsync(
        OrderStatus? status,
        DateTime? from,
        DateTime? to,
        int page = 1,
        int pageSize = 20,
        CancellationToken ct = default)
    {
        var safePage = Math.Max(1, page);
        var safeSize = Math.Clamp(pageSize, 1, 100);
        var (items, total) = await _orders.ListPagedAsync(status, from, to, safePage, safeSize, ct);
        return PagedResult.Create(items.Select(OrderDto.From).ToList(), safePage, safeSize, total);
    }

    public async Task<OrderDto> GetAsync(Guid id, CancellationToken ct = default)
    {
        var order = await _orders.GetByIdAsync(id, ct)
            ?? throw new KeyNotFoundException($"Order {id} not found.");
        return OrderDto.From(order);
    }

    /// <summary>Creates an order, deducts stock under ordered row locks, and emits OrderCreated + StockDeducted (+ LowStockAlert) events.</summary>
    public async Task<OrderDto> CreateAsync(CreateOrderRequest request, CancellationToken ct = default)
    {
        if (request.Items is null || request.Items.Count == 0)
            throw new ArgumentException("An order needs at least one item.");

        var orderedItems = request.Items.OrderBy(i => i.ProductId).ToList();

        return await _uow.ExecuteInTransactionAsync(async token =>
        {
            var order = new Order
            {
                OrderNumber = $"SF-{await _orders.NextOrderNumberAsync(token):D4}"
            };

            foreach (var item in orderedItems)
            {
                if (item.Quantity <= 0)
                    throw new ArgumentException("Item quantity must be greater than zero.");
                var product = await _products.GetByIdForUpdateAsync(item.ProductId, token)
                    ?? throw new KeyNotFoundException($"Product {item.ProductId} not found.");

                product.DeductStock(item.Quantity, order.Id);
                await _products.UpdateAsync(product, token);

                order.Items.Add(new OrderItem
                {
                    OrderId = order.Id,
                    ProductId = product.Id,
                    ProductName = product.Name,
                    UnitPrice = product.Price,
                    Quantity = item.Quantity
                });
            }

            order.MarkCreated();
            await _orders.AddAsync(order, token);
            await _uow.SaveChangesAsync(token);
            return OrderDto.From(order);
        }, ct);
    }

    /// <summary>Cancels an order, restores stock under ordered row locks, and emits OrderCancelled + StockRestored events.</summary>
    public async Task<OrderDto> CancelAsync(Guid id, CancellationToken ct = default)
    {
        return await _uow.ExecuteInTransactionAsync(async token =>
        {
            var order = await _orders.GetByIdForUpdateAsync(id, token)
                ?? throw new KeyNotFoundException($"Order {id} not found.");
            order.Cancel();

            foreach (var item in order.Items.OrderBy(i => i.ProductId))
            {
                var product = await _products.GetByIdForUpdateAsync(item.ProductId, token);
                if (product is not null)
                {
                    product.RestoreStock(item.Quantity, order.Id);
                    await _products.UpdateAsync(product, token);
                }
            }

            await _orders.UpdateAsync(order, token);
            await _uow.SaveChangesAsync(token);
            return OrderDto.From(order);
        }, ct);
    }

    public async Task<OrderDto> CompleteAsync(Guid id, CancellationToken ct = default)
    {
        var order = await _orders.GetByIdAsync(id, ct)
            ?? throw new KeyNotFoundException($"Order {id} not found.");
        order.Complete();
        await _orders.UpdateAsync(order, ct);
        await _uow.SaveChangesAsync(ct);
        return OrderDto.From(order);
    }
}

public class DashboardService
{
    private readonly IProductRepository _products;
    private readonly IOrderRepository _orders;
    private readonly IStockAlertRepository _alerts;
    private readonly IEventLogRepository _eventLogs;
    private readonly IBrokerHealthChecker _brokerHealth;
    private readonly IDashboardSnapshotRepository? _snapshots;

    public DashboardService(
        IProductRepository products,
        IOrderRepository orders,
        IStockAlertRepository alerts,
        IEventLogRepository eventLogs,
        IBrokerHealthChecker brokerHealth,
        IDashboardSnapshotRepository? snapshots = null)
    {
        _products = products;
        _orders = orders;
        _alerts = alerts;
        _eventLogs = eventLogs;
        _brokerHealth = brokerHealth;
        _snapshots = snapshots;
    }

    public async Task<DashboardDto> GetAsync(DateTime? from, DateTime? to, CancellationToken ct = default)
    {
        var lowStock = (await _products.ListAsync(null, null, lowStockOnly: true, ct))
            .Select(ProductDto.From)
            .ToList();
        var processedEvents = await _eventLogs.CountAsync(ct);
        var brokerStatus = _brokerHealth.GetStatus();

        // When no date filter is specified, serve counts and totals directly from the materialized DashboardSnapshot read model
        if (from is null && to is null && _snapshots is not null)
        {
            var snapshot = await _snapshots.GetAsync(ct);
            if (snapshot is not null)
            {
                return new DashboardDto(
                    ProductsCount: snapshot.ProductsCount,
                    LowStockCount: snapshot.LowStockCount,
                    OrdersCount: snapshot.OrdersCount,
                    TotalStockValue: snapshot.TotalStockValue,
                    LowStockProducts: lowStock,
                    ActiveAlertsCount: snapshot.ActiveAlertsCount,
                    ProcessedEventsCount: processedEvents,
                    BrokerStatus: brokerStatus);
            }
        }

        // Date-filtered queries or cold start before first projection use SQL aggregations (never full-table load)
        var metrics = await _products.GetInventoryMetricsAsync(ct);
        return new DashboardDto(
            ProductsCount: metrics.ProductsCount,
            LowStockCount: metrics.LowStockCount,
            OrdersCount: await _orders.CountAsync(from, to, ct),
            TotalStockValue: metrics.TotalStockValue,
            LowStockProducts: lowStock,
            ActiveAlertsCount: await _alerts.CountActiveAsync(ct),
            ProcessedEventsCount: processedEvents,
            BrokerStatus: brokerStatus);
    }
}

public class EventQueryService
{
    private readonly IEventLogRepository _eventLogs;
    private readonly IStockAlertRepository _alerts;

    public EventQueryService(IEventLogRepository eventLogs, IStockAlertRepository alerts)
    {
        _eventLogs = eventLogs;
        _alerts = alerts;
    }

    public async Task<List<EventLogDto>> ListEventsAsync(string? eventType, int limit = 50, CancellationToken ct = default)
    {
        var clamped = Math.Clamp(limit, 1, 200);
        var logs = await _eventLogs.ListAsync(eventType, clamped, ct);
        return logs.Select(EventLogDto.From).ToList();
    }

    public async Task<PagedResult<EventLogDto>> ListEventsPagedAsync(
        string? eventType,
        int page = 1,
        int pageSize = 20,
        CancellationToken ct = default)
    {
        var safePage = Math.Max(1, page);
        var safeSize = Math.Clamp(pageSize, 1, 100);
        var (items, total) = await _eventLogs.ListPagedAsync(eventType, safePage, safeSize, ct);
        return PagedResult.Create(items.Select(EventLogDto.From).ToList(), safePage, safeSize, total);
    }

    public async Task<List<StockAlertDto>> ListAlertsAsync(bool activeOnly = true, CancellationToken ct = default)
    {
        var alerts = await _alerts.ListAsync(activeOnly, ct);
        return alerts.Select(StockAlertDto.From).ToList();
    }
}
