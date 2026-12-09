namespace Shop.Shared;

public interface IEntity
{
    Guid Id { get; }
}

public class Repository<T> where T : IEntity
{
    private readonly Dictionary<Guid, T> _items = [];

    public T? Get(Guid id) => _items.GetValueOrDefault(id);

    public void Add(T item) => _items[item.Id] = item;
}
