using Shop.Customers.Notifications;

namespace Shop.Customers.Loyalty;

public sealed class LoyaltyAccount
{
    public int Points { get; private set; }

    public string Award(int points, LoyaltyNotifier notifier)
    {
        Points += points;
        return notifier.PointsAwarded(Points);
    }
}
