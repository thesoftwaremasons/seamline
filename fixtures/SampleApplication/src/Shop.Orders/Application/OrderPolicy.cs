using Shop.Orders.Domain;

namespace Shop.Orders.Application;

public static class OrderPolicy
{
    public static bool Allows(Order order) => order.Lines.Count > 0;
}
