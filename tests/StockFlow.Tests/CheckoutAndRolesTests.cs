using Microsoft.EntityFrameworkCore;
using StockFlow.Application;
using StockFlow.Domain.Entities;
using StockFlow.Infrastructure;

namespace StockFlow.Tests;

public class CheckoutAndRolesTests : IDisposable
{
    private readonly AppDbContext _db;
    private readonly ProductService _products;
    private readonly CheckoutService _checkout;
    private readonly UserManagementService _users;

    public CheckoutAndRolesTests()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        _db = new AppDbContext(options);

        var catRepo = new CategoryRepository(_db);
        var prodRepo = new ProductRepository(_db);
        var orderRepo = new OrderRepository(_db);
        var settingsRepo = new SystemSettingRepository(_db);
        var userRepo = new UserRepository(_db);
        var uow = new UnitOfWork(_db);

        _products = new ProductService(prodRepo, uow, catRepo);
        _checkout = new CheckoutService(orderRepo, prodRepo, settingsRepo, uow, new CheckoutOptions { ReservationTimeoutMinutes = 60 });
        _users = new UserManagementService(userRepo, uow);
    }

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task Product_SupportsOptionalImageUrl_AndBlocksLoweringStockBelowReserved()
    {
        var created = await _products.CreateAsync(new CreateProductRequest(
            "Headset", "HS-10", "Audio", 250m, 5, 1, null, "/uploads/headset.png"));
        Assert.Equal("/uploads/headset.png", created.ImageUrl);
        Assert.Equal(5, created.AvailableStock);

        // Hold 3 units via checkout
        var customerId = Guid.NewGuid();
        await _checkout.InitiateCheckoutAsync(customerId, new InitiateCheckoutRequest("Pix", [new(created.Id, 3)]));

        var afterHold = await _products.GetAsync(created.Id);
        Assert.Equal(5, afterHold.StockQuantity);
        Assert.Equal(3, afterHold.ReservedQuantity);
        Assert.Equal(2, afterHold.AvailableStock);

        // Cannot reduce physical stock below reserved quantity (3)
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _products.UpdateAsync(created.Id, new UpdateProductRequest("Headset", "HS-10", "Audio", 250m, 2, 1, created.CategoryId, null)));

        // Clearing optional image works when stock >= reserved
        var updated = await _products.UpdateAsync(created.Id, new UpdateProductRequest("Headset", "HS-10", "Audio", 250m, 4, 1, created.CategoryId, null));
        Assert.Null(updated.ImageUrl);
    }

    [Theory]
    [InlineData("Pix")]
    [InlineData("Boleto")]
    [InlineData("BankDeposit")]
    [InlineData("CreditCard")]
    public async Task Checkout_InitiateAndConfirmPayment_HoldsStockThenDeductsAndFiresAllEvents(string method)
    {
        var prod = await _products.CreateAsync(new CreateProductRequest("Mouse", $"MS-{method}", "Peripherals", 100m, 10, 2));
        var userId = Guid.NewGuid();

        var init = await _checkout.InitiateCheckoutAsync(userId, new InitiateCheckoutRequest(method, [new(prod.Id, 4)]));

        Assert.Equal(OrderStatus.AwaitingPayment.ToString(), init.Order.Status);
        Assert.Equal(method, init.Order.PaymentMethod);
        Assert.NotNull(init.Order.PaymentExpiresAt);
        Assert.InRange((init.Order.PaymentExpiresAt!.Value - DateTime.UtcNow).TotalMinutes, 58, 61);

        // Stock is held (reserved), NOT permanently deducted yet
        var held = await _products.GetAsync(prod.Id);
        Assert.Equal(10, held.StockQuantity);
        Assert.Equal(4, held.ReservedQuantity);
        Assert.Equal(6, held.AvailableStock);

        // Another buyer cannot reserve more than the remaining 6 available units
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _checkout.InitiateCheckoutAsync(Guid.NewGuid(), new InitiateCheckoutRequest("Pix", [new(prod.Id, 7)])));

        // Confirming payment deducts physical stock, clears reservation, and emits completion events
        var paid = await _checkout.ConfirmPaymentAsync(init.Order.Id, userId, isAdmin: false);
        Assert.Equal(OrderStatus.Paid.ToString(), paid.Status);
        Assert.NotNull(paid.PaidAt);

        var finalProd = await _products.GetAsync(prod.Id);
        Assert.Equal(6, finalProd.StockQuantity);
        Assert.Equal(0, finalProd.ReservedQuantity);
        Assert.Equal(6, finalProd.AvailableStock);

        var outboxKeys = await _db.OutboxMessages.Select(m => m.RoutingKey).ToListAsync();
        Assert.Contains("stock.reserved", outboxKeys);
        Assert.Contains("checkout.initiated", outboxKeys);
        Assert.Contains("payment.confirmed", outboxKeys);
        Assert.Contains("stock.deducted", outboxKeys);
        Assert.Contains("order.created", outboxKeys);
        Assert.Contains("order.completed", outboxKeys);
    }

    [Fact]
    public async Task Checkout_CancelAndExpiration_ReleaseReservedStockAndEnforceOwnership()
    {
        var prod = await _products.CreateAsync(new CreateProductRequest("Monitor", "MN-99", "Displays", 800m, 5, 1));
        var buyer1 = Guid.NewGuid();
        var buyer2 = Guid.NewGuid();

        var init1 = await _checkout.InitiateCheckoutAsync(buyer1, new InitiateCheckoutRequest("Boleto", [new(prod.Id, 2)]));

        // Different non-admin customer cannot confirm or cancel buyer1's checkout
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            _checkout.ConfirmPaymentAsync(init1.Order.Id, buyer2, isAdmin: false));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            _checkout.CancelCheckoutAsync(init1.Order.Id, buyer2, isAdmin: false));

        // Buyer1 cancels -> reserved stock is immediately released
        var cancelled = await _checkout.CancelCheckoutAsync(init1.Order.Id, buyer1, isAdmin: false);
        Assert.Equal(OrderStatus.Cancelled.ToString(), cancelled.Status);
        Assert.Equal(5, (await _products.GetAsync(prod.Id)).AvailableStock);

        // Start a second checkout and simulate expiration
        var init2 = await _checkout.InitiateCheckoutAsync(buyer2, new InitiateCheckoutRequest("BankDeposit", [new(prod.Id, 3)]));
        Assert.Equal(2, (await _products.GetAsync(prod.Id)).AvailableStock);

        var dbOrder = await _db.Orders.FirstAsync(o => o.Id == init2.Order.Id);
        dbOrder.PaymentExpiresAt = DateTime.UtcNow.AddMinutes(-2);
        await _db.SaveChangesAsync();

        var expiredCount = await _checkout.ExpireOverdueReservationsAsync(DateTime.UtcNow);
        Assert.Equal(1, expiredCount);

        var afterExpiry = await _products.GetAsync(prod.Id);
        Assert.Equal(0, afterExpiry.ReservedQuantity);
        Assert.Equal(5, afterExpiry.AvailableStock);

        var expiredOrder = await _db.Orders.FirstAsync(o => o.Id == init2.Order.Id);
        Assert.Equal(OrderStatus.Expired, expiredOrder.Status);
        Assert.Contains(await _db.OutboxMessages.ToListAsync(), m => m.RoutingKey == "checkout.expired");
        Assert.Contains(await _db.OutboxMessages.ToListAsync(), m => m.RoutingKey == "stock.reservation_released");
    }

    [Fact]
    public async Task Checkout_ParameterizableTimeout_UpdatesAndAppliesToNewCheckouts()
    {
        var initialCfg = await _checkout.GetSettingsAsync();
        Assert.Equal(60, initialCfg.ReservationTimeoutMinutes);
        Assert.Equal(4, initialCfg.PaymentMethods.Count);

        await Assert.ThrowsAsync<ArgumentException>(() => _checkout.UpdateTimeoutAsync(0));
        await Assert.ThrowsAsync<ArgumentException>(() => _checkout.UpdateTimeoutAsync(2000));

        var updated = await _checkout.UpdateTimeoutAsync(30);
        Assert.Equal(30, updated.ReservationTimeoutMinutes);

        var prod = await _products.CreateAsync(new CreateProductRequest("Hub", "HB-99", "Accessories", 50m, 5, 1));
        var checkout = await _checkout.InitiateCheckoutAsync(Guid.NewGuid(), new InitiateCheckoutRequest("Pix", [new(prod.Id, 1)]));
        Assert.InRange((checkout.Order.PaymentExpiresAt!.Value - DateTime.UtcNow).TotalMinutes, 28, 31);
    }

    [Fact]
    public async Task UserManagementService_PromotesDemotesAndProtectsLastAdmin()
    {
        var admin = new User { Username = "admin1", Email = "admin1@local", PasswordHash = "h", Role = "Admin" };
        var customer = new User { Username = "cust1", Email = "cust1@local", PasswordHash = "h", Role = "Customer" };
        await _db.Users.AddRangeAsync(admin, customer);
        await _db.SaveChangesAsync();

        // Cannot demote the last remaining Admin
        await Assert.ThrowsAsync<InvalidOperationException>(() => _users.UpdateRoleAsync(admin.Id, "Customer", "admin1"));

        // Invalid role rejected
        await Assert.ThrowsAsync<ArgumentException>(() => _users.UpdateRoleAsync(customer.Id, "SuperUser", "admin1"));

        // Promote customer to Admin -> succeeds & stages event
        var promoted = await _users.UpdateRoleAsync(customer.Id, "Admin", "admin1");
        Assert.Equal("Admin", promoted.Role);
        Assert.Contains(await _db.OutboxMessages.ToListAsync(), m => m.RoutingKey == "user.role_changed");

        // Now admin1 can be demoted because cust1 is also Admin
        var demoted = await _users.UpdateRoleAsync(admin.Id, "Customer", "cust1");
        Assert.Equal("Customer", demoted.Role);
    }
}
