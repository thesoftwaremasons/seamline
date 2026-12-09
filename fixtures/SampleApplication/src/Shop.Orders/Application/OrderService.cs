using Shop.Data;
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
    IUnitOfWork unitOfWork,
    ShopDbContext db)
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
        db.Orders.Add(new OrderRecord { Id = order.Id, Total = order.Total });
        transaction.Commit();
    }

    public async Task CheckoutAndNotify(Order order)
    {
        var transaction = await unitOfWork.BeginTransactionAsync();
        inventory.Reserve(order.Lines[0].Sku, order.Lines[0].Quantity);
        await unitOfWork.CommitTransactionAsync(transaction);
        payments.Record(order.Id, order.Total);
    }

    public decimal Quote(IEnumerable<string> skus) =>
        db.Products.Where(p => skus.Contains(p.Sku)).Sum(p => p.Price);

    public Order? Find(Guid id) => orders.Get(id);

#if LEGACY
    public void LegacyExport(Order order) => LegacyExporter.Export(order);
#endif
}
