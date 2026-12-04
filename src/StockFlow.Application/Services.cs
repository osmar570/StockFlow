using StockFlow.Domain.Entities;

namespace StockFlow.Application;

public class ProductService
{
    private readonly IProductRepository _products;
    private readonly IUnitOfWork _uow;

    public ProductService(IProductRepository products, IUnitOfWork uow)
    {
        _products = products;
        _uow = uow;
    }

    public async Task<List<ProductDto>> ListAsync(string? search, string? category, bool lowStockOnly, CancellationToken ct = default)
    {
        var products = await _products.ListAsync(search, category, lowStockOnly, ct);
        return products.Select(ProductDto.From).ToList();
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

        var product = new Product
        {
            Name = request.Name.Trim(),
            Sku = request.Sku.Trim(),
            Category = request.Category.Trim(),
            Price = request.Price,
            StockQuantity = request.StockQuantity,
            MinimumStock = request.MinimumStock
        };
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

        product.Name = request.Name.Trim();
        product.Sku = request.Sku.Trim();
        product.Category = request.Category.Trim();
        product.Price = request.Price;
        product.StockQuantity = request.StockQuantity;
        product.MinimumStock = request.MinimumStock;
        product.UpdatedAt = DateTime.UtcNow;

        await _products.UpdateAsync(product, ct);
        await _uow.SaveChangesAsync(ct);
        return ProductDto.From(product);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var product = await _products.GetByIdAsync(id, ct)
            ?? throw new KeyNotFoundException($"Product {id} not found.");
        await _products.DeleteAsync(product, ct);
        await _uow.SaveChangesAsync(ct);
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

    public async Task<OrderDto> GetAsync(Guid id, CancellationToken ct = default)
    {
        var order = await _orders.GetByIdAsync(id, ct)
            ?? throw new KeyNotFoundException($"Order {id} not found.");
        return OrderDto.From(order);
    }

    /// <summary>Creates an order and deducts the ordered quantities from stock. Fails if any item lacks stock.</summary>
    public async Task<OrderDto> CreateAsync(CreateOrderRequest request, CancellationToken ct = default)
    {
        if (request.Items is null || request.Items.Count == 0)
            throw new ArgumentException("An order needs at least one item.");

        var order = new Order
        {
            OrderNumber = $"SF-{await _orders.NextOrderNumberAsync(ct):D4}"
        };

        foreach (var item in request.Items)
        {
            if (item.Quantity <= 0)
                throw new ArgumentException("Item quantity must be greater than zero.");
            var product = await _products.GetByIdAsync(item.ProductId, ct)
                ?? throw new KeyNotFoundException($"Product {item.ProductId} not found.");

            product.DeductStock(item.Quantity); // throws InvalidOperationException when stock is insufficient
            await _products.UpdateAsync(product, ct);

            order.Items.Add(new OrderItem
            {
                OrderId = order.Id,
                ProductId = product.Id,
                ProductName = product.Name,
                UnitPrice = product.Price,
                Quantity = item.Quantity
            });
        }

        await _orders.AddAsync(order, ct);
        await _uow.SaveChangesAsync(ct);
        return OrderDto.From(order);
    }

    /// <summary>Cancels an order and restores the ordered quantities to stock.</summary>
    public async Task<OrderDto> CancelAsync(Guid id, CancellationToken ct = default)
    {
        var order = await _orders.GetByIdAsync(id, ct)
            ?? throw new KeyNotFoundException($"Order {id} not found.");
        order.Cancel();

        foreach (var item in order.Items)
        {
            var product = await _products.GetByIdAsync(item.ProductId, ct);
            if (product is not null)
            {
                product.RestoreStock(item.Quantity);
                await _products.UpdateAsync(product, ct);
            }
        }

        await _orders.UpdateAsync(order, ct);
        await _uow.SaveChangesAsync(ct);
        return OrderDto.From(order);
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

    public DashboardService(IProductRepository products, IOrderRepository orders)
    {
        _products = products;
        _orders = orders;
    }

    public async Task<DashboardDto> GetAsync(DateTime? from, DateTime? to, CancellationToken ct = default)
    {
        var all = await _products.ListAsync(null, null, false, ct);
        var lowStock = all.Where(p => p.IsLowStock).Select(ProductDto.From).ToList();
        return new DashboardDto(
            ProductsCount: all.Count,
            LowStockCount: lowStock.Count,
            OrdersCount: await _orders.CountAsync(from, to, ct),
            TotalStockValue: all.Sum(p => p.Price * p.StockQuantity),
            LowStockProducts: lowStock);
    }
}
