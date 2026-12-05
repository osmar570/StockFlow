using Microsoft.EntityFrameworkCore;
using StockFlow.Application;
using StockFlow.Domain.Entities;
using StockFlow.Infrastructure.Messaging;

namespace StockFlow.Infrastructure;

/// <summary>Applies EF Core migrations and seeds generic sample data on first run.</summary>
public static class DbSeeder
{
    public static async Task SeedAsync(
        AppDbContext db,
        IPasswordHasher hasher,
        DemoUserSettings? demoUser = null,
        OutboxSignal? outboxSignal = null,
        int defaultCheckoutTimeoutMinutes = 60)
    {
        if (db.Database.IsRelational())
            await db.Database.MigrateAsync();
        else
            await db.Database.EnsureCreatedAsync();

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
            var admin = new User
            {
                Username = seedUser.Username,
                Email = seedUser.Email,
                PasswordHash = hasher.Hash(seedUser.Password),
                Role = "Admin",
                IsActive = true
            };
            admin.MarkRegistered();

            var customer = new User
            {
                Username = "cliente",
                Email = "cliente@stockflow.local",
                PasswordHash = hasher.Hash("cliente123"),
                Role = "Customer",
                IsActive = true
            };
            customer.MarkRegistered();

            await db.Users.AddRangeAsync(admin, customer);
            db.StageDomainEventsToOutbox();
            await db.SaveChangesAsync();
            eventsStaged = true;
        }
        else if (!await db.Users.AnyAsync(u => u.Role == "Customer"))
        {
            var customer = new User
            {
                Username = "cliente",
                Email = "cliente@stockflow.local",
                PasswordHash = hasher.Hash("cliente123"),
                Role = "Customer",
                IsActive = true
            };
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
                new() { Name = "Mechanical Keyboard", Sku = "KB-001", Category = "Peripherals", CategoryId = catMap.GetValueOrDefault("Peripherals"), Price = 349.90m, StockQuantity = 24, MinimumStock = 5 },
                new() { Name = "Wireless Mouse", Sku = "MS-002", Category = "Peripherals", CategoryId = catMap.GetValueOrDefault("Peripherals"), Price = 129.90m, StockQuantity = 3, MinimumStock = 10 },
                new() { Name = "27\" Monitor", Sku = "MN-003", Category = "Displays", CategoryId = catMap.GetValueOrDefault("Displays"), Price = 1199.00m, StockQuantity = 12, MinimumStock = 4 },
                new() { Name = "USB-C Hub", Sku = "HB-004", Category = "Accessories", CategoryId = catMap.GetValueOrDefault("Accessories"), Price = 199.90m, StockQuantity = 40, MinimumStock = 8 },
                new() { Name = "Laptop Stand", Sku = "LS-005", Category = "Accessories", CategoryId = catMap.GetValueOrDefault("Accessories"), Price = 249.00m, StockQuantity = 0, MinimumStock = 5 },
                new() { Name = "Webcam HD", Sku = "WC-006", Category = "Peripherals", CategoryId = catMap.GetValueOrDefault("Peripherals"), Price = 299.90m, StockQuantity = 15, MinimumStock = 5 },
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
