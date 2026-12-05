using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using StockFlow.Application;
using StockFlow.Application.Events;
using StockFlow.Domain.Events;
using StockFlow.Infrastructure;

namespace StockFlow.Tests;

public class TodoFeaturesTests : IDisposable
{
    private readonly AppDbContext _db;
    private readonly CategoryRepository _categoryRepo;
    private readonly ProductRepository _productRepo;
    private readonly OrderRepository _orderRepo;
    private readonly EventLogRepository _eventLogRepo;
    private readonly StockAlertRepository _alertRepo;
    private readonly DashboardSnapshotRepository _snapshotRepo;
    private readonly UserRepository _userRepo;
    private readonly UnitOfWork _uow;
    private readonly CategoryService _categories;
    private readonly ProductService _products;
    private readonly OrderService _orders;
    private readonly EventQueryService _events;
    private readonly AuthService _auth;

    public TodoFeaturesTests()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        _db = new AppDbContext(options);

        _categoryRepo = new CategoryRepository(_db);
        _productRepo = new ProductRepository(_db);
        _orderRepo = new OrderRepository(_db);
        _eventLogRepo = new EventLogRepository(_db);
        _alertRepo = new StockAlertRepository(_db);
        _snapshotRepo = new DashboardSnapshotRepository(_db);
        _userRepo = new UserRepository(_db);
        _uow = new UnitOfWork(_db);

        _categories = new CategoryService(_categoryRepo, _uow);
        _products = new ProductService(_productRepo, _uow, _categoryRepo);
        _orders = new OrderService(_orderRepo, _productRepo, _uow);
        _events = new EventQueryService(_eventLogRepo, _alertRepo);

        var jwtOpts = Options.Create(new JwtSettings
        {
            Issuer = "StockFlow",
            Audience = "StockFlow",
            ExpiresMinutes = 60,
            RefreshTokenExpirationDays = 7,
            Secret = "test-secret-key-0123456789abcdef0123456789abcdef"
        });
        _auth = new AuthService(_userRepo, new Pbkdf2PasswordHasher(), new JwtTokenService(jwtOpts), _uow, jwtOpts);
    }

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task RegisterAndLogin_HashesPasswordAndIssuesTokenPair()
    {
        var registered = await _auth.RegisterAsync(new RegisterRequest("alice", "alice@example.com", "secret123"));

        Assert.Equal("alice", registered.Username);
        Assert.Equal("Customer", registered.Role);
        Assert.False(string.IsNullOrWhiteSpace(registered.Token));
        Assert.False(string.IsNullOrWhiteSpace(registered.RefreshToken));

        var dbUser = await _db.Users.FirstAsync(u => u.Username == "alice");
        Assert.NotEqual("secret123", dbUser.PasswordHash);
        Assert.Contains(await _db.OutboxMessages.ToListAsync(), m => m.RoutingKey == "user.registered");

        var loggedIn = await _auth.LoginAsync(new LoginRequest("alice", "secret123"));
        Assert.NotNull(loggedIn);
        Assert.Equal("alice", loggedIn!.Username);

        var wrongPass = await _auth.LoginAsync(new LoginRequest("alice", "wrongpass"));
        Assert.Null(wrongPass);
    }

    [Fact]
    public async Task RefreshToken_RotatesToken_AndRejectsReusedToken()
    {
        var initial = await _auth.RegisterAsync(new RegisterRequest("bob", "bob@example.com", "secret123"));

        var rotated = await _auth.RefreshAsync(new RefreshTokenRequest(initial.RefreshToken));
        Assert.NotNull(rotated);
        Assert.NotEqual(initial.RefreshToken, rotated!.RefreshToken);

        // Old refresh token was revoked upon rotation and must be rejected
        var reused = await _auth.RefreshAsync(new RefreshTokenRequest(initial.RefreshToken));
        Assert.Null(reused);
    }

    [Fact]
    public async Task RevokeRefreshToken_PreventsFurtherRefresh()
    {
        var initial = await _auth.RegisterAsync(new RegisterRequest("carol", "carol@example.com", "secret123"));

        var revoked = await _auth.RevokeAsync(new RefreshTokenRequest(initial.RefreshToken));
        Assert.True(revoked);

        var afterRevoke = await _auth.RefreshAsync(new RefreshTokenRequest(initial.RefreshToken));
        Assert.Null(afterRevoke);
    }

    [Fact]
    public async Task CategoryEntity_LinksToProducts_AndBlocksDeleteWhenInUse()
    {
        var cat = await _categories.CreateAsync(new CreateCategoryRequest("Audio", "Headsets and mics"));
        var prod = await _products.CreateAsync(new CreateProductRequest("Headset", "HS-1", "Audio", 199m, 10, 2, cat.Id));

        Assert.Equal(cat.Id, prod.CategoryId);
        Assert.Equal("Audio", prod.Category);

        // Cannot delete category while products reference it
        await Assert.ThrowsAsync<InvalidOperationException>(() => _categories.DeleteAsync(cat.Id));

        // After deleting product, category can be deleted
        await _products.DeleteAsync(prod.Id);
        await _categories.DeleteAsync(cat.Id);

        Assert.Contains(await _db.OutboxMessages.ToListAsync(), m => m.RoutingKey == "category.created");
        Assert.Contains(await _db.OutboxMessages.ToListAsync(), m => m.RoutingKey == "category.deleted");
    }

    [Fact]
    public async Task Pagination_ReturnsExpectedPagesAndCounts()
    {
        for (var i = 1; i <= 5; i++)
        {
            await _products.CreateAsync(new CreateProductRequest($"Item {i:D2}", $"SKU-{i:D2}", "General", 10m * i, 20, 2));
        }

        var page1 = await _products.ListPagedAsync(null, null, null, false, page: 1, pageSize: 2);
        var page3 = await _products.ListPagedAsync(null, null, null, false, page: 3, pageSize: 2);

        Assert.Equal(5, page1.TotalCount);
        Assert.Equal(3, page1.TotalPages);
        Assert.Equal(2, page1.Items.Count);
        Assert.Single(page3.Items);

        // Orders pagination
        var firstProd = page1.Items[0];
        for (var i = 0; i < 3; i++)
            await _orders.CreateAsync(new CreateOrderRequest(new List<CreateOrderItemRequest> { new(firstProd.Id, 1) }));

        var ordersPage = await _orders.ListPagedAsync(null, null, null, page: 1, pageSize: 2);
        Assert.Equal(3, ordersPage.TotalCount);
        Assert.Equal(2, ordersPage.TotalPages);
        Assert.Equal(2, ordersPage.Items.Count);
    }

    [Fact]
    public async Task EventProcessing_BroadcastsRealtimeNotifications()
    {
        var spy = new SpyRealtimeNotifier();
        var processor = new EventProcessingService(_eventLogRepo, _alertRepo, _productRepo, _orderRepo, _snapshotRepo, _uow, spy);

        var lowEvt = new LowStockAlertEvent(Guid.NewGuid(), "MS-1", "Mouse", 1, 5);
        var envelope = new EventEnvelope(lowEvt.EventId, lowEvt.EventType, lowEvt.RoutingKey, JsonSerializer.Serialize(lowEvt), lowEvt.OccurredAt);

        await processor.HandleAuditAsync(envelope, "stockflow.audit.queue");
        await processor.HandleStockAlertAsync(envelope);
        await processor.HandleDashboardProjectionAsync(envelope);

        Assert.Single(spy.Events);
        Assert.Single(spy.Alerts);
        Assert.Equal(1, spy.DashboardUpdates);

        var pagedEvents = await _events.ListEventsPagedAsync(null, page: 1, pageSize: 10);
        Assert.Equal(1, pagedEvents.TotalCount);
    }

    private sealed class SpyRealtimeNotifier : IRealtimeNotifier
    {
        public List<EventLogDto> Events { get; } = new();
        public List<StockAlertDto> Alerts { get; } = new();
        public int DashboardUpdates { get; private set; }

        public Task BroadcastEventAsync(EventLogDto eventLog, CancellationToken ct = default)
        {
            Events.Add(eventLog);
            return Task.CompletedTask;
        }

        public Task BroadcastAlertAsync(StockAlertDto alert, CancellationToken ct = default)
        {
            Alerts.Add(alert);
            return Task.CompletedTask;
        }

        public List<(Guid UserId, UserOrderNotificationDto Notification)> UserOrderNotifications { get; } = new();

        public Task BroadcastDashboardUpdatedAsync(CancellationToken ct = default)
        {
            DashboardUpdates++;
            return Task.CompletedTask;
        }

        public Task NotifyUserOrderUpdatedAsync(Guid userId, UserOrderNotificationDto notification, CancellationToken ct = default)
        {
            UserOrderNotifications.Add((userId, notification));
            return Task.CompletedTask;
        }
    }
}
