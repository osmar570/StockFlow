using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using StockFlow.Application;
using StockFlow.Domain.Entities;
using StockFlow.Domain.Events;
using StockFlow.Infrastructure.Messaging;

namespace StockFlow.Infrastructure;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OrderItem> OrderItems => Set<OrderItem>();
    public DbSet<User> Users => Set<User>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<SystemSetting> SystemSettings => Set<SystemSetting>();
    public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<EventLog> EventLogs => Set<EventLog>();
    public DbSet<StockAlert> StockAlerts => Set<StockAlert>();
    public DbSet<DashboardSnapshot> DashboardSnapshots => Set<DashboardSnapshot>();

    /// <summary>Captures all pending domain events from tracked aggregates into the transactional Outbox table.</summary>
    public int StageDomainEventsToOutbox()
    {
        var aggregates = ChangeTracker.Entries<IHasDomainEvents>()
            .Where(e => e.Entity.DomainEvents.Count > 0)
            .Select(e => e.Entity)
            .ToList();

        var correlationId = CorrelationContext.Current ?? Activity.Current?.TraceId.ToString();
        var traceParent = Activity.Current?.Id;

        var count = 0;
        foreach (var aggregate in aggregates)
        {
            foreach (var evt in aggregate.DomainEvents)
            {
                OutboxMessages.Add(new OutboxMessage
                {
                    EventId = evt.EventId,
                    EventType = evt.EventType,
                    RoutingKey = evt.RoutingKey,
                    Payload = JsonSerializer.Serialize(evt, evt.GetType()),
                    CorrelationId = correlationId,
                    TraceParent = traceParent,
                    OccurredAt = evt.OccurredAt
                });
                count++;
            }
            aggregate.ClearDomainEvents();
        }
        return count;
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasSequence<int>("order_number_seq")
            .StartsAt(1)
            .IncrementsBy(1);

        modelBuilder.Entity<Category>(e =>
        {
            e.HasKey(c => c.Id);
            e.HasIndex(c => c.Name).IsUnique();
            e.Property(c => c.Name).HasMaxLength(100).IsRequired();
            e.Property(c => c.Description).HasMaxLength(300);
            e.Ignore(c => c.DomainEvents);
        });

        modelBuilder.Entity<Product>(e =>
        {
            e.HasKey(p => p.Id);
            e.HasIndex(p => p.Sku).IsUnique();
            e.Property(p => p.Name).HasMaxLength(200).IsRequired();
            e.Property(p => p.Sku).HasMaxLength(50).IsRequired();
            e.Property(p => p.Category).HasMaxLength(100);
            e.Property(p => p.ImageUrl).HasMaxLength(500);
            e.Property(p => p.Price).HasPrecision(18, 2);
            e.Property(p => p.ConcurrencyStamp).IsConcurrencyToken();
            e.HasOne(p => p.CategoryEntity)
                .WithMany(c => c.Products)
                .HasForeignKey(p => p.CategoryId)
                .OnDelete(DeleteBehavior.Restrict);
            e.Ignore(p => p.AvailableStock);
            e.Ignore(p => p.IsLowStock);
            e.Ignore(p => p.DomainEvents);
        });

        modelBuilder.Entity<Order>(e =>
        {
            e.HasKey(o => o.Id);
            e.HasIndex(o => o.OrderNumber).IsUnique();
            e.HasIndex(o => o.UserId);
            e.HasIndex(o => new { o.Status, o.PaymentExpiresAt });
            e.Property(o => o.OrderNumber).HasMaxLength(20).IsRequired();
            e.Property(o => o.Status).HasConversion<string>().HasMaxLength(30);
            e.Property(o => o.PaymentMethod).HasConversion<string>().HasMaxLength(30);
            e.Property(o => o.PaymentReference).HasMaxLength(250);
            e.HasMany(o => o.Items).WithOne().HasForeignKey(i => i.OrderId).OnDelete(DeleteBehavior.Cascade);
            e.Ignore(o => o.TotalAmount);
            e.Ignore(o => o.IsPaymentExpired);
            e.Ignore(o => o.DomainEvents);
        });

        modelBuilder.Entity<OrderItem>(e =>
        {
            e.HasKey(i => i.Id);
            e.Property(i => i.ProductName).HasMaxLength(200).IsRequired();
            e.Property(i => i.UnitPrice).HasPrecision(18, 2);
            e.Ignore(i => i.Subtotal);
        });

        modelBuilder.Entity<User>(e =>
        {
            e.HasKey(u => u.Id);
            e.HasIndex(u => u.Username).IsUnique();
            e.HasIndex(u => u.Email).IsUnique();
            e.Property(u => u.Username).HasMaxLength(80).IsRequired();
            e.Property(u => u.Email).HasMaxLength(180).IsRequired();
            e.Property(u => u.PasswordHash).HasMaxLength(300).IsRequired();
            e.Property(u => u.Role).HasMaxLength(30).IsRequired();
            e.Ignore(u => u.DomainEvents);
        });

        modelBuilder.Entity<RefreshToken>(e =>
        {
            e.HasKey(t => t.Id);
            e.HasIndex(t => t.Token).IsUnique();
            e.HasIndex(t => t.FamilyId);
            e.Property(t => t.Token).HasMaxLength(200).IsRequired();
            e.Property(t => t.ReplacedByToken).HasMaxLength(200);
            e.Property(t => t.RevocationReason).HasMaxLength(200);
            e.HasOne(t => t.User)
                .WithMany(u => u.RefreshTokens)
                .HasForeignKey(t => t.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            e.Ignore(t => t.IsExpired);
            e.Ignore(t => t.IsRevoked);
            e.Ignore(t => t.IsActive);
        });

        modelBuilder.Entity<OutboxMessage>(e =>
        {
            e.HasKey(m => m.Id);
            e.HasIndex(m => m.ProcessedAt);
            e.Property(m => m.EventType).HasMaxLength(100).IsRequired();
            e.Property(m => m.RoutingKey).HasMaxLength(100).IsRequired();
            e.Property(m => m.Payload).IsRequired();
            e.Property(m => m.CorrelationId).HasMaxLength(100);
            e.Property(m => m.TraceParent).HasMaxLength(128);
            e.Property(m => m.Error).HasMaxLength(500);
        });

        modelBuilder.Entity<EventLog>(e =>
        {
            e.HasKey(l => l.Id);
            e.HasIndex(l => new { l.EventId, l.QueueName }).IsUnique();
            e.HasIndex(l => l.OccurredAt);
            e.Property(l => l.EventType).HasMaxLength(100).IsRequired();
            e.Property(l => l.RoutingKey).HasMaxLength(100).IsRequired();
            e.Property(l => l.QueueName).HasMaxLength(120).IsRequired();
            e.Property(l => l.Summary).HasMaxLength(500).IsRequired();
            e.Property(l => l.Payload).IsRequired();
        });

        modelBuilder.Entity<StockAlert>(e =>
        {
            e.HasKey(a => a.Id);
            e.HasIndex(a => new { a.ProductId, a.Status });
            e.Property(a => a.ProductName).HasMaxLength(200).IsRequired();
            e.Property(a => a.Sku).HasMaxLength(50).IsRequired();
            e.Property(a => a.Status).HasConversion<string>().HasMaxLength(20);
        });

        modelBuilder.Entity<DashboardSnapshot>(e =>
        {
            e.HasKey(s => s.Id);
            e.Property(s => s.Id).ValueGeneratedNever();
            e.Property(s => s.TotalStockValue).HasPrecision(18, 2);
        });

        modelBuilder.Entity<SystemSetting>(e =>
        {
            e.HasKey(s => s.Key);
            e.Property(s => s.Key).HasMaxLength(100).IsRequired();
            e.Property(s => s.Value).HasMaxLength(200).IsRequired();
        });

        modelBuilder.Entity<IdempotencyRecord>(e =>
        {
            e.HasKey(r => r.Id);
            e.HasIndex(r => new { r.Key, r.UserId, r.Endpoint }).IsUnique();
            e.HasIndex(r => r.ExpiresAt);
            e.Property(r => r.Key).HasMaxLength(120).IsRequired();
            e.Property(r => r.Endpoint).HasMaxLength(100).IsRequired();
            e.Property(r => r.RequestHash).HasMaxLength(64).IsRequired();
            e.Property(r => r.ResponseBody).IsRequired();
        });
    }
}

/// <summary>Design-time factory used by EF Core CLI tooling to generate migrations.</summary>
public class AppDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var optionsBuilder = new DbContextOptionsBuilder<AppDbContext>();
        var conn = Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection")
            ?? "Host=localhost;Port=5432;Database=stockflow;Username=stockflow;Password=stockflow";
        optionsBuilder.UseNpgsql(conn);
        return new AppDbContext(optionsBuilder.Options);
    }
}
