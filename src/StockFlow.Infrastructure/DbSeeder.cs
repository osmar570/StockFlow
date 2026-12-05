using Microsoft.EntityFrameworkCore;
using StockFlow.Application;
using StockFlow.Domain.Entities;
using StockFlow.Infrastructure.Messaging;

namespace StockFlow.Infrastructure;

/// <summary>Applies EF Core migrations under a PostgreSQL advisory lock and seeds generic sample data on first run.</summary>
public static class DbSeeder
{
    /// <summary>Deterministic 64-bit PostgreSQL advisory lock key serializing concurrent multi-replica migrations.</summary>
    public const long MigrationAdvisoryLockKey = 782_654_321L;

    public static async Task SeedAsync(
        AppDbContext db,
        IPasswordHasher hasher,
        DemoUserSettings? demoUser = null,
        OutboxSignal? outboxSignal = null,
        int defaultCheckoutTimeoutMinutes = 60)
    {
        if (!db.Database.IsRelational())
        {
            await db.Database.EnsureCreatedAsync();
            await SeedEntitiesAsync(db, hasher, demoUser, outboxSignal, defaultCheckoutTimeoutMinutes);
            return;
        }

        // Open a dedicated connection session so pg_advisory_lock remains held across MigrateAsync + seed
        await db.Database.OpenConnectionAsync();
        var lockAcquired = false;
        try
        {
            await db.Database.ExecuteSqlRawAsync($"SELECT pg_advisory_lock({MigrationAdvisoryLockKey});");
            lockAcquired = true;

            await db.Database.MigrateAsync();
            await SeedEntitiesAsync(db, hasher, demoUser, outboxSignal, defaultCheckoutTimeoutMinutes);
        }
        finally
        {
            if (lockAcquired)
            {
                try { await db.Database.ExecuteSqlRawAsync($"SELECT pg_advisory_unlock({MigrationAdvisoryLockKey});"); }
                catch { /* session close also releases session-level advisory locks */ }
            }

            await db.Database.CloseConnectionAsync();
        }
    }

    private static async Task SeedEntitiesAsync(
        AppDbContext db,
        IPasswordHasher hasher,
        DemoUserSettings? demoUser,
        OutboxSignal? outboxSignal,
        int defaultCheckoutTimeoutMinutes)
    {

        var eventsStaged = false;

        if (!await db.SystemSettings.AnyAsync(s => s.Key == CheckoutOptions.TimeoutSettingKey))
        {
            await db.SystemSettings.AddAsync(new SystemSetting
            {
                Key = CheckoutOptions.TimeoutSettingKey,
                Value = Math.Clamp(defaultCheckoutTimeoutMinutes, 1, 1440).ToString(),
                UpdatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        if (!await db.Users.AnyAsync())
        {
            var seedUser = demoUser ?? new DemoUserSettings();
            var admin = User.Create(seedUser.Username, seedUser.Email, hasher.Hash(seedUser.Password), role: "Admin");
            admin.MarkRegistered();

            var customer = User.Create("cliente", "cliente@stockflow.local", hasher.Hash("cliente123"), role: "Customer");
            customer.MarkRegistered();

            await db.Users.AddRangeAsync(admin, customer);
            db.StageDomainEventsToOutbox();
            await db.SaveChangesAsync();
            eventsStaged = true;
        }
        else if (!await db.Users.AnyAsync(u => u.Role == "Customer"))
        {
            var customer = User.Create("cliente", "cliente@stockflow.local", hasher.Hash("cliente123"), role: "Customer");
            customer.MarkRegistered();
            await db.Users.AddAsync(customer);
            db.StageDomainEventsToOutbox();
            await db.SaveChangesAsync();
            eventsStaged = true;
        }

        if (!await db.Categories.AnyAsync())
        {
            var categories = new List<Category>
            {
                new() { Name = "Peripherals", Description = "Keyboards, mice, webcams and input devices" },
                new() { Name = "Displays", Description = "Monitors and display accessories" },
                new() { Name = "Accessories", Description = "Hubs, stands, cables and desk accessories" },
            };
            foreach (var c in categories)
                c.MarkCreated();

            await db.Categories.AddRangeAsync(categories);
            db.StageDomainEventsToOutbox();
            await db.SaveChangesAsync();
            eventsStaged = true;
        }

        if (!await db.Products.AnyAsync())
        {
            var catMap = await db.Categories.ToDictionaryAsync(c => c.Name, c => c.Id);

            var products = new List<Product>
            {
                Product.Create("Mechanical Keyboard", "KB-001", "Peripherals", 349.90m, 24, 5, catMap.GetValueOrDefault("Peripherals")),
                Product.Create("Wireless Mouse", "MS-002", "Peripherals", 129.90m, 3, 10, catMap.GetValueOrDefault("Peripherals")),
                Product.Create("27\" Monitor", "MN-003", "Displays", 1199.00m, 12, 4, catMap.GetValueOrDefault("Displays")),
                Product.Create("USB-C Hub", "HB-004", "Accessories", 199.90m, 40, 8, catMap.GetValueOrDefault("Accessories")),
                Product.Create("Laptop Stand", "LS-005", "Accessories", 249.00m, 0, 5, catMap.GetValueOrDefault("Accessories")),
                Product.Create("Webcam HD", "WC-006", "Peripherals", 299.90m, 15, 5, catMap.GetValueOrDefault("Peripherals")),
            };

            foreach (var product in products)
                product.MarkCreated();

            await db.Products.AddRangeAsync(products);
            db.StageDomainEventsToOutbox();
            await db.SaveChangesAsync();

            var order = new Order { OrderNumber = "SF-0001", CreatedAt = DateTime.UtcNow.AddDays(-2) };
            var keyboard = products[0];
            var hub = products[3];
            keyboard.DeductStock(2, order.Id);
            hub.DeductStock(1, order.Id);
            order.Items.Add(new OrderItem { OrderId = order.Id, ProductId = keyboard.Id, ProductName = keyboard.Name, UnitPrice = keyboard.Price, Quantity = 2 });
            order.Items.Add(new OrderItem { OrderId = order.Id, ProductId = hub.Id, ProductName = hub.Name, UnitPrice = hub.Price, Quantity = 1 });
            order.MarkCreated();

            await db.Orders.AddAsync(order);
            db.StageDomainEventsToOutbox();
            await db.SaveChangesAsync();
            eventsStaged = true;
        }

        // Keep PostgreSQL order_number_seq synchronized with any existing seeded/migrated orders
        if (db.Database.IsRelational())
        {
            await db.Database.ExecuteSqlRawAsync("""
                SELECT setval(
                    'order_number_seq',
                    GREATEST(
                        1,
                        COALESCE((SELECT MAX(CAST(SUBSTRING("OrderNumber" FROM '[0-9]+$') AS integer)) FROM "Orders"), 0)
                    ),
                    EXISTS (SELECT 1 FROM "Orders")
                );
                """);
        }

        if (eventsStaged)
            outboxSignal?.Notify();
    }
}
