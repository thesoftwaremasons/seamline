namespace Shop.Shared;

public interface ITransaction : IDisposable
{
    void Commit();
}

public interface IUnitOfWork
{
    ITransaction BeginTransaction();

    Task<ITransaction> BeginTransactionAsync();

    Task CommitTransactionAsync(ITransaction transaction);
}
