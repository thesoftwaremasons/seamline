using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Shop.Data;

public sealed class ShopDbContext(DbContextOptions<ShopDbContext> options) : DbContext(options)
{
    public DbSet<OrderRecord> Orders => Set<OrderRecord>();

    public DbSet<StockItem> Stock => Set<StockItem>();

    public DbSet<Product> Products => Set<Product>();
}

public sealed class OrderRecord
{
    public Guid Id { get; set; }

    public decimal Total { get; set; }
}

[Table("stock_items")]
public sealed class StockItem
{
    public string Sku { get; set; } = string.Empty;

    public int Quantity { get; set; }
}

public sealed class Product
{
    public string Sku { get; set; } = string.Empty;

    public decimal Price { get; set; }

    public bool Discontinued { get; set; }
}
