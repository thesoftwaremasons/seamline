using Shop.Customers.Loyalty;
using Shop.Shared;

namespace Shop.Customers.Profiles;

public sealed class CustomerProfile : IEntity
{
    public Guid Id { get; } = Guid.NewGuid();

    public string Name { get; set; } = string.Empty;

    public LoyaltyAccount Loyalty { get; } = new();

    public string DisplayName => Name.CollapseWhitespace();
}
