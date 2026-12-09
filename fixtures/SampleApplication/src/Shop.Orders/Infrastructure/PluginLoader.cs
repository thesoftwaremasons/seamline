namespace Shop.Orders.Infrastructure;

public static class PluginLoader
{
    public static object? Load(string typeName) => Activator.CreateInstance(Type.GetType(typeName)!);

    public static object Describe(dynamic plugin) => plugin.Describe();
}
