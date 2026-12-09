namespace Shop.Orders.Domain;

public sealed partial class Order
{
    public decimal Total => Lines.Sum(l => l.Price * l.Quantity);
}
