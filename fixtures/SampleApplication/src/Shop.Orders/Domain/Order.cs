using Shop.Orders.Application;
using Shop.Shared;

namespace Shop.Orders.Domain;

public sealed partial class Order : IEntity
{
    public Guid Id { get; } = Guid.NewGuid();

    public List<OrderLine> Lines { get; } = [];

    public bool CanBePlaced() => OrderPolicy.Allows(this);
}
