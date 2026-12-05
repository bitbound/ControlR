using System.Net;
using System.Net.Http.Json;
using ControlR.Libraries.Api.Contracts.Dtos.AgentApi;
using ControlR.Libraries.Shared.Services.Encryption;
using ControlR.Web.Server.Data;
using ControlR.Web.Server.Data.Entities;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControlR.Web.Server.Tests;

/// <summary>
///   Pins the pull boundary. A signed device gets the runs still waiting on it, the creator's device
///   permission is re-checked before a run is handed over, and a row past its deadline is not offered.
/// </summary>
public class AgentScriptDispatchesEndpointTests(ITestOutputHelper testOutput)
{
  private readonly ITestOutputHelper _testOutput = testOutput;

  [Fact]
  public async Task Get_ComputesTheCutoffWithoutTheUploadGrace()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    var (client, tenantId, deviceId, keyProvider, keyPair) = await SetupTenantAndDevice(testServer);

    // The script's timeout is 30s and the deadline is cutoff plus 5min grace, so a deadline 5:30 out means
    // the dispatch cutoff is 30s out. The pull must send 30s, not the grace-inclusive 5:30.
    _ = await SeedWaitingRow(testServer, tenantId, deviceId, PermissionPresets.TenantAdministrator, TimeSpan.FromSeconds(330));

    using var request = CreateSignedGet(keyProvider, keyPair, deviceId);
    var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    var body = await response.Content.ReadFromJsonAsync<ScriptDispatchesResponseDto>(TestContext.Current.CancellationToken);
    Assert.NotNull(body);
    var dispatch = Assert.Single(body!.Items);
    Assert.Equal(TimeSpan.FromSeconds(30), dispatch.Cutoff);
  }

  [Fact]
  public async Task Get_WhenTheCreatorCannotExecuteOnTheDevice_ClosesTheRowUnauthorized()
  {
    // The only CI run of the pull's denial update SQL, so it needs a relational provider.
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput, useInMemoryDatabase: false);
    var (client, tenantId, deviceId, keyProvider, keyPair) = await SetupTenantAndDevice(testServer);

    // Scripts Manager is authorship only, with no device.script.execute, so the pull must refuse the run.
    var runId = await SeedWaitingRow(testServer, tenantId, deviceId, PermissionPresets.ScriptsManager);

    using var request = CreateSignedGet(keyProvider, keyPair, deviceId);
    var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    var body = await response.Content.ReadFromJsonAsync<ScriptDispatchesResponseDto>(TestContext.Current.CancellationToken);
    Assert.NotNull(body);
    Assert.Empty(body!.Items);

    using var verifyScope = testServer.TestServer.Services.CreateScope();
    var verifyDb = verifyScope.ServiceProvider.GetRequiredService<AppDb>();
    var row = await verifyDb.ScriptRunResults
      .IgnoreQueryFilters()
      .SingleAsync(x => x.RunId == runId && x.DeviceId == deviceId, TestContext.Current.CancellationToken);

    Assert.Equal(ScriptRunResultStatus.Unauthorized, row.Status);
  }

  [Fact]
  public async Task Get_WhenTheRowIsPastItsDeadline_ReturnsNothing()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    var (client, tenantId, deviceId, keyProvider, keyPair) = await SetupTenantAndDevice(testServer);
    _ = await SeedWaitingRow(testServer, tenantId, deviceId, PermissionPresets.TenantAdministrator, TimeSpan.FromMinutes(-1));

    using var request = CreateSignedGet(keyProvider, keyPair, deviceId);
    var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    var body = await response.Content.ReadFromJsonAsync<ScriptDispatchesResponseDto>(TestContext.Current.CancellationToken);
    Assert.NotNull(body);
    Assert.Empty(body!.Items);
  }

  [Fact]
  public async Task Get_WhenTheScheduleWasRepointedAfterTheFire_ServesTheRunsOwnScript()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    var (client, tenantId, deviceId, keyProvider, keyPair) = await SetupTenantAndDevice(testServer);
    _ = await SeedWaitingRow(testServer, tenantId, deviceId, PermissionPresets.TenantAdministrator, TimeSpan.FromMinutes(10));

    // Repoint the schedule after the run fired. The pending run belongs to the script it fired for.
    using (var scope = testServer.TestServer.Services.CreateScope())
    {
      var db = scope.ServiceProvider.GetRequiredService<AppDb>();
      var ct = TestContext.Current.CancellationToken;
      var schedule = await db.ScriptSchedules.IgnoreQueryFilters().SingleAsync(ct);
      var other = new ScriptDefinition
      {
        TenantId = tenantId,
        Name = "Other.ps1",
        Content = "Write-Host 'repointed'",
        TimeoutSeconds = 45,
      };
      db.ScriptDefinitions.Add(other);
      schedule.ScriptId = other.Id;
      await db.SaveChangesAsync(ct);
    }

    using var request = CreateSignedGet(keyProvider, keyPair, deviceId);
    var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    var body = await response.Content.ReadFromJsonAsync<ScriptDispatchesResponseDto>(TestContext.Current.CancellationToken);
    Assert.NotNull(body);
    var dispatch = Assert.Single(body!.Items);
    Assert.Equal("Write-Host 'hi'", dispatch.Command);
    Assert.Equal(TimeSpan.FromSeconds(30), dispatch.Timeout);
  }

  [Fact]
  public async Task Get_WhenTheScriptIsGone_LeavesTheRowWaiting()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    var (client, tenantId, deviceId, keyProvider, keyPair) = await SetupTenantAndDevice(testServer);
    var runId = await SeedWaitingRow(testServer, tenantId, deviceId, PermissionPresets.TenantAdministrator);

    // Nulling the run's script is what the SetNull foreign key does when the definition is deleted, so
    // the pull cannot hand the run over.
    using (var scope = testServer.TestServer.Services.CreateScope())
    {
      var db = scope.ServiceProvider.GetRequiredService<AppDb>();
      var run = await db.ScriptRuns
        .IgnoreQueryFilters()
        .SingleAsync(x => x.Id == runId, TestContext.Current.CancellationToken);
      run.ScriptId = null;
      await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    using var request = CreateSignedGet(keyProvider, keyPair, deviceId);
    var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    var body = await response.Content.ReadFromJsonAsync<ScriptDispatchesResponseDto>(TestContext.Current.CancellationToken);
    Assert.NotNull(body);
    Assert.Empty(body!.Items);

    // The row is left waiting rather than closed, so a report from an earlier push can still land.
    using var verifyScope = testServer.TestServer.Services.CreateScope();
    var verifyDb = verifyScope.ServiceProvider.GetRequiredService<AppDb>();
    var verified = await verifyDb.ScriptRunResults
      .IgnoreQueryFilters()
      .SingleAsync(x => x.RunId == runId && x.DeviceId == deviceId, TestContext.Current.CancellationToken);
    Assert.Equal(ScriptRunResultStatus.Created, verified.Status);
  }

  [Fact]
  public async Task Get_WithAWaitingRow_ReturnsTheDispatch()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    var (client, tenantId, deviceId, keyProvider, keyPair) = await SetupTenantAndDevice(testServer);
    var runId = await SeedWaitingRow(testServer, tenantId, deviceId, PermissionPresets.TenantAdministrator, TimeSpan.FromMinutes(10));

    using var request = CreateSignedGet(keyProvider, keyPair, deviceId);
    var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    var body = await response.Content.ReadFromJsonAsync<ScriptDispatchesResponseDto>(TestContext.Current.CancellationToken);
    Assert.NotNull(body);
    var dispatch = Assert.Single(body!.Items);
    Assert.Equal(runId, dispatch.RunId);
    Assert.Equal("Write-Host 'hi'", dispatch.Command);
    Assert.True(dispatch.Cutoff > TimeSpan.Zero);
  }

  [Fact]
  public async Task Get_WithNoSignature_IsRejected()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    var (client, _, _, _, _) = await SetupTenantAndDevice(testServer);

    var response = await client.GetAsync(HttpConstants.Agent.ScriptDispatchesEndpoint, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
  }

  private static HttpRequestMessage CreateSignedGet(
    IEd25519KeyProvider keyProvider,
    Ed25519KeyPair keyPair,
    Guid deviceId)
  {
    var attestation = new AgentRequestAttestationDto(deviceId, HttpMethod.Get.Method, HttpConstants.Agent.ScriptDispatchesEndpoint);
    var signedDto = keyProvider.Sign(attestation, keyPair.PrivateKey, Convert.ToBase64String(keyPair.PublicKey));

    var request = new HttpRequestMessage(HttpMethod.Get, HttpConstants.Agent.ScriptDispatchesEndpoint);
    request.Headers.TryAddWithoutValidation(AgentSignatureHeader.Name, AgentSignatureHeader.Encode(signedDto));
    return request;
  }

  private static async Task<Guid> SeedWaitingRow(
    TestWebServer testServer,
    Guid tenantId,
    Guid deviceId,
    string creatorPreset,
    TimeSpan? deadlineFromNow = null)
  {
    using var scope = testServer.TestServer.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    var ct = TestContext.Current.CancellationToken;

    var creator = await scope.ServiceProvider.CreateTestUser(tenantId, $"creator-{Guid.NewGuid():N}@test.local", creatorPreset);
    var script = new ScriptDefinition { TenantId = tenantId, Name = "Run.ps1", Content = "Write-Host 'hi'", TimeoutSeconds = 30 };
    db.ScriptDefinitions.Add(script);
    await db.SaveChangesAsync(ct);

    var schedule = new ScriptSchedule
    {
      TenantId = tenantId,
      CreatedById = creator.Id,
      ScriptId = script.Id,
      Name = "Pull schedule",
      RepeatInterval = ScriptRepeatInterval.Hourly,
      StartAt = new DateTime(2026, 1, 1, 0, 17, 0),
      TimeZoneId = "UTC",
    };
    db.ScriptSchedules.Add(schedule);
    await db.SaveChangesAsync(ct);

    var startedAt = testServer.TimeProvider.GetUtcNow();

    var run = new ScriptRun
    {
      TenantId = tenantId,
      ScheduleId = schedule.Id,
      ScriptId = script.Id,
      StartedAt = startedAt,
    };
    db.ScriptRuns.Add(run);
    await db.SaveChangesAsync(ct);

    db.ScriptRunResults.Add(new ScriptRunResult
    {
      TenantId = tenantId,
      RunId = run.Id,
      DeviceId = deviceId,
      DeviceName = "Device",
      StartedAt = startedAt,
      Status = ScriptRunResultStatus.Created,
      Deadline = startedAt.Add(deadlineFromNow ?? TimeSpan.FromMinutes(5)),
    });
    await db.SaveChangesAsync(ct);

    return run.Id;
  }

  private async Task<(HttpClient Client, Guid TenantId, Guid DeviceId, IEd25519KeyProvider KeyProvider, Ed25519KeyPair KeyPair)> SetupTenantAndDevice(
    TestWebServer testServer)
  {
    var tenant = await testServer.TestServer.Services.CreateTestTenant();
    var keyProvider = testServer.TestServer.Services.GetRequiredService<IEd25519KeyProvider>();
    var keyPair = keyProvider.GenerateKeyPair();
    var device = await testServer.TestServer.Services.CreateTestDevice(
      tenant.Id,
      publicKeyBase64: Convert.ToBase64String(keyPair.PublicKey));

    return (testServer.TestServer.CreateClient(), tenant.Id, device.Id, keyProvider, keyPair);
  }
}
