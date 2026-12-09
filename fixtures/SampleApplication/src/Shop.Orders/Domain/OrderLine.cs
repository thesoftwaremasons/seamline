namespace Shop.Orders.Domain;

public sealed class OrderLine(Order order, string sku, int quantity, decimal price)
{
    public Order Order { get; } = order;

    public string Sku { get; } = sku;

    public int Quantity { get; } = quantity;

    public decimal Price { get; } = price;
}
