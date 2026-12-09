namespace Shop.Payments;

public interface IPaymentGateway
{
    Task<bool> Charge(decimal amount);
}

public sealed class CardGateway : IPaymentGateway
{
    public Task<bool> Charge(decimal amount) => Task.FromResult(amount > 0);
}

public sealed class InvoiceGateway : IPaymentGateway
{
    public Task<bool> Charge(decimal amount) => Task.FromResult(true);
}
