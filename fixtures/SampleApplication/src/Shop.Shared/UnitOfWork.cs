namespace Shop.Shared;

public interface ITransaction : IDisposable
{
    void Commit();
}

public interface IUnitOfWork
{
    ITransaction BeginTransaction();
}
