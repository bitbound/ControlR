namespace ControlR.Web.Server.Data;

/// <summary>
/// Owns one <see cref="AppDb"/> for the current dependency injection scope, so several writes in one
/// operation can share a context and a transaction. Directly injected <see cref="AppDb"/> stays transient.
/// </summary>
public interface IAppDbSession : IDisposable, IAsyncDisposable
{
  AppDb Db { get; }
}

public sealed class AppDbSession(IDbContextFactory<AppDb> dbContextFactory) : IAppDbSession
{
  private readonly IDbContextFactory<AppDb> _dbContextFactory = dbContextFactory;
  private AppDb? _db;

  public AppDb Db => _db ??= _dbContextFactory.CreateDbContext();

  public void Dispose()
  {
    _db?.Dispose();
    _db = null;
    GC.SuppressFinalize(this);
  }

  public async ValueTask DisposeAsync()
  {
    if (_db is not null)
    {
      await _db.DisposeAsync();
      _db = null;
    }

    GC.SuppressFinalize(this);
  }
}
