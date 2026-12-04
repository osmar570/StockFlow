using StockFlow.Domain.Entities;

namespace StockFlow.Tests;

public class ProductTests
{
    private static Product Sample(int stock = 10, int minimum = 5) => new()
    {
        Name = "Wireless Mouse",
        Sku = "MS-002",
        Category = "Peripherals",
        Price = 129.90m,
        StockQuantity = stock,
        MinimumStock = minimum
    };

    [Fact]
    public void IsLowStock_WhenStockAtOrBelowMinimum_ReturnsTrue()
    {
        Assert.True(Sample(stock: 5, minimum: 5).IsLowStock);
        Assert.True(Sample(stock: 2, minimum: 5).IsLowStock);
        Assert.False(Sample(stock: 6, minimum: 5).IsLowStock);
    }

    [Fact]
    public void DeductStock_ReducesQuantity()
    {
        var product = Sample(stock: 10);
        product.DeductStock(4);
        Assert.Equal(6, product.StockQuantity);
    }

    [Fact]
    public void DeductStock_WhenQuantityExceedsStock_Throws()
    {
        var product = Sample(stock: 3);
        Assert.Throws<InvalidOperationException>(() => product.DeductStock(4));
        Assert.Equal(3, product.StockQuantity);
    }

    [Fact]
    public void DeductStock_WhenQuantityIsNotPositive_Throws()
    {
        var product = Sample();
        Assert.Throws<ArgumentException>(() => product.DeductStock(0));
        Assert.Throws<ArgumentException>(() => product.DeductStock(-1));
    }

    [Fact]
    public void RestoreStock_IncreasesQuantity()
    {
        var product = Sample(stock: 2);
        product.RestoreStock(5);
        Assert.Equal(7, product.StockQuantity);
    }

    [Fact]
    public void Order_CancelCompleted_Throws()
    {
        var order = new Order { OrderNumber = "SF-0001" };
        order.Complete();
        Assert.Equal(OrderStatus.Completed, order.Status);
        Assert.Throws<InvalidOperationException>(() => order.Cancel());
    }

    [Fact]
    public void Order_TotalAmount_SumsItemSubtotals()
    {
        var order = new Order { OrderNumber = "SF-0001" };
        order.Items.Add(new OrderItem { ProductName = "A", UnitPrice = 10m, Quantity = 2 });
        order.Items.Add(new OrderItem { ProductName = "B", UnitPrice = 5.50m, Quantity = 3 });
        Assert.Equal(36.50m, order.TotalAmount);
    }
}
