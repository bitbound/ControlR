using ControlR.Libraries.Shared.Services.Locks;
using ControlR.Web.Server.Constants;
using ControlR.Web.Server.Data;
using ControlR.Web.Server.Data.Entities;
using ControlR.Web.Server.Services.Scripts;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ControlR.Web.Server.Tests;

/// <summary>
/// Which devices owe a catch-up run, and that a flapping connection cannot start two at once. The dispatch
/// itself is covered by <see cref="ScriptScheduleExecutionTests"/>.
/// </summary>
public class ScriptCatchUpServiceTests(ITestOutputHelper testOutput)
{
  private readonly ITestOutputHelper _testOutput = testOutput;

  [Fact]
  public async Task RunMissedForDevice_TakesOneLockNamedForTheDeviceAndReleasesIt()
  {
    await using var fixture = await CatchUpFixture.Create(_testOutput);
    var lockMock = new Mock<IAsyncLock>();
    var handle = new CountingHandle();
    _ = lockMock.Setup(x => x.Acquire(It.IsAny<string>(), It.IsAny<CancellationToken>()))
      .ReturnsAsync(handle);

    await fixture.CreateService(new RecordingRunner(), lockMock.Object).RunMissedForDevice(
      fixture.DeviceId, fixture.TenantId, TestContext.Current.CancellationToken);

    lockMock.Verify(
      x => x.Acquire(LockKeys.GetScriptCatchUpDevice(fixture.DeviceId), It.IsAny<CancellationToken>()),
      Times.Once);
    Assert.Equal(1, handle.DisposedCount);
  }

  [Fact]
  public async Task RunMissedForDevice_WhenAnUndeliveredRowsDeadlineHasPassed_DispatchesIt()
  {
    await using var fixture = await CatchUpFixture.Create(_testOutput);
    var runner = new RecordingRunner();

    fixture.AddResult(ScriptRunResultStatus.NotDelivered, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(-5));

    await fixture.CreateService(runner).RunMissedForDevice(
      fixture.DeviceId, fixture.TenantId, TestContext.Current.CancellationToken);

    Assert.Equal([fixture.ScheduleId], runner.ScheduleIds);
  }

  [Fact]
  public async Task RunMissedForDevice_WhenAnUndeliveredRowStillHasUploadRoom_SkipsTheSchedule()
  {
    await using var fixture = await CatchUpFixture.Create(_testOutput);
    var runner = new RecordingRunner();

    // A failed push may have landed, so the deadline is the window a late agent report still has to
    // correct the row. Replaying before it passes would double-execute a script the device may already
    // be running.
    fixture.AddResult(ScriptRunResultStatus.NotDelivered, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(5));

    await fixture.CreateService(runner).RunMissedForDevice(
      fixture.DeviceId, fixture.TenantId, TestContext.Current.CancellationToken);

    Assert.Empty(runner.ScheduleIds);
  }

  [Theory]
  [InlineData(ScriptRunResultStatus.Failed)]
  [InlineData(ScriptRunResultStatus.TimedOut)]
  public async Task RunMissedForDevice_WhenTheLastAttemptMayHaveExecuted_SkipsTheSchedule(ScriptRunResultStatus status)
  {
    await using var fixture = await CatchUpFixture.Create(_testOutput);
    var runner = new RecordingRunner();

    // A timeout does not prove the script never ran, only that no result arrived, so a reconnect does
    // not run it again.
    fixture.AddResult(status, DateTimeOffset.UtcNow);

    await fixture.CreateService(runner).RunMissedForDevice(
      fixture.DeviceId, fixture.TenantId, TestContext.Current.CancellationToken);

    Assert.Empty(runner.ScheduleIds);
  }

  [Theory]
  [InlineData(ScriptRunResultStatus.DeviceOffline)]
  [InlineData(ScriptRunResultStatus.Expired)]
  [InlineData(ScriptRunResultStatus.NotDelivered)]
  public async Task RunMissedForDevice_WhenTheLastAttemptNeverRan_DispatchesIt(ScriptRunResultStatus status)
  {
    await using var fixture = await CatchUpFixture.Create(_testOutput);
    var runner = new RecordingRunner();

    fixture.AddResult(status, DateTimeOffset.UtcNow);

    await fixture.CreateService(runner).RunMissedForDevice(
      fixture.DeviceId, fixture.TenantId, TestContext.Current.CancellationToken);

    Assert.Equal([fixture.ScheduleId], runner.ScheduleIds);
  }

  [Fact]
  public async Task RunMissedForDevice_WhenTwoHandshakesOverlap_NeverRunsBothPassesAtOnce()
  {
    await using var fixture = await CatchUpFixture.Create(_testOutput);
    var runner = new GatedRunner();
    var service = fixture.CreateService(runner, new KeyedLock());
    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

    var first = service.RunMissedForDevice(fixture.DeviceId, fixture.TenantId, cts.Token);
    await runner.Entered.WaitAsync(TimeSpan.FromSeconds(10), cts.Token);

    // The first pass is still inside the critical section here, so the device's schedules are being read
    // while a second pass starts. Without the lock both read the same empty result set.
    var second = service.RunMissedForDevice(fixture.DeviceId, fixture.TenantId, cts.Token);
    runner.ReleaseFirstPass();
    await Task.WhenAll(first, second);

    Assert.Equal(1, runner.PeakConcurrent);

    // Both passes have to reach the runner for the serialization to mean anything. A lock that starved or
    // dropped the second pass would satisfy the assertion above on its own.
    Assert.Equal(2, runner.Dispatches);
  }

  private sealed class CatchUpFixture : IAsyncDisposable
  {
    public required AppDb Db { get; init; }
    public required Guid DeviceId { get; init; }
    public required Guid ScheduleId { get; init; }
    public required IServiceScope Scope { get; init; }
    public required Guid TenantId { get; init; }
    public required TestApp TestApp { get; init; }

    public static async Task<CatchUpFixture> Create(ITestOutputHelper testOutput)
    {
      var testApp = await TestAppBuilder.CreateTestApp(testOutput);
      var scope = testApp.CreateScope();
      var services = scope.ServiceProvider;
      var db = services.GetRequiredService<AppDb>();

      var tenant = await services.CreateTestTenant("Catch Up Tenant");
      var creator = await services.CreateTestUser(tenant.Id, "catchup@test.local");
      var device = await services.CreateTestDevice(tenant.Id);

      var script = new ScriptDefinition
      {
        TenantId = tenant.Id,
        Name = "Run.ps1",
        Content = "Write-Host 'hi'",
        TimeoutSeconds = 30,
      };
      db.ScriptDefinitions.Add(script);
      await db.SaveChangesAsync(TestContext.Current.CancellationToken);

      var schedule = new ScriptSchedule
      {
        TenantId = tenant.Id,
        CreatedById = creator.Id,
        ScriptId = script.Id,
        Name = "Catch me",
        RepeatInterval = ScriptRepeatInterval.Hourly,
        StartAt = new DateTime(2026, 1, 1, 0, 17, 0),
        TimeZoneId = "UTC",
        IsEnabled = true,
        CatchUpMissedRuns = true,
        LastRunAt = DateTimeOffset.UtcNow.AddMinutes(-120),
        NextRunAt = DateTimeOffset.UtcNow.AddMinutes(60),
        Targets = [new ScriptScheduleTarget { TenantId = tenant.Id, Kind = ScriptScheduleTargetKind.Device, DeviceId = device.Id }],
      };
      db.ScriptSchedules.Add(schedule);
      await db.SaveChangesAsync(TestContext.Current.CancellationToken);

      return new CatchUpFixture
      {
        TestApp = testApp,
        Scope = scope,
        Db = db,
        TenantId = tenant.Id,
        DeviceId = device.Id,
        ScheduleId = schedule.Id,
      };
    }

    public void AddResult(ScriptRunResultStatus status, DateTimeOffset startedAt, DateTimeOffset? deadline = null)
    {
      Db.ScriptRuns.Add(new ScriptRun
      {
        TenantId = TenantId,
        ScheduleId = ScheduleId,
        StartedAt = startedAt,
        Results =
        [
          new ScriptRunResult
          {
            TenantId = TenantId,
            DeviceId = DeviceId,
            Status = status,
            StartedAt = startedAt,
            FinishedAt = startedAt,
            Deadline = deadline,
          },
        ],
      });
      _ = Db.SaveChanges();
    }

    public ScriptCatchUpService CreateService(IScriptScheduleRunner runner, IAsyncLock? asyncLock = null)
    {
      return new ScriptCatchUpService(
        Scope.ServiceProvider.GetRequiredService<IDbContextFactory<AppDb>>(),
        new ScriptScheduleTargetResolver(),
        runner,
        asyncLock ?? new KeyedLock(),
        TestApp.TimeProvider,
        NullLogger<ScriptCatchUpService>.Instance);
    }

    public async ValueTask DisposeAsync()
    {
      Scope.Dispose();
      await TestApp.DisposeAsync();
    }
  }
  private sealed class CountingHandle : IAsyncDisposable
  {
    public int DisposedCount { get; private set; }

    public ValueTask DisposeAsync()
    {
      DisposedCount++;
      return ValueTask.CompletedTask;
    }
  }

  /// <summary>
  /// Holds each dispatch until the test releases it, so a second pass can be observed arriving while the
  /// first is still inside.
  /// </summary>
  private sealed class GatedRunner : IScriptScheduleRunner
  {
    private readonly TaskCompletionSource _entered = new();
    private readonly TaskCompletionSource _release = new();

    private int _active;
    private int _dispatches;

    public int Dispatches => _dispatches;
    public Task Entered => _entered.Task;
    public int PeakConcurrent { get; private set; }

    public void ReleaseFirstPass() => _release.TrySetResult();

    public Task<ScriptRun?> Run(Guid scheduleId, CancellationToken cancellationToken) => Task.FromResult<ScriptRun?>(null);

    public async Task RunForDevice(Guid scheduleId, Guid deviceId, CancellationToken cancellationToken)
    {
      var live = Interlocked.Increment(ref _active);
      PeakConcurrent = Math.Max(PeakConcurrent, live);
      _entered.TrySetResult();
      await _release.Task.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken);
      _ = Interlocked.Decrement(ref _active);
      Interlocked.Increment(ref _dispatches);
    }
  }
  private sealed class RecordingRunner : IScriptScheduleRunner
  {
    public List<Guid> ScheduleIds { get; } = [];

    public Task<ScriptRun?> Run(Guid scheduleId, CancellationToken cancellationToken)
    {
      ScheduleIds.Add(scheduleId);
      return Task.FromResult<ScriptRun?>(null);
    }

    public Task RunForDevice(Guid scheduleId, Guid deviceId, CancellationToken cancellationToken)
    {
      ScheduleIds.Add(scheduleId);
      return Task.CompletedTask;
    }
  }
}
