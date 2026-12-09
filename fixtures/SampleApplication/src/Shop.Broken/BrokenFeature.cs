using Contoso.DoesNotExist;
using Shop.Shared;

namespace Shop.Broken;

public sealed class BrokenFeature
{
    public void Run(IEntity entity)
    {
        var client = new ContosoClient();
        client.Send(entity.Id);
        int notANumber = "text";
    }
}
