using StockFlow.Domain.Entities;

namespace StockFlow.Application;

/// <summary>Persistence ports. Implemented in StockFlow.Infrastructure.</summary>
public interface ICategoryRepository
{
    Task<List<(Category Category, int ProductsCount)>> ListWithCountsAsync(CancellationToken ct = default);
    Task<Category?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<Category?> GetByNameAsync(string name, CancellationToken ct = default);
    Task<bool> HasProductsAsync(Guid categoryId, CancellationToken ct = default);
    Task AddAsync(Category category, CancellationToken ct = default);
    Task UpdateAsync(Category category, CancellationToken ct = default);
    Task DeleteAsync(Category category, CancellationToken ct = default);
}

public interface IUserRepository
{
    Task<List<User>> ListAllAsync(CancellationToken ct = default);
    Task<User?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<User?> GetByUsernameAsync(string username, CancellationToken ct = default);
    Task<User?> GetByEmailAsync(string email, CancellationToken ct = default);
    Task<int> CountByRoleAsync(string role, CancellationToken ct = default);
    Task AddAsync(User user, CancellationToken ct = default);
    Task UpdateAsync(User user, CancellationToken ct = default);
    Task<RefreshToken?> GetRefreshTokenAsync(string token, CancellationToken ct = default);
    Task<List<RefreshToken>> ListActiveRefreshTokensByFamilyAsync(Guid familyId, CancellationToken ct = default);
    Task AddRefreshTokenAsync(RefreshToken refreshToken, CancellationToken ct = default);
    Task UpdateRefreshTokenAsync(RefreshToken refreshToken, CancellationToken ct = default);
}

public interface ISystemSettingRepository
{
    Task<string?> GetValueAsync(string key, CancellationToken ct = default);
    Task SetValueAsync(string key, string value, CancellationToken ct = default);
}

public interface IIdempotencyRepository
{
    Task<IdempotencyRecord?> GetAsync(string key, Guid userId, string endpoint, CancellationToken ct = default);
    Task AddAsync(IdempotencyRecord record, CancellationToken ct = default);
}

/// <summary>Database-side aggregated inventory metrics without loading full product entities into memory.</summary>
public sealed record ProductInventoryMetrics(int ProductsCount, int LowStockCount, decimal TotalStockValue);

public interface IProductRepository
{
    Task<List<Product>> ListAsync(string? search, string? category, bool lowStockOnly, CancellationToken ct = default);
    Task<(List<Product> Items, int TotalCount)> ListPagedAsync(string? search, string? category, Guid? categoryId, bool lowStockOnly, int page, int pageSize, CancellationToken ct = default);
    Task<ProductInventoryMetrics> GetInventoryMetricsAsync(CancellationToken ct = default);
    Task<Product?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<Product?> GetByIdForUpdateAsync(Guid id, CancellationToken ct = default);
    Task<Product?> GetBySkuAsync(string sku, CancellationToken ct = default);
    Task AddAsync(Product product, CancellationToken ct = default);
    Task UpdateAsync(Product product, CancellationToken ct = default);
    Task DeleteAsync(Product product, CancellationToken ct = default);
    Task<int> CountAsync(CancellationToken ct = default);
}

public interface IOrderRepository
{
    Task<List<Order>> ListAsync(OrderStatus? status, DateTime? from, DateTime? to, CancellationToken ct = default);
    Task<(List<Order> Items, int TotalCount)> ListPagedAsync(OrderStatus? status, DateTime? from, DateTime? to, int page, int pageSize, CancellationToken ct = default);
    Task<(List<Order> Items, int TotalCount)> ListByUserPagedAsync(Guid userId, int page, int pageSize, CancellationToken ct = default);
    Task<List<Order>> ListExpiredAwaitingPaymentAsync(DateTime utcNow, CancellationToken ct = default);
    Task<List<Order>> ListExpiredAwaitingPaymentForUpdateAsync(DateTime utcNow, int batchSize = 50, CancellationToken ct = default);
    Task<Order?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<Order?> GetByIdForUpdateAsync(Guid id, CancellationToken ct = default);
    Task<int> NextOrderNumberAsync(CancellationToken ct = default);
    Task AddAsync(Order order, CancellationToken ct = default);
    Task UpdateAsync(Order order, CancellationToken ct = default);
    Task<int> CountAsync(DateTime? from, DateTime? to, CancellationToken ct = default);
}

public interface IEventLogRepository
{
    Task<List<EventLog>> ListAsync(string? eventType, int limit = 50, CancellationToken ct = default);
    Task<(List<EventLog> Items, int TotalCount)> ListPagedAsync(string? eventType, int page, int pageSize, CancellationToken ct = default);
    Task<bool> ExistsAsync(Guid eventId, string queueName, CancellationToken ct = default);
    Task AddAsync(EventLog log, CancellationToken ct = default);
    Task<int> CountAsync(CancellationToken ct = default);
}

public interface IStockAlertRepository
{
    Task<List<StockAlert>> ListAsync(bool activeOnly = true, CancellationToken ct = default);
    Task<StockAlert?> GetActiveByProductIdAsync(Guid productId, CancellationToken ct = default);
    Task AddAsync(StockAlert alert, CancellationToken ct = default);
    Task UpdateAsync(StockAlert alert, CancellationToken ct = default);
    Task<int> CountActiveAsync(CancellationToken ct = default);
}

public interface IDashboardSnapshotRepository
{
    Task<DashboardSnapshot?> GetAsync(CancellationToken ct = default);
    Task UpsertAsync(DashboardSnapshot snapshot, CancellationToken ct = default);
}

public interface IUnitOfWork
{
    Task SaveChangesAsync(CancellationToken ct = default);
    Task<T> ExecuteInTransactionAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken ct = default);
}
