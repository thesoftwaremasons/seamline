using Shop.Customers.Profiles;
using Shop.Orders.Application;
using Shop.Orders.Domain;
using Shop.Shared;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddHostedService<Shop.Web.StockSyncWorker>();
var app = builder.Build();

app.MapPost("/orders/{id:guid}/place", async (Guid id, OrderService service) =>
{
    var order = service.Find(id);
    return order is null ? Results.NotFound() : Results.Ok(await service.PlaceAsync(order));
});

app.MapGet("/customers", () => new Repository<CustomerProfile>().Get(Guid.Empty));

app.Run();
