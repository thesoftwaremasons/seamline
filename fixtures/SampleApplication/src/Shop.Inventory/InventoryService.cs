using Shop.Data;

namespace Shop.Inventory;

public interface IInventoryService
{
    bool Reserve(string sku, int quantity);
}

public sealed class InventoryService(ShopDbContext db) : IInventoryService
{
    public bool Reserve(string sku, int quantity)
    {
        var item = db.Stock.Single(s => s.Sku == sku);
        if (item.Quantity < quantity || db.Products.Any(p => p.Sku == sku && p.Discontinued))
        {
            return false;
        }

        item.Quantity -= quantity;
        db.SaveChanges();
        return true;
    }

    public void Discontinue(string sku)
    {
        var product = db.Products.Single(p => p.Sku == sku);
        product.Discontinued = true;
        db.Products.Update(product);
        db.SaveChanges();
    }
}
