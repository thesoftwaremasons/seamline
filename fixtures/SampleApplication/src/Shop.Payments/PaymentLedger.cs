namespace Shop.Payments;

public sealed class PaymentLedger
{
    private readonly List<decimal> _entries = [];

    public void Record(Guid orderId, decimal amount) => _entries.Add(amount);
}
