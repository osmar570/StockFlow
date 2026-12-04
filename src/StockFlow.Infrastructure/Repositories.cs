using Microsoft.EntityFrameworkCore;
using StockFlow.Application;
using StockFlow.Domain.Entities;

namespace StockFlow.Infrastructure;

public class ProductRepository : IProductRepository
{
    private readonly AppDbContext _db;
    public ProductRepository(AppDbContext db) => _db = db;

    public async Task<List<Product>> ListAsync(string? search, string? category, bool lowStockOnly, CancellationToken ct = default)
    {
        var query = _db.Products.AsQueryable();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim().ToLowerInvariant();
            query = query.Where(p => p.Name.ToLower().Contains(s) || p.Sku.ToLower().Contains(s));
        }
        if (!string.IsNullOrWhiteSpace(category))
            query = query.Where(p => p.Category == category);
        if (lowStockOnly)
            query = query.Where(p => p.StockQuantity <= p.MinimumStock);
        return await query.OrderBy(p => p.Name).ToListAsync(ct);
    }

    public Task<Product?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        _db.Products.FirstOrDefaultAsync(p => p.Id == id, ct);

    public Task<Product?> GetBySkuAsync(string sku, CancellationToken ct = default) =>
        _db.Products.FirstOrDefaultAsync(p => p.Sku == sku, ct);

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

    public Task<int> CountAsync(CancellationToken ct = default) => _db.Products.CountAsync(ct);
}

public class OrderRepository : IOrderRepository
{
    private readonly AppDbContext _db;
    public OrderRepository(AppDbContext db) => _db = db;

    public async Task<List<Order>> ListAsync(OrderStatus? status, DateTime? from, DateTime? to, CancellationToken ct = default)
    {
        var query = _db.Orders.Include(o => o.Items).AsQueryable();
        if (status is not null) query = query.Where(o => o.Status == status);
        if (from is not null) query = query.Where(o => o.CreatedAt >= from.Value);
        if (to is not null) query = query.Where(o => o.CreatedAt <= to.Value);
        return await query.OrderByDescending(o => o.CreatedAt).ToListAsync(ct);
    }

    public Task<Order?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        _db.Orders.Include(o => o.Items).FirstOrDefaultAsync(o => o.Id == id, ct);

    public Task<int> NextOrderNumberAsync(CancellationToken ct = default) =>
        _db.Orders.CountAsync(ct).ContinueWith(t => t.Result + 1, ct);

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

public class UnitOfWork : IUnitOfWork
{
    private readonly AppDbContext _db;
    public UnitOfWork(AppDbContext db) => _db = db;
    public Task SaveChangesAsync(CancellationToken ct = default) => _db.SaveChangesAsync(ct);
}
