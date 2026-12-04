using Microsoft.EntityFrameworkCore;
using StockFlow.Application;
using StockFlow.Domain.Entities;
using StockFlow.Infrastructure;

namespace StockFlow.Tests;

public class OrderServiceTests : IDisposable
{
    private readonly AppDbContext _db;
    private readonly OrderService _orders;
    private readonly ProductService _products;

    public OrderServiceTests()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        _db = new AppDbContext(options);
        var productRepo = new ProductRepository(_db);
        var orderRepo = new OrderRepository(_db);
        var uow = new UnitOfWork(_db);
        _orders = new OrderService(orderRepo, productRepo, uow);
        _products = new ProductService(productRepo, uow);
    }

    public void Dispose() => _db.Dispose();

    private async Task<ProductDto> SeedProductAsync(string sku = "KB-001", int stock = 10, decimal price = 100m)
        => await _products.CreateAsync(new CreateProductRequest("Keyboard", sku, "Peripherals", price, stock, 2));

    [Fact]
    public async Task CreateOrder_DeductsStock_AndComputesTotal()
    {
        var product = await SeedProductAsync(stock: 10, price: 100m);

        var order = await _orders.CreateAsync(new CreateOrderRequest(new List<CreateOrderItemRequest>
        {
            new(product.Id, 3)
        }));

        Assert.Equal("SF-0001", order.OrderNumber);
        Assert.Equal(OrderStatus.Created.ToString(), order.Status);
        Assert.Equal(300m, order.TotalAmount);
        var after = await _products.GetAsync(product.Id);
        Assert.Equal(7, after.StockQuantity);
    }

    [Fact]
    public async Task CreateOrder_WhenStockIsInsufficient_FailsWithoutDeducting()
    {
        var product = await SeedProductAsync(stock: 2);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _orders.CreateAsync(new CreateOrderRequest(new List<CreateOrderItemRequest> { new(product.Id, 5) })));

        var after = await _products.GetAsync(product.Id);
        Assert.Equal(2, after.StockQuantity);
    }

    [Fact]
    public async Task CancelOrder_RestoresStock()
    {
        var product = await SeedProductAsync(stock: 10);
        var order = await _orders.CreateAsync(new CreateOrderRequest(new List<CreateOrderItemRequest> { new(product.Id, 4) }));
        Assert.Equal(6, (await _products.GetAsync(product.Id)).StockQuantity);

        var cancelled = await _orders.CancelAsync(order.Id);

        Assert.Equal(OrderStatus.Cancelled.ToString(), cancelled.Status);
        Assert.Equal(10, (await _products.GetAsync(product.Id)).StockQuantity);
    }

    [Fact]
    public async Task CancelOrder_WhenAlreadyCancelled_Throws()
    {
        var product = await SeedProductAsync(stock: 10);
        var order = await _orders.CreateAsync(new CreateOrderRequest(new List<CreateOrderItemRequest> { new(product.Id, 1) }));
        await _orders.CancelAsync(order.Id);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _orders.CancelAsync(order.Id));
    }

    [Fact]
    public async Task CreateProduct_WhenSkuAlreadyExists_Throws()
    {
        await SeedProductAsync(sku: "KB-001");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _products.CreateAsync(new CreateProductRequest("Other", "KB-001", "Peripherals", 10m, 1, 0)));
    }

    [Fact]
    public async Task ListProducts_LowStockOnly_ReturnsOnlyLowStock()
    {
        await SeedProductAsync(sku: "OK-001", stock: 20);
        var low = await _products.CreateAsync(new CreateProductRequest("Low", "LOW-001", "Peripherals", 10m, 1, 5));

        var result = await _products.ListAsync(null, null, lowStockOnly: true);

        Assert.Single(result);
        Assert.Equal(low.Id, result[0].Id);
    }
}
