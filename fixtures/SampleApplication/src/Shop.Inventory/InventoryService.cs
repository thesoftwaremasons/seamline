namespace Shop.Inventory;

public interface IInventoryService
{
    bool Reserve(string sku, int quantity);
}

public sealed class InventoryService : IInventoryService
{
    private readonly Dictionary<string, int> _stock = [];

    public bool Reserve(string sku, int quantity)
    {
        var available = _stock.GetValueOrDefault(sku);
        if (available < quantity)
        {
            return false;
        }

        _stock[sku] = available - quantity;
        return true;
    }
}
