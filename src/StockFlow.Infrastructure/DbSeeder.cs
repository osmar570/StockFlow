using Microsoft.EntityFrameworkCore;
using StockFlow.Domain.Entities;

namespace StockFlow.Infrastructure;

/// <summary>Seeds generic sample data on first run (only when the database is empty). No real company data.</summary>
public static class DbSeeder
{
    public static async Task SeedAsync(AppDbContext db)
    {
        await db.Database.EnsureCreatedAsync();
        if (await db.Products.AnyAsync()) return;

        var products = new List<Product>
        {
            new() { Name = "Mechanical Keyboard", Sku = "KB-001", Category = "Peripherals", Price = 349.90m, StockQuantity = 24, MinimumStock = 5 },
            new() { Name = "Wireless Mouse", Sku = "MS-002", Category = "Peripherals", Price = 129.90m, StockQuantity = 3, MinimumStock = 10 },
            new() { Name = "27\" Monitor", Sku = "MN-003", Category = "Displays", Price = 1199.00m, StockQuantity = 12, MinimumStock = 4 },
            new() { Name = "USB-C Hub", Sku = "HB-004", Category = "Accessories", Price = 199.90m, StockQuantity = 40, MinimumStock = 8 },
            new() { Name = "Laptop Stand", Sku = "LS-005", Category = "Accessories", Price = 249.00m, StockQuantity = 0, MinimumStock = 5 },
            new() { Name = "Webcam HD", Sku = "WC-006", Category = "Peripherals", Price = 299.90m, StockQuantity = 15, MinimumStock = 5 },
        };
        await db.Products.AddRangeAsync(products);
        await db.SaveChangesAsync();

        var order = new Order { OrderNumber = "SF-0001", CreatedAt = DateTime.UtcNow.AddDays(-2) };
        var keyboard = products[0];
        var hub = products[3];
        keyboard.DeductStock(2);
        hub.DeductStock(1);
        order.Items.Add(new OrderItem { OrderId = order.Id, ProductId = keyboard.Id, ProductName = keyboard.Name, UnitPrice = keyboard.Price, Quantity = 2 });
        order.Items.Add(new OrderItem { OrderId = order.Id, ProductId = hub.Id, ProductName = hub.Name, UnitPrice = hub.Price, Quantity = 1 });
        await db.Orders.AddAsync(order);
        await db.SaveChangesAsync();
    }
}
