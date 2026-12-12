using ControlR.Web.Server.Data;
using ControlR.Web.Server.Data.Entities;
using ControlR.Web.Server.Services.Scripts;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControlR.Web.Server.Tests;

/// <summary>
/// The retention sweep over <see cref="ScriptRun"/> rows: which runs the cutoff deletes, whether their
/// device result rows go with them through the run-to-result cascade, and what a retention value of zero
/// leaves alone.
/// </summary>
public class ScriptRunCleanupBackgroundServiceTests(ITestOutputHelper testOutput)
{
  [Fact]
  public async Task CleanExpiredRuns_OldRunAndRecentRun_DeletesOldRunWithItsResults()
  {
    // The results go because the foreign key cascades, and the bulk delete never loads them. No
    // provider without that constraint can observe the cascade.
    await using var testApp = await TestAppBuilder.CreateTestApp(testOutput,
      useInMemoryDatabase: false,
      extraConfiguration: new Dictionary<string, string?>
      {
        { "AppOptions:ScriptRunRetentionDays", "30" }
      });

    var backgroundService = testApp.Services.GetRequiredService<ScriptRunCleanupBackgroundService>();

    Guid oldRunId;
    Guid recentRunId;

    using (var scope = testApp.CreateScope())
    {
      await using var seedDb = scope.ServiceProvider.GetRequiredService<AppDb>();
      var tenant = await scope.ServiceProvider.CreateTestTenant("Run Retention Tenant");
      var device = await scope.ServiceProvider.CreateTestDevice(tenant.Id);

      var script = new ScriptDefinition
      {
        TenantId = tenant.Id,
        Name = "Run.ps1",
        Content = "Write-Host 'hi'",
        TimeoutSeconds = 30,
      };
      seedDb.ScriptDefinitions.Add(script);
      await seedDb.SaveChangesAsync(TestContext.Current.CancellationToken);

      var schedule = new ScriptSchedule
      {
        TenantId = tenant.Id,
        CreatedById = Guid.NewGuid(),
        ScriptId = script.Id,
        Name = "Retention schedule",
        StartAt = new DateTime(2026, 1, 1, 0, 17, 0),
        TimeZoneId = "UTC",
      };
      seedDb.ScriptSchedules.Add(schedule);
      await seedDb.SaveChangesAsync(TestContext.Current.CancellationToken);

      var oldRun = new ScriptRun
      {
        TenantId = tenant.Id,
        ScheduleId = schedule.Id,
        StartedAt = testApp.TimeProvider.GetUtcNow(),
      };
      seedDb.ScriptRuns.Add(oldRun);
      seedDb.ScriptRunResults.Add(new ScriptRunResult
      {
        TenantId = tenant.Id,
        Run = oldRun,
        DeviceId = device.Id,
        DeviceName = device.Name,
        StartedAt = oldRun.StartedAt,
        Status = ScriptRunResultStatus.Succeeded,
      });
      await seedDb.SaveChangesAsync(TestContext.Current.CancellationToken);
      oldRunId = oldRun.Id;

      testApp.TimeProvider.Advance(TimeSpan.FromDays(31));

      var recentRun = new ScriptRun
      {
        TenantId = tenant.Id,
        ScheduleId = schedule.Id,
        StartedAt = testApp.TimeProvider.GetUtcNow(),
      };
      seedDb.ScriptRuns.Add(recentRun);
      seedDb.ScriptRunResults.Add(new ScriptRunResult
      {
        TenantId = tenant.Id,
        Run = recentRun,
        DeviceId = device.Id,
        DeviceName = device.Name,
        StartedAt = recentRun.StartedAt,
        Status = ScriptRunResultStatus.Succeeded,
      });
      await seedDb.SaveChangesAsync(TestContext.Current.CancellationToken);
      recentRunId = recentRun.Id;
    }

    var removedCount = await backgroundService.CleanExpiredRuns(TestContext.Current.CancellationToken);

    Assert.Equal(1, removedCount);

    using var verifyScope = testApp.CreateScope();
    await using var db = verifyScope.ServiceProvider.GetRequiredService<AppDb>();

    var survivingRunIds = await db.ScriptRuns
      .IgnoreQueryFilters()
      .Select(x => x.Id)
      .ToListAsync(TestContext.Current.CancellationToken);
    Assert.DoesNotContain(oldRunId, survivingRunIds);
    Assert.Contains(recentRunId, survivingRunIds);

    var survivingResultRunIds = await db.ScriptRunResults
      .IgnoreQueryFilters()
      .Select(x => x.RunId)
      .ToListAsync(TestContext.Current.CancellationToken);
    Assert.Equal([recentRunId], survivingResultRunIds);
  }

  [Fact]
  public async Task CleanExpiredRuns_WhenRetentionDisabled_KeepsEveryRun()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(testOutput,
      extraConfiguration: new Dictionary<string, string?>
      {
        { "AppOptions:ScriptRunRetentionDays", "0" }
      });

    var backgroundService = testApp.Services.GetRequiredService<ScriptRunCleanupBackgroundService>();

    Guid runId;

    using (var scope = testApp.CreateScope())
    {
      await using var seedDb = scope.ServiceProvider.GetRequiredService<AppDb>();
      var tenant = await scope.ServiceProvider.CreateTestTenant("Retention Disabled Tenant");

      var script = new ScriptDefinition
      {
        TenantId = tenant.Id,
        Name = "Run.ps1",
        Content = "Write-Host 'hi'",
        TimeoutSeconds = 30,
      };
      seedDb.ScriptDefinitions.Add(script);
      await seedDb.SaveChangesAsync(TestContext.Current.CancellationToken);

      var schedule = new ScriptSchedule
      {
        TenantId = tenant.Id,
        CreatedById = Guid.NewGuid(),
        ScriptId = script.Id,
        Name = "Disabled retention schedule",
        StartAt = new DateTime(2026, 1, 1, 0, 17, 0),
        TimeZoneId = "UTC",
      };
      seedDb.ScriptSchedules.Add(schedule);
      await seedDb.SaveChangesAsync(TestContext.Current.CancellationToken);

      var run = new ScriptRun
      {
        TenantId = tenant.Id,
        ScheduleId = schedule.Id,
        StartedAt = testApp.TimeProvider.GetUtcNow().AddYears(-10),
      };
      seedDb.ScriptRuns.Add(run);
      await seedDb.SaveChangesAsync(TestContext.Current.CancellationToken);
      runId = run.Id;
    }

    var removedCount = await backgroundService.CleanExpiredRuns(TestContext.Current.CancellationToken);

    Assert.Equal(0, removedCount);

    using var verifyScope = testApp.CreateScope();
    await using var db = verifyScope.ServiceProvider.GetRequiredService<AppDb>();
    var survivingRunIds = await db.ScriptRuns
      .IgnoreQueryFilters()
      .Select(x => x.Id)
      .ToListAsync(TestContext.Current.CancellationToken);
    Assert.Equal([runId], survivingRunIds);
  }
}
