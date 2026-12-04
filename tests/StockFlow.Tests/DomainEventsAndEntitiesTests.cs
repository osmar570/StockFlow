using StockFlow.Domain.Entities;
using StockFlow.Domain.Events;

namespace StockFlow.Tests;

public class DomainEventsAndEntitiesTests
{
    [Fact]
    public void Product_MarkCreated_RaisesProductCreated_AndLowStockOnlyWhenLow()
    {
        var normal = new Product { Name = "Desk", Sku = "DK-1", Category = "Furniture", Price = 500m, StockQuantity = 10, MinimumStock = 2 };
        normal.MarkCreated();

        Assert.Single(normal.DomainEvents);
        Assert.IsType<ProductCreatedEvent>(normal.DomainEvents.First());

        var low = new Product { Name = "Cable", Sku = "CB-1", Category = "Accessories", Price = 20m, StockQuantity = 2, MinimumStock = 2 };
        low.MarkCreated();

        Assert.Equal(2, low.DomainEvents.Count);
        Assert.Contains(low.DomainEvents, e => e is ProductCreatedEvent);
        Assert.Contains(low.DomainEvents, e => e is LowStockAlertEvent { CurrentStock: 2, MinimumStock: 2 });
    }

    [Fact]
    public void Product_UpdateDetails_TrimsFields_LinksCategory_AndEmitsEvents()
    {
        var categoryId = Guid.NewGuid();
        var product = new Product { Name = "Old", Sku = "OLD-1", Category = "OldCat", Price = 10m, StockQuantity = 10, MinimumStock = 5 };

        product.UpdateDetails("  New Name  ", "  NEW-1 ", " Peripherals ", 45m, 3, 5, categoryId);

        Assert.Equal("New Name", product.Name);
        Assert.Equal("NEW-1", product.Sku);
        Assert.Equal("Peripherals", product.Category);
        Assert.Equal(categoryId, product.CategoryId);
        Assert.Equal(2, product.DomainEvents.Count);
        Assert.Contains(product.DomainEvents, e => e is ProductUpdatedEvent { IsLowStock: true });
        Assert.Contains(product.DomainEvents, e => e is LowStockAlertEvent { CurrentStock: 3 });

        product.ClearDomainEvents();
        Assert.Empty(product.DomainEvents);
    }

    [Fact]
    public void Product_DeductAndRestoreStock_RaiseStockEventsWithOrderId()
    {
        var orderId = Guid.NewGuid();
        var product = new Product { Name = "Mouse", Sku = "MS-1", Price = 50m, StockQuantity = 6, MinimumStock = 5 };

        product.DeductStock(2, orderId);

        var deducted = Assert.Single(product.DomainEvents.OfType<StockDeductedEvent>());
        Assert.Equal(orderId, deducted.OrderId);
        Assert.Equal(2, deducted.QuantityDeducted);
        Assert.Equal(4, deducted.NewStockQuantity);
        Assert.Single(product.DomainEvents.OfType<LowStockAlertEvent>());

        product.ClearDomainEvents();
        product.RestoreStock(3, orderId);

        var restored = Assert.Single(product.DomainEvents.OfType<StockRestoredEvent>());
        Assert.Equal(orderId, restored.OrderId);
        Assert.Equal(3, restored.QuantityRestored);
        Assert.Equal(7, restored.NewStockQuantity);
    }

    [Fact]
    public void Product_RestoreStock_WhenQuantityNotPositive_Throws()
    {
        var product = new Product { Name = "Mouse", Sku = "MS-1", StockQuantity = 5 };
        Assert.Throws<ArgumentException>(() => product.RestoreStock(0));
        Assert.Throws<ArgumentException>(() => product.RestoreStock(-3));
    }

    [Fact]
    public void Product_MarkDeleted_RaisesProductDeletedEvent()
    {
        var product = new Product { Name = "Mouse", Sku = "MS-1" };
        product.MarkDeleted();

        var evt = Assert.Single(product.DomainEvents.OfType<ProductDeletedEvent>());
        Assert.Equal(product.Id, evt.ProductId);
        Assert.Equal("product.deleted", evt.RoutingKey);
    }

    [Fact]
    public void Order_LifecycleMethods_RaiseEventsAndEnforceTransitions()
    {
        var order = new Order { OrderNumber = "SF-0010" };
        order.Items.Add(new OrderItem { OrderId = order.Id, ProductId = Guid.NewGuid(), ProductName = "Monitor", UnitPrice = 250m, Quantity = 2 });

        order.MarkCreated();
        var created = Assert.Single(order.DomainEvents.OfType<OrderCreatedEvent>());
        Assert.Equal(500m, created.TotalAmount);
        Assert.Single(created.Items);

        order.ClearDomainEvents();
        order.Complete();
        var completed = Assert.Single(order.DomainEvents.OfType<OrderCompletedEvent>());
        Assert.Equal("order.completed", completed.RoutingKey);
        Assert.Throws<InvalidOperationException>(() => order.Complete());

        var order2 = new Order { OrderNumber = "SF-0011" };
        order2.Cancel();
        var cancelled = Assert.Single(order2.DomainEvents.OfType<OrderCancelledEvent>());
        Assert.Equal("order.cancelled", cancelled.RoutingKey);
        Assert.Throws<InvalidOperationException>(() => order2.Complete());
        Assert.Throws<InvalidOperationException>(() => order2.Cancel());
    }

    [Fact]
    public void Category_Aggregate_RaisesCreatedUpdatedAndDeletedEvents()
    {
        var category = new Category { Name = "Audio", Description = "Microphones" };
        category.MarkCreated();
        Assert.Contains(category.DomainEvents, e => e is CategoryCreatedEvent { RoutingKey: "category.created", Name: "Audio" });

        category.ClearDomainEvents();
        category.UpdateDetails("  Pro Audio  ", "  Studio gear ");
        Assert.Equal("Pro Audio", category.Name);
        Assert.Equal("Studio gear", category.Description);
        Assert.Contains(category.DomainEvents, e => e is CategoryUpdatedEvent { RoutingKey: "category.updated", Name: "Pro Audio" });

        category.ClearDomainEvents();
        category.MarkDeleted();
        Assert.Contains(category.DomainEvents, e => e is CategoryDeletedEvent { RoutingKey: "category.deleted", Name: "Pro Audio" });
    }

    [Fact]
    public void UserAndRefreshToken_EnforceActiveExpiredAndRevokedStates()
    {
        var user = new User { Username = "jdoe", Email = "jdoe@example.com", Role = "User" };
        user.MarkRegistered();
        Assert.Contains(user.DomainEvents, e => e is UserRegisteredEvent { RoutingKey: "user.registered", Username: "jdoe" });

        var activeToken = new RefreshToken { UserId = user.Id, Token = "tok-1", ExpiresAt = DateTime.UtcNow.AddDays(1) };
        Assert.True(activeToken.IsActive);
        Assert.False(activeToken.IsExpired);
        Assert.False(activeToken.IsRevoked);

        activeToken.Revoke("tok-2");
        Assert.True(activeToken.IsRevoked);
        Assert.False(activeToken.IsActive);
        Assert.Equal("tok-2", activeToken.ReplacedByToken);

        var expiredToken = new RefreshToken { UserId = user.Id, Token = "tok-old", ExpiresAt = DateTime.UtcNow.AddMinutes(-5) };
        Assert.True(expiredToken.IsExpired);
        Assert.False(expiredToken.IsActive);
    }
}
