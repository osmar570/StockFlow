using StockFlow.Domain.Entities;

namespace StockFlow.Application;

/// <summary>Persistence ports. Implemented in StockFlow.Infrastructure.</summary>
public interface IProductRepository
{
    Task<List<Product>> ListAsync(string? search, string? category, bool lowStockOnly, CancellationToken ct = default);
    Task<Product?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<Product?> GetBySkuAsync(string sku, CancellationToken ct = default);
    Task AddAsync(Product product, CancellationToken ct = default);
    Task UpdateAsync(Product product, CancellationToken ct = default);
    Task DeleteAsync(Product product, CancellationToken ct = default);
    Task<int> CountAsync(CancellationToken ct = default);
}

public interface IOrderRepository
{
    Task<List<Order>> ListAsync(OrderStatus? status, DateTime? from, DateTime? to, CancellationToken ct = default);
    Task<Order?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<int> NextOrderNumberAsync(CancellationToken ct = default);
    Task AddAsync(Order order, CancellationToken ct = default);
    Task UpdateAsync(Order order, CancellationToken ct = default);
    Task<int> CountAsync(DateTime? from, DateTime? to, CancellationToken ct = default);
}

public interface IUnitOfWork
{
    Task SaveChangesAsync(CancellationToken ct = default);
}
