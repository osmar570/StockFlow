using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using StockFlow.Application;
using StockFlow.Domain.Entities;
using StockFlow.Infrastructure.Messaging;

namespace StockFlow.Infrastructure;

public class CategoryRepository : ICategoryRepository
{
    private readonly AppDbContext _db;
    public CategoryRepository(AppDbContext db) => _db = db;

    public async Task<List<(Category Category, int ProductsCount)>> ListWithCountsAsync(CancellationToken ct = default)
    {
        var rows = await _db.Categories
            .OrderBy(c => c.Name)
            .Select(c => new { Category = c, Count = c.Products.Count })
            .ToListAsync(ct);

        return rows.Select(r => (r.Category, r.Count)).ToList();
    }

    public Task<Category?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        _db.Categories.Include(c => c.Products).FirstOrDefaultAsync(c => c.Id == id, ct);

    public Task<Category?> GetByNameAsync(string name, CancellationToken ct = default)
    {
        var normalized = name.Trim().ToLowerInvariant();
        return _db.Categories.FirstOrDefaultAsync(c => c.Name.ToLower() == normalized, ct);
    }

    public Task<bool> HasProductsAsync(Guid categoryId, CancellationToken ct = default) =>
        _db.Products.AnyAsync(p => p.CategoryId == categoryId, ct);

    public async Task AddAsync(Category category, CancellationToken ct = default) =>
        await _db.Categories.AddAsync(category, ct);

    public Task UpdateAsync(Category category, CancellationToken ct = default)
    {
        _db.Categories.Update(category);
        return Task.CompletedTask;
    }

    public Task DeleteAsync(Category category, CancellationToken ct = default)
    {
        _db.Categories.Remove(category);
        return Task.CompletedTask;
    }
}

public class UserRepository : IUserRepository
{
    private readonly AppDbContext _db;
    public UserRepository(AppDbContext db) => _db = db;

    public Task<List<User>> ListAllAsync(CancellationToken ct = default) =>
        _db.Users.OrderBy(u => u.Username).ToListAsync(ct);

    public Task<User?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        _db.Users.FirstOrDefaultAsync(u => u.Id == id, ct);

    public Task<User?> GetByUsernameAsync(string username, CancellationToken ct = default)
    {
        var normalized = username.Trim().ToLowerInvariant();
        return _db.Users.FirstOrDefaultAsync(u => u.Username.ToLower() == normalized, ct);
    }

    public Task<User?> GetByEmailAsync(string email, CancellationToken ct = default)
    {
        var normalized = email.Trim().ToLowerInvariant();
        return _db.Users.FirstOrDefaultAsync(u => u.Email.ToLower() == normalized, ct);
    }

    public Task<int> CountByRoleAsync(string role, CancellationToken ct = default) =>
        _db.Users.CountAsync(u => u.Role == role && u.IsActive, ct);

    public async Task AddAsync(User user, CancellationToken ct = default) =>
        await _db.Users.AddAsync(user, ct);

    public Task UpdateAsync(User user, CancellationToken ct = default)
    {
        _db.Users.Update(user);
        return Task.CompletedTask;
    }

    public Task<RefreshToken?> GetRefreshTokenAsync(string token, CancellationToken ct = default) =>
        _db.RefreshTokens.Include(t => t.User).FirstOrDefaultAsync(t => t.Token == token, ct);

    public Task<List<RefreshToken>> ListActiveRefreshTokensByFamilyAsync(Guid familyId, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        return _db.RefreshTokens
            .Where(t => t.FamilyId == familyId && t.RevokedAt == null && t.ExpiresAt > now)
            .ToListAsync(ct);
    }

    public async Task AddRefreshTokenAsync(RefreshToken refreshToken, CancellationToken ct = default) =>
        await _db.RefreshTokens.AddAsync(refreshToken, ct);

    public Task UpdateRefreshTokenAsync(RefreshToken refreshToken, CancellationToken ct = default)
    {
        _db.RefreshTokens.Update(refreshToken);
        return Task.CompletedTask;
    }
}

public class SystemSettingRepository : ISystemSettingRepository
{
    private readonly AppDbContext _db;
    public SystemSettingRepository(AppDbContext db) => _db = db;

    public async Task<string?> GetValueAsync(string key, CancellationToken ct = default)
    {
        var item = await _db.SystemSettings.FirstOrDefaultAsync(s => s.Key == key, ct);
        return item?.Value;
    }

    public async Task SetValueAsync(string key, string value, CancellationToken ct = default)
    {
        var existing = await _db.SystemSettings.FirstOrDefaultAsync(s => s.Key == key, ct);
        if (existing is null)
        {
            await _db.SystemSettings.AddAsync(new SystemSetting { Key = key, Value = value, UpdatedAt = DateTime.UtcNow }, ct);
        }
        else
        {
            existing.Value = value;
            existing.UpdatedAt = DateTime.UtcNow;
            _db.SystemSettings.Update(existing);
        }
    }
}

public class IdempotencyRepository : IIdempotencyRepository
{
    private readonly AppDbContext _db;
    public IdempotencyRepository(AppDbContext db) => _db = db;

    public Task<IdempotencyRecord?> GetAsync(string key, Guid userId, string endpoint, CancellationToken ct = default) =>
        _db.IdempotencyRecords.FirstOrDefaultAsync(
            r => r.Key == key && r.UserId == userId && r.Endpoint == endpoint,
            ct);

    public async Task AddAsync(IdempotencyRecord record, CancellationToken ct = default) =>
        await _db.IdempotencyRecords.AddAsync(record, ct);
}

public class ProductRepository : IProductRepository
{
    private readonly AppDbContext _db;
    public ProductRepository(AppDbContext db) => _db = db;

    public async Task<List<Product>> ListAsync(string? search, string? category, bool lowStockOnly, CancellationToken ct = default)
    {
        var query = BuildFilter(search, category, null, lowStockOnly);
        return await query.OrderBy(p => p.Name).ToListAsync(ct);
    }

    public async Task<(List<Product> Items, int TotalCount)> ListPagedAsync(
        string? search, string? category, Guid? categoryId, bool lowStockOnly, int page, int pageSize, CancellationToken ct = default)
    {
        var query = BuildFilter(search, category, categoryId, lowStockOnly);
        var total = await query.CountAsync(ct);
        var items = await query
            .OrderBy(p => p.Name)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);
        return (items, total);
    }

    private IQueryable<Product> BuildFilter(string? search, string? category, Guid? categoryId, bool lowStockOnly)
    {
        var query = _db.Products.Include(p => p.CategoryEntity).AsQueryable();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim().ToLowerInvariant();
            query = query.Where(p => p.Name.ToLower().Contains(s) || p.Sku.ToLower().Contains(s));
        }
        if (categoryId is not null)
            query = query.Where(p => p.CategoryId == categoryId.Value);
        else if (!string.IsNullOrWhiteSpace(category))
            query = query.Where(p => p.Category == category || (p.CategoryEntity != null && p.CategoryEntity.Name == category));
        if (lowStockOnly)
            query = query.Where(p => p.StockQuantity - p.ReservedQuantity <= p.MinimumStock);
        return query;
    }

    public Task<Product?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        _db.Products.Include(p => p.CategoryEntity).FirstOrDefaultAsync(p => p.Id == id, ct);

    public Task<Product?> GetByIdForUpdateAsync(Guid id, CancellationToken ct = default)
    {
        if (!_db.Database.IsRelational())
            return GetByIdAsync(id, ct);

        return _db.Products
            .FromSqlInterpolated($"SELECT * FROM \"Products\" WHERE \"Id\" = {id} FOR UPDATE")
            .Include(p => p.CategoryEntity)
            .FirstOrDefaultAsync(ct);
    }

    public Task<Product?> GetBySkuAsync(string sku, CancellationToken ct = default) =>
        _db.Products.Include(p => p.CategoryEntity).FirstOrDefaultAsync(p => p.Sku == sku, ct);

    public async Task AddAsync(Product product, CancellationToken ct = default) =>
        await _db.Products.AddAsync(product, ct);

    public Task UpdateAsync(Product product, CancellationToken ct = default)
    {
        _db.Products.Update(product);
        return Task.CompletedTask;
    }

    public Task DeleteAsync(Product product, CancellationToken ct = default)
    {
        _db.Products.Remove(product);
        return Task.CompletedTask;
    }

    public async Task<ProductInventoryMetrics> GetInventoryMetricsAsync(CancellationToken ct = default)
    {
        var totalProducts = await _db.Products.CountAsync(ct);
        var lowStockCount = await _db.Products.CountAsync(p => p.StockQuantity - p.ReservedQuantity <= p.MinimumStock, ct);
        var totalStockValue = await _db.Products.SumAsync(p => (decimal?)(p.Price * p.StockQuantity), ct) ?? 0m;
        return new ProductInventoryMetrics(totalProducts, lowStockCount, totalStockValue);
    }

    public Task<int> CountAsync(CancellationToken ct = default) => _db.Products.CountAsync(ct);
}

public class OrderRepository : IOrderRepository
{
    private readonly AppDbContext _db;
    public OrderRepository(AppDbContext db) => _db = db;

    public async Task<List<Order>> ListAsync(OrderStatus? status, DateTime? from, DateTime? to, CancellationToken ct = default)
    {
        var query = BuildFilter(status, from, to);
        return await query.OrderByDescending(o => o.CreatedAt).ToListAsync(ct);
    }

    public async Task<(List<Order> Items, int TotalCount)> ListPagedAsync(
        OrderStatus? status, DateTime? from, DateTime? to, int page, int pageSize, CancellationToken ct = default)
    {
        var query = BuildFilter(status, from, to);
        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(o => o.CreatedAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);
        return (items, total);
    }

    public async Task<(List<Order> Items, int TotalCount)> ListByUserPagedAsync(
        Guid userId, int page, int pageSize, CancellationToken ct = default)
    {
        var query = _db.Orders.Include(o => o.Items).Where(o => o.UserId == userId);
        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(o => o.CreatedAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);
        return (items, total);
    }

    public Task<List<Order>> ListExpiredAwaitingPaymentAsync(DateTime utcNow, CancellationToken ct = default) =>
        _db.Orders
            .Include(o => o.Items)
            .Where(o => o.Status == OrderStatus.AwaitingPayment && o.PaymentExpiresAt != null && o.PaymentExpiresAt <= utcNow)
            .ToListAsync(ct);

    public Task<List<Order>> ListExpiredAwaitingPaymentForUpdateAsync(DateTime utcNow, int batchSize = 50, CancellationToken ct = default)
    {
        if (!_db.Database.IsRelational())
            return ListExpiredAwaitingPaymentAsync(utcNow, ct);

        var status = OrderStatus.AwaitingPayment.ToString();
        return _db.Orders
            .FromSqlInterpolated($"""
                SELECT * FROM "Orders"
                WHERE "Status" = {status} AND "PaymentExpiresAt" IS NOT NULL AND "PaymentExpiresAt" <= {utcNow}
                ORDER BY "PaymentExpiresAt"
                LIMIT {batchSize}
                FOR UPDATE SKIP LOCKED
                """)
            .Include(o => o.Items)
            .ToListAsync(ct);
    }

    private IQueryable<Order> BuildFilter(OrderStatus? status, DateTime? from, DateTime? to)
    {
        var query = _db.Orders.Include(o => o.Items).AsQueryable();
        if (status is not null) query = query.Where(o => o.Status == status);
        if (from is not null) query = query.Where(o => o.CreatedAt >= from.Value);
        if (to is not null) query = query.Where(o => o.CreatedAt <= to.Value);
        return query;
    }

    public Task<Order?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        _db.Orders.Include(o => o.Items).FirstOrDefaultAsync(o => o.Id == id, ct);

    public Task<Order?> GetByIdForUpdateAsync(Guid id, CancellationToken ct = default)
    {
        if (!_db.Database.IsRelational())
            return GetByIdAsync(id, ct);

        return _db.Orders
            .FromSqlInterpolated($"SELECT * FROM \"Orders\" WHERE \"Id\" = {id} FOR UPDATE")
            .Include(o => o.Items)
            .FirstOrDefaultAsync(ct);
    }

    public async Task<int> NextOrderNumberAsync(CancellationToken ct = default)
    {
        if (!_db.Database.IsRelational())
            return await _db.Orders.CountAsync(ct) + 1;

        var conn = _db.Database.GetDbConnection();
        var shouldClose = conn.State != ConnectionState.Open;
        if (shouldClose)
            await conn.OpenAsync(ct);

        try
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT nextval('order_number_seq')::int";
            if (_db.Database.CurrentTransaction is { } currentTx)
                cmd.Transaction = currentTx.GetDbTransaction();

            var scalar = await cmd.ExecuteScalarAsync(ct);
            return Convert.ToInt32(scalar);
        }
        finally
        {
            if (shouldClose && conn.State == ConnectionState.Open)
                await conn.CloseAsync();
        }
    }

    public async Task AddAsync(Order order, CancellationToken ct = default) =>
        await _db.Orders.AddAsync(order, ct);

    public Task UpdateAsync(Order order, CancellationToken ct = default)
    {
        _db.Orders.Update(order);
        return Task.CompletedTask;
    }

    public Task<int> CountAsync(DateTime? from, DateTime? to, CancellationToken ct = default)
    {
        var query = _db.Orders.AsQueryable();
        if (from is not null) query = query.Where(o => o.CreatedAt >= from.Value);
        if (to is not null) query = query.Where(o => o.CreatedAt <= to.Value);
        return query.CountAsync(ct);
    }
}

public class EventLogRepository : IEventLogRepository
{
    private readonly AppDbContext _db;
    public EventLogRepository(AppDbContext db) => _db = db;

    public async Task<List<EventLog>> ListAsync(string? eventType, int limit = 50, CancellationToken ct = default)
    {
        var query = BuildFilter(eventType);
        return await query
            .OrderByDescending(e => e.ProcessedAt)
            .ThenByDescending(e => e.OccurredAt)
            .Take(limit)
            .ToListAsync(ct);
    }

    public async Task<(List<EventLog> Items, int TotalCount)> ListPagedAsync(
        string? eventType, int page, int pageSize, CancellationToken ct = default)
    {
        var query = BuildFilter(eventType);
        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(e => e.ProcessedAt)
            .ThenByDescending(e => e.OccurredAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);
        return (items, total);
    }

    private IQueryable<EventLog> BuildFilter(string? eventType)
    {
        var query = _db.EventLogs.AsQueryable();
        if (!string.IsNullOrWhiteSpace(eventType))
        {
            var filter = eventType.Trim().ToLowerInvariant();
            query = query.Where(e => e.EventType.ToLower().Contains(filter) || e.RoutingKey.ToLower().Contains(filter));
        }
        return query;
    }

    public Task<bool> ExistsAsync(Guid eventId, string queueName, CancellationToken ct = default) =>
        _db.EventLogs.AnyAsync(e => e.EventId == eventId && e.QueueName == queueName, ct);

    public async Task AddAsync(EventLog log, CancellationToken ct = default) =>
        await _db.EventLogs.AddAsync(log, ct);

    public Task<int> CountAsync(CancellationToken ct = default) =>
        _db.EventLogs.CountAsync(ct);
}

public class StockAlertRepository : IStockAlertRepository
{
    private readonly AppDbContext _db;
    public StockAlertRepository(AppDbContext db) => _db = db;

    public async Task<List<StockAlert>> ListAsync(bool activeOnly = true, CancellationToken ct = default)
    {
        var query = _db.StockAlerts.AsQueryable();
        if (activeOnly)
            query = query.Where(a => a.Status == StockAlertStatus.Active);
        return await query.OrderByDescending(a => a.TriggeredAt).ToListAsync(ct);
    }

    public Task<StockAlert?> GetActiveByProductIdAsync(Guid productId, CancellationToken ct = default) =>
        _db.StockAlerts.FirstOrDefaultAsync(a => a.ProductId == productId && a.Status == StockAlertStatus.Active, ct);

    public async Task AddAsync(StockAlert alert, CancellationToken ct = default) =>
        await _db.StockAlerts.AddAsync(alert, ct);

    public Task UpdateAsync(StockAlert alert, CancellationToken ct = default)
    {
        _db.StockAlerts.Update(alert);
        return Task.CompletedTask;
    }

    public Task<int> CountActiveAsync(CancellationToken ct = default) =>
        _db.StockAlerts.CountAsync(a => a.Status == StockAlertStatus.Active, ct);
}

public class DashboardSnapshotRepository : IDashboardSnapshotRepository
{
    private readonly AppDbContext _db;
    public DashboardSnapshotRepository(AppDbContext db) => _db = db;

    public Task<DashboardSnapshot?> GetAsync(CancellationToken ct = default) =>
        _db.DashboardSnapshots.FirstOrDefaultAsync(s => s.Id == 1, ct);

    public async Task UpsertAsync(DashboardSnapshot snapshot, CancellationToken ct = default)
    {
        var existing = await _db.DashboardSnapshots.FirstOrDefaultAsync(s => s.Id == 1, ct);
        if (existing is null)
        {
            snapshot.Id = 1;
            await _db.DashboardSnapshots.AddAsync(snapshot, ct);
        }
        else
        {
            existing.ProductsCount = snapshot.ProductsCount;
            existing.LowStockCount = snapshot.LowStockCount;
            existing.OrdersCount = snapshot.OrdersCount;
            existing.ActiveAlertsCount = snapshot.ActiveAlertsCount;
            existing.TotalStockValue = snapshot.TotalStockValue;
            existing.UpdatedAt = snapshot.UpdatedAt;
            _db.DashboardSnapshots.Update(existing);
        }
    }
}

public class UnitOfWork : IUnitOfWork
{
    private readonly AppDbContext _db;
    private readonly OutboxSignal? _outboxSignal;

    public UnitOfWork(AppDbContext db, OutboxSignal? outboxSignal = null)
    {
        _db = db;
        _outboxSignal = outboxSignal;
    }

    public async Task SaveChangesAsync(CancellationToken ct = default)
    {
        var stagedCount = _db.StageDomainEventsToOutbox();
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new ConcurrencyConflictException(
                "The resource was modified by another concurrent request. Please retry.", ex);
        }

        if (stagedCount > 0)
            _outboxSignal?.Notify();
    }

    public async Task<T> ExecuteInTransactionAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken ct = default)
    {
        if (!_db.Database.IsRelational() || _db.Database.CurrentTransaction is not null)
            return await operation(ct);

        await using var tx = await _db.Database.BeginTransactionAsync(ct);
        var result = await operation(ct);
        await tx.CommitAsync(ct);
        return result;
    }
}
