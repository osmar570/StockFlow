using Microsoft.EntityFrameworkCore;
using StockFlow.Application;
using StockFlow.Application.Events;
using StockFlow.Domain.Entities;
using StockFlow.Infrastructure;

namespace StockFlow.Tests;

public class CategoryAndPaginationTests : IDisposable
{
    private readonly AppDbContext _db;
    private readonly CategoryService _categories;
    private readonly ProductService _products;
    private readonly OrderService _orders;
    private readonly EventQueryService _events;
    private readonly DashboardService _dashboard;

    public CategoryAndPaginationTests()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        _db = new AppDbContext(options);

        var catRepo = new CategoryRepository(_db);
        var prodRepo = new ProductRepository(_db);
        var orderRepo = new OrderRepository(_db);
        var eventRepo = new EventLogRepository(_db);
        var alertRepo = new StockAlertRepository(_db);
        var uow = new UnitOfWork(_db);

        _categories = new CategoryService(catRepo, uow);
        _products = new ProductService(prodRepo, uow, catRepo);
        _orders = new OrderService(orderRepo, prodRepo, uow);
        _events = new EventQueryService(eventRepo, alertRepo);
        _dashboard = new DashboardService(prodRepo, orderRepo, alertRepo, eventRepo, new FakeBrokerHealth("Connected"));
    }

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task CategoryService_CrudValidationAndCounts()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _categories.CreateAsync(new CreateCategoryRequest("   ")));

        var peripherals = await _categories.CreateAsync(new CreateCategoryRequest("Peripherals", "Mice & Keyboards"));
        var displays = await _categories.CreateAsync(new CreateCategoryRequest("Displays", "Monitors"));

        // Case-insensitive duplicate rejected
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _categories.CreateAsync(new CreateCategoryRequest("peripherals")));

        // Update valid + duplicate check + missing check
        var updated = await _categories.UpdateAsync(displays.Id, new UpdateCategoryRequest("Monitors", "4K Displays"));
        Assert.Equal("Monitors", updated.Name);
        Assert.Equal("4K Displays", updated.Description);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _categories.UpdateAsync(displays.Id, new UpdateCategoryRequest("Peripherals", "")));
        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            _categories.UpdateAsync(Guid.NewGuid(), new UpdateCategoryRequest("Other", "")));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => _categories.GetAsync(Guid.NewGuid()));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => _categories.DeleteAsync(Guid.NewGuid()));

        await _products.CreateAsync(new CreateProductRequest("Mouse", "MS-1", "Peripherals", 100m, 10, 2, peripherals.Id));
        var list = await _categories.ListAsync();
        Assert.Equal(2, list.Count);
        Assert.Equal(1, list.First(c => c.Id == peripherals.Id).ProductsCount);
        Assert.Equal(0, list.First(c => c.Id == displays.Id).ProductsCount);
    }

    [Fact]
    public async Task ProductService_ResolvesAutoCreatesAndValidatesCategories()
    {
        // Auto-creates category entity when only category name is passed
        var p1 = await _products.CreateAsync(new CreateProductRequest("Router", "RT-1", "Networking", 300m, 10, 2));
        Assert.NotNull(p1.CategoryId);
        Assert.Equal("Networking", p1.Category);

        // Reuses existing category on second product
        var p2 = await _products.CreateAsync(new CreateProductRequest("Switch", "SW-1", "networking", 200m, 5, 1));
        Assert.Equal(p1.CategoryId, p2.CategoryId);

        // Unknown CategoryId throws KeyNotFoundException
        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            _products.CreateAsync(new CreateProductRequest("Bad", "BD-1", "", 10m, 1, 0, Guid.NewGuid())));

        // Update product switches category and stages ProductUpdatedEvent
        var cables = await _categories.CreateAsync(new CreateCategoryRequest("Cables"));
        var updated = await _products.UpdateAsync(p1.Id, new UpdateProductRequest("Router Pro", "RT-1", "", 350m, 1, 2, cables.Id));
        Assert.Equal(cables.Id, updated.CategoryId);
        Assert.Equal("Cables", updated.Category);
        Assert.True(updated.IsLowStock);

        // Duplicate SKU on update rejected
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _products.UpdateAsync(p2.Id, new UpdateProductRequest("Switch", "RT-1", "Cables", 200m, 5, 1, cables.Id)));
    }

    [Fact]
    public async Task ProductAndOrderPagination_AppliesFiltersAndClampsBounds()
    {
        var catA = await _categories.CreateAsync(new CreateCategoryRequest("CatA"));
        var catB = await _categories.CreateAsync(new CreateCategoryRequest("CatB"));

        var p1 = await _products.CreateAsync(new CreateProductRequest("Alpha", "AL-1", "CatA", 10m, 10, 2, catA.Id));
        await _products.CreateAsync(new CreateProductRequest("Beta", "BT-1", "CatA", 20m, 1, 5, catA.Id));
        await _products.CreateAsync(new CreateProductRequest("Gamma", "GM-1", "CatB", 30m, 20, 2, catB.Id));

        // Filter by categoryId
        var byCatA = await _products.ListPagedAsync(null, null, catA.Id, false, page: 0, pageSize: 500);
        Assert.Equal(1, byCatA.Page);
        Assert.Equal(100, byCatA.PageSize);
        Assert.Equal(2, byCatA.TotalCount);

        // Search filter
        var search = await _products.ListPagedAsync("gm-1", null, null, false, page: 1, pageSize: 10);
        Assert.Single(search.Items);
        Assert.Equal("Gamma", search.Items[0].Name);

        // Empty page returns TotalPages == 1
        var empty = await _products.ListPagedAsync("does-not-exist", null, null, false, page: 1, pageSize: 10);
        Assert.Empty(empty.Items);
        Assert.Equal(0, empty.TotalCount);
        Assert.Equal(1, empty.TotalPages);

        // Orders status & pagination
        var o1 = await _orders.CreateAsync(new CreateOrderRequest(new List<CreateOrderItemRequest> { new(p1.Id, 1) }));
        var o2 = await _orders.CreateAsync(new CreateOrderRequest(new List<CreateOrderItemRequest> { new(p1.Id, 1) }));
        await _orders.CompleteAsync(o1.Id);
        await _orders.CancelAsync(o2.Id);

        var completed = await _orders.ListPagedAsync(OrderStatus.Completed, null, null, page: 1, pageSize: 5);
        Assert.Single(completed.Items);
        Assert.Equal(o1.Id, completed.Items[0].Id);
    }

    [Fact]
    public async Task DashboardService_AggregatesMetricsAlertsEventsAndBrokerStatus()
    {
        var p1 = await _products.CreateAsync(new CreateProductRequest("Item A", "IA-1", "Cat", 100m, 5, 2));
        var p2 = await _products.CreateAsync(new CreateProductRequest("Item B", "IB-1", "Cat", 50m, 1, 5));
        await _orders.CreateAsync(new CreateOrderRequest(new List<CreateOrderItemRequest> { new(p1.Id, 1) }));

        await _db.StockAlerts.AddAsync(new StockAlert
        {
            ProductId = p2.Id,
            ProductName = p2.Name,
            Sku = p2.Sku,
            CurrentStock = 1,
            MinimumStock = 5,
            Status = StockAlertStatus.Active
        });
        await _db.EventLogs.AddAsync(new EventLog
        {
            EventId = Guid.NewGuid(),
            EventType = "ProductCreatedEvent",
            RoutingKey = "product.created",
            QueueName = "stockflow.audit.queue",
            Summary = "Created",
            Payload = "{}"
        });
        await _db.SaveChangesAsync();

        var dash = await _dashboard.GetAsync(null, null);

        Assert.Equal(2, dash.ProductsCount);
        Assert.Equal(1, dash.LowStockCount);
        Assert.Equal(1, dash.OrdersCount);
        Assert.Equal(450m, dash.TotalStockValue); // 4*100 + 1*50
        Assert.Equal(1, dash.ActiveAlertsCount);
        Assert.Equal(1, dash.ProcessedEventsCount);
        Assert.Equal("Connected", dash.BrokerStatus);

        var filteredEvents = await _events.ListEventsPagedAsync("product.created", page: 1, pageSize: 10);
        Assert.Single(filteredEvents.Items);
    }

    private sealed class FakeBrokerHealth : IBrokerHealthChecker
    {
        private readonly string _status;
        public FakeBrokerHealth(string status) => _status = status;
        public string GetStatus() => _status;
        public bool IsHealthy() => _status == "Connected";
    }
}
