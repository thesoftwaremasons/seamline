using Shop.Inventory;

namespace Shop.Web;

public sealed class StockSyncWorker(IInventoryService inventory) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            inventory.Reserve("restock-probe", 0);
            await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
        }
    }
}
