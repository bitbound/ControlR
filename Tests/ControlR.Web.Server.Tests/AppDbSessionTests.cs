using System.Security.Claims;
using ControlR.Web.Server.Data;
using ControlR.Web.Server.Services.AgentInstaller;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControlR.Web.Server.Tests;

public class AppDbSessionTests(ITestOutputHelper testOutput) : IAsyncLifetime
{
  private readonly ITestOutputHelper _testOutput = testOutput;
  private TestApp _testApp = null!;

  [Fact]
  public void Db_WhenAccessedTwiceInOneScope_ReturnsTheSameContext()
  {
    using var scope = _testApp.CreateScope();

    var first = scope.ServiceProvider.GetRequiredService<IAppDbSession>();
    var second = scope.ServiceProvider.GetRequiredService<IAppDbSession>();

    Assert.Same(first, second);
    Assert.Same(first.Db, second.Db);
  }

  [Fact]
  public void Db_WhenAlsoCreatedFromTheFactory_IsADifferentContext()
  {
    using var scope = _testApp.CreateScope();

    var sessionDb = scope.ServiceProvider.GetRequiredService<IAppDbSession>().Db;
    using var factoryDb = scope.ServiceProvider.GetRequiredService<IDbContextFactory<AppDb>>().CreateDbContext();

    Assert.NotSame(sessionDb, factoryDb);
  }

  [Fact]
  public void Db_WhenResolvedInDifferentScopes_IsADifferentContext()
  {
    using var firstScope = _testApp.CreateScope();
    using var secondScope = _testApp.CreateScope();

    var first = firstScope.ServiceProvider.GetRequiredService<IAppDbSession>();
    var second = secondScope.ServiceProvider.GetRequiredService<IAppDbSession>();

    Assert.NotSame(first, second);
    Assert.NotSame(first.Db, second.Db);
  }

  [Fact]
  public async Task Db_WhenTheRequestCarriesTenantAndUserClaims_CapturesThem()
  {
    var tenant = await _testApp.Services.CreateTestTenant();
    var user = await _testApp.Services.CreateTestUser(tenant.Id, email: $"session-{Guid.NewGuid():N}@test.local");

    // UseUserClaims reads these two claims, which is the pair the authentication handlers emit.
    var principal = new ClaimsPrincipal(new ClaimsIdentity(
    [
      new Claim(UserClaimTypes.TenantId, tenant.Id.ToString()),
      new Claim(UserClaimTypes.UserId, user.Id.ToString()),
    ], "TestAuth"));

    var accessor = _testApp.Services.GetRequiredService<IHttpContextAccessor>();
    accessor.HttpContext = new DefaultHttpContext { User = principal };

    try
    {
      using var scope = _testApp.CreateScope();
      var db = scope.ServiceProvider.GetRequiredService<IAppDbSession>().Db;

      Assert.Equal(tenant.Id, db.TenantId);
      Assert.Equal(user.Id, db.UserId);
    }
    finally
    {
      accessor.HttpContext = null;
    }
  }

  [Fact]
  public void Db_WhenTheScopeIsDisposed_IsDisposed()
  {
    AppDb db;
    using (var scope = _testApp.CreateScope())
    {
      db = scope.ServiceProvider.GetRequiredService<IAppDbSession>().Db;
    }

    Assert.Throws<ObjectDisposedException>(() => db.Model);
  }

  public async ValueTask DisposeAsync()
  {
    await _testApp.DisposeAsync();
  }

  [Fact]
  public async Task DisposeAsync_WhenTheContextWasNeverAccessed_CreatesNoContext()
  {
    var factory = new CountingDbContextFactory();

    await using (var session = new AppDbSession(factory))
    {
      Assert.Equal(0, factory.CreateCount);
    }

    Assert.Equal(0, factory.CreateCount);
  }

  public async ValueTask InitializeAsync()
  {
    _testApp = await TestAppBuilder.CreateTestApp(_testOutput, testDatabaseName: $"{Guid.NewGuid()}");
  }

  [Fact]
  public void SingletonServices_ResolveTheTransientFactoryWithoutAScopedSession()
  {
    var firstFactory = _testApp.Services.GetRequiredService<IDbContextFactory<AppDb>>();
    var secondFactory = _testApp.Services.GetRequiredService<IDbContextFactory<AppDb>>();

    using var firstDb = firstFactory.CreateDbContext();
    using var secondDb = secondFactory.CreateDbContext();

    Assert.NotSame(firstFactory, secondFactory);
    Assert.NotSame(firstDb, secondDb);
    Assert.NotNull(_testApp.Services.GetRequiredService<AgentInstallerKeyUsageCleanupBackgroundService>());
  }

  private sealed class CountingDbContextFactory : IDbContextFactory<AppDb>
  {
    private readonly DbContextOptions<AppDb> _options = new DbContextOptionsBuilder<AppDb>()
      .UseInMemoryDatabase($"counting-{Guid.NewGuid():N}")
      .Options;

    public int CreateCount { get; private set; }

    public AppDb CreateDbContext()
    {
      CreateCount++;
      return new AppDb(_options);
    }

    public Task<AppDb> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
      Task.FromResult(CreateDbContext());
  }
}
