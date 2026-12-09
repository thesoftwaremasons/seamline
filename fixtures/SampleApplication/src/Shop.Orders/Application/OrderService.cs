using Shop.Inventory;
using Shop.Orders.Domain;
using Shop.Payments;
using Shop.Shared;

namespace Shop.Orders.Application;

public sealed class OrderService(
    Repository<Order> orders,
    IInventoryService inventory,
    IPaymentGateway gateway,
    PaymentLedger payments,
    IUnitOfWork unitOfWork)
{
    public async Task<bool> PlaceAsync(Order order)
    {
        if (!order.CanBePlaced())
        {
            return false;
        }

        foreach (var line in order.Lines)
        {
            inventory.Reserve(line.Sku, line.Quantity);
        }

        return await gateway.Charge(order.Total);
    }

    public void Checkout(Order order)
    {
        using var transaction = unitOfWork.BeginTransaction();
        orders.Add(order);
        inventory.Reserve(order.Lines[0].Sku, order.Lines[0].Quantity);
        payments.Record(order.Id, order.Total);
        transaction.Commit();
    }

    public Order? Find(Guid id) => orders.Get(id);

#if LEGACY
    public void LegacyExport(Order order) => LegacyExporter.Export(order);
#endif
}
