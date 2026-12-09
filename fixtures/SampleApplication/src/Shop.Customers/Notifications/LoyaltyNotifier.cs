using Shop.Customers.Profiles;

namespace Shop.Customers.Notifications;

public sealed class LoyaltyNotifier(CustomerProfile customer)
{
    public string PointsAwarded(int points) => $"{customer.DisplayName} now has {points} points";
}
