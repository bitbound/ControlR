using System.Net;
using System.Net.Http.Json;
using ControlR.Libraries.Api.Contracts.Dtos.AgentApi;
using ControlR.Libraries.Shared.Services.Encryption;
using ControlR.Web.Server.Api.V1;
using ControlR.Web.Server.Data;
using ControlR.Web.Server.Data.Entities;
using ControlR.Web.Server.Services.AgentInstaller;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControlR.Web.Server.Tests;

/// <summary>
///   Pins the pull boundary. A signed device gets the runs still waiting on it, the creator's device
///   permission is re-checked before a run is handed over, and a row past its deadline or stopped by a
///   script delete is not offered.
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
  public async Task Get_NeverServesAnotherDevicesRows()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    var (client, tenantId, deviceId, keyProvider, _) = await SetupTenantAndDevice(testServer);
    var runId = await SeedWaitingRow(testServer, tenantId, deviceId, PermissionPresets.TenantAdministrator);

    var otherKeyPair = keyProvider.GenerateKeyPair();
    var otherDevice = await testServer.TestServer.Services.CreateTestDevice(
      tenantId,
      publicKeyBase64: Convert.ToBase64String(otherKeyPair.PublicKey));

    using var request = CreateSignedGet(keyProvider, otherKeyPair, otherDevice.Id);
    var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    var body = await response.Content.ReadFromJsonAsync<ScriptDispatchesResponseDto>(TestContext.Current.CancellationToken);
    Assert.NotNull(body);
    Assert.Empty(body!.Items);

    using var scope = testServer.TestServer.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    var row = await db.ScriptRunResults
      .IgnoreQueryFilters()
      .SingleAsync(x => x.RunId == runId && x.DeviceId == deviceId, TestContext.Current.CancellationToken);
    Assert.Equal(ScriptRunResultStatus.Created, row.Status);
  }

  [Fact]
  public async Task Get_WhenOneCreatorOwnsTwoSchedules_ServesBothDispatches()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    var (client, tenantId, deviceId, keyProvider, keyPair) = await SetupTenantAndDevice(testServer);

    using var scope = testServer.TestServer.Services.CreateScope();
    var creator = await scope.ServiceProvider.CreateTestUser(
      tenantId,
      $"shared-{Guid.NewGuid():N}@test.local",
      PermissionPresets.TenantAdministrator);

    var firstRunId = await SeedWaitingRow(testServer, tenantId, deviceId, creator.Id);
    var secondRunId = await SeedWaitingRow(testServer, tenantId, deviceId, creator.Id);

    using var request = CreateSignedGet(keyProvider, keyPair, deviceId);
    var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    var body = await response.Content.ReadFromJsonAsync<ScriptDispatchesResponseDto>(TestContext.Current.CancellationToken);
    Assert.NotNull(body);

    // One creator check serves both schedules, so a memoization bug that denied the second would show here.
    Assert.Equal(2, body!.Items.Count);
    Assert.Contains(body.Items, x => x.RunId == firstRunId);
    Assert.Contains(body.Items, x => x.RunId == secondRunId);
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

  [Theory]
  [InlineData(false, false, InstallerKeyRevokedReason.Retired)]
  [InlineData(false, true, InstallerKeyRevokedReason.Retired)]
  public async Task Get_WhenTheDeviceInstallerKeyIsNotBlocked_ServesTheDispatch(
    bool revoked,
    bool revokeAutoUninstalls,
    InstallerKeyRevokedReason revokedReason)
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    var (client, tenantId, deviceId, keyProvider, keyPair) = await SetupTenantAndDevice(testServer);
    _ = await SeedWaitingRow(testServer, tenantId, deviceId, PermissionPresets.TenantAdministrator, TimeSpan.FromMinutes(10));

    // A key revoked with no blocking rule still authenticates, and flags set at creation do not block
    // a key that was never revoked, so both devices are served.
    await CreateAndLinkInstallerKey(
      testServer,
      tenantId,
      deviceId,
      revokeBlocksAuth: false,
      revokeAutoUninstalls,
      revokedReason,
      revoked);

    using var request = CreateSignedGet(keyProvider, keyPair, deviceId);
    var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    var body = await response.Content.ReadFromJsonAsync<ScriptDispatchesResponseDto>(TestContext.Current.CancellationToken);
    Assert.NotNull(body);
    Assert.Single(body!.Items);
  }

  [Theory]
  [InlineData(false, true, false)]
  [InlineData(true, false, false)]
  [InlineData(false, false, true)]
  public async Task Get_WhenTheDeviceInstallerKeyIsRevokedUnderABlockingRule_ReturnsNothing(
    bool revokeBlocksAuth,
    bool revokeAutoUninstalls,
    bool useCompromisedReason)
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    var (client, tenantId, deviceId, keyProvider, keyPair) = await SetupTenantAndDevice(testServer);
    var runId = await SeedWaitingRow(testServer, tenantId, deviceId, PermissionPresets.TenantAdministrator, TimeSpan.FromMinutes(10));

    // Each case is one member of the hub handshake's refusal set: RevokeBlocksAuth, RevokeAutoUninstalls,
    // or the Compromised reason.
    await CreateAndLinkInstallerKey(
      testServer,
      tenantId,
      deviceId,
      revokeBlocksAuth,
      revokeAutoUninstalls,
      useCompromisedReason ? InstallerKeyRevokedReason.Compromised : InstallerKeyRevokedReason.Retired,
      revoked: true);

    using var request = CreateSignedGet(keyProvider, keyPair, deviceId);
    var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    var body = await response.Content.ReadFromJsonAsync<ScriptDispatchesResponseDto>(TestContext.Current.CancellationToken);
    Assert.NotNull(body);
    Assert.Empty(body!.Items);

    // The refusal closes the device's waiting rows with the operator-facing sentence, the way the
    // creator denial does, instead of leaving them to expire as a device silence.
    using var verifyScope = testServer.TestServer.Services.CreateScope();
    var verifyDb = verifyScope.ServiceProvider.GetRequiredService<AppDb>();
    var row = await verifyDb.ScriptRunResults
      .IgnoreQueryFilters()
      .SingleAsync(x => x.RunId == runId && x.DeviceId == deviceId, TestContext.Current.CancellationToken);
    Assert.Equal(ScriptRunResultStatus.Unauthorized, row.Status);
    Assert.Equal(InstallerKeyRevocationPolicy.RevocationMessage, row.Reason);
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
  public async Task Get_WhenTheRunsScriptWasDeletedAfterCreation_ServesNothing()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    var (client, tenantId, deviceId, keyProvider, keyPair) = await SetupTenantAndDevice(testServer);
    var runId = await SeedWaitingRow(testServer, tenantId, deviceId, PermissionPresets.TenantAdministrator, TimeSpan.FromMinutes(10));

    // Nulling ScriptId is the state a script delete leaves behind when the run was saved inside the
    // delete's read-to-delete window: the row survives as history, but it is not waiting work.
    using (var scope = testServer.TestServer.Services.CreateScope())
    {
      var db = scope.ServiceProvider.GetRequiredService<AppDb>();
      var run = await db.ScriptRuns.IgnoreQueryFilters().SingleAsync(x => x.Id == runId, TestContext.Current.CancellationToken);
      run.ScriptId = null;
      await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    using var request = CreateSignedGet(keyProvider, keyPair, deviceId);
    var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    var body = await response.Content.ReadFromJsonAsync<ScriptDispatchesResponseDto>(TestContext.Current.CancellationToken);
    Assert.NotNull(body);
    Assert.Empty(body!.Items);

    // The skipped run's row stops the way a script delete stops it, not as a device silence.
    using var verifyScope = testServer.TestServer.Services.CreateScope();
    var verifyDb = verifyScope.ServiceProvider.GetRequiredService<AppDb>();
    var row = await verifyDb.ScriptRunResults
      .IgnoreQueryFilters()
      .SingleAsync(x => x.RunId == runId && x.DeviceId == deviceId, TestContext.Current.CancellationToken);
    Assert.Equal(ScriptRunResultStatus.Cancelled, row.Status);
    Assert.Equal(ScriptsController.ScriptDeletedReason, row.Reason);
  }

  [Fact]
  public async Task Get_WhenTheScriptIsEditedAfterTheFire_ServesTheTextSavedWithTheRun()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    var (client, tenantId, deviceId, keyProvider, keyPair) = await SetupTenantAndDevice(testServer);
    _ = await SeedWaitingRow(testServer, tenantId, deviceId, PermissionPresets.TenantAdministrator, TimeSpan.FromMinutes(10));

    // An edit after the fire belongs to the next run, so the pending run keeps the text it was created with.
    using (var scope = testServer.TestServer.Services.CreateScope())
    {
      var db = scope.ServiceProvider.GetRequiredService<AppDb>();
      var script = await db.ScriptDefinitions.IgnoreQueryFilters().SingleAsync(TestContext.Current.CancellationToken);
      script.Content = "Write-Host 'edited'";
      script.TimeoutSeconds = 45;
      await db.SaveChangesAsync(TestContext.Current.CancellationToken);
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
  public async Task Get_WhenTheScriptWasDeletedAfterTheScheduleMovedOn_ReturnsNothing()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    var (client, tenantId, deviceId, keyProvider, keyPair) = await SetupTenantAndDevice(testServer);
    var runId = await SeedWaitingRow(testServer, tenantId, deviceId, PermissionPresets.TenantAdministrator, TimeSpan.FromMinutes(10));

    // The schedule moved to another script, so deleting the first one leaves the run standing.
    using (var scope = testServer.TestServer.Services.CreateScope())
    {
      var db = scope.ServiceProvider.GetRequiredService<AppDb>();
      var ct = TestContext.Current.CancellationToken;
      var schedule = await db.ScriptSchedules.IgnoreQueryFilters().SingleAsync(ct);
      var script = await db.ScriptDefinitions.IgnoreQueryFilters().SingleAsync(x => x.Id == schedule.ScriptId, ct);
      var creator = await db.Users.IgnoreQueryFilters().SingleAsync(x => x.Id == schedule.CreatedById, ct);

      var other = new ScriptDefinition { TenantId = tenantId, Name = "Other.ps1", Content = "Write-Host 'other'", TimeoutSeconds = 30 };
      db.ScriptDefinitions.Add(other);
      await db.SaveChangesAsync(ct);
      schedule.ScriptId = other.Id;
      await db.SaveChangesAsync(ct);

      var controller = await scope.CreateControllerWithUser<ScriptsController>(creator);
      var deletion = await controller.Delete(
        db,
        scope.ServiceProvider.GetRequiredService<IAuthorizationService>(),
        script.Id,
        tenantId,
        ct);
      Assert.IsType<NoContentResult>(deletion);
    }

    using var request = CreateSignedGet(keyProvider, keyPair, deviceId);
    var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    var body = await response.Content.ReadFromJsonAsync<ScriptDispatchesResponseDto>(TestContext.Current.CancellationToken);
    Assert.NotNull(body);
    Assert.Empty(body!.Items);

    // The run and its row stay as history, closed with the reason the device never ran them.
    using var verifyScope = testServer.TestServer.Services.CreateScope();
    var verifyDb = verifyScope.ServiceProvider.GetRequiredService<AppDb>();
    var row = await verifyDb.ScriptRunResults
      .IgnoreQueryFilters()
      .SingleAsync(x => x.RunId == runId && x.DeviceId == deviceId, TestContext.Current.CancellationToken);
    Assert.Equal(ScriptRunResultStatus.Cancelled, row.Status);
    Assert.Equal("The script was deleted before this device ran it.", row.Reason);
  }

  [Theory]
  [InlineData(ScriptRunResultStatus.Created)]
  [InlineData(ScriptRunResultStatus.Dispatched)]
  public async Task Get_WithAWaitingRow_ReturnsTheDispatch(ScriptRunResultStatus status)
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    var (client, tenantId, deviceId, keyProvider, keyPair) = await SetupTenantAndDevice(testServer);
    // Both waiting statuses are served, so a push that marked the row Dispatched is still repaired by a pull.
    var runId = await SeedWaitingRow(testServer, tenantId, deviceId, PermissionPresets.TenantAdministrator, TimeSpan.FromMinutes(10), status);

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

  private static async Task CreateAndLinkInstallerKey(
    TestWebServer testServer,
    Guid tenantId,
    Guid deviceId,
    bool revokeBlocksAuth,
    bool revokeAutoUninstalls,
    InstallerKeyRevokedReason revokedReason,
    bool revoked)
  {
    using var scope = testServer.TestServer.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    var ct = TestContext.Current.CancellationToken;

    var key = new AgentInstallerKey
    {
      TenantId = tenantId,
      CreatorId = deviceId,
      CreatorKind = InstallerKeyCreatorKind.User,
      HashedKey = "test-hash",
      RevokeBlocksAuth = revokeBlocksAuth,
      RevokeAutoUninstalls = revokeAutoUninstalls,
      RevokedAt = revoked ? testServer.TimeProvider.GetUtcNow() : null,
      RevokedReason = revoked ? revokedReason : null,
    };
    db.AgentInstallerKeys.Add(key);
    await db.SaveChangesAsync(ct);

    var device = await db.Devices.IgnoreQueryFilters().SingleAsync(x => x.Id == deviceId, ct);
    device.AgentInstallerKeyId = key.Id;
    await db.SaveChangesAsync(ct);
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
    TimeSpan? deadlineFromNow = null,
    ScriptRunResultStatus status = ScriptRunResultStatus.Created)
  {
    using var scope = testServer.TestServer.Services.CreateScope();
    var creator = await scope.ServiceProvider.CreateTestUser(tenantId, $"creator-{Guid.NewGuid():N}@test.local", creatorPreset);

    return await SeedWaitingRow(testServer, tenantId, deviceId, creator.Id, deadlineFromNow, status);
  }

  private static async Task<Guid> SeedWaitingRow(
    TestWebServer testServer,
    Guid tenantId,
    Guid deviceId,
    Guid creatorId,
    TimeSpan? deadlineFromNow = null,
    ScriptRunResultStatus status = ScriptRunResultStatus.Created)
  {
    using var scope = testServer.TestServer.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    var ct = TestContext.Current.CancellationToken;

    var script = new ScriptDefinition { TenantId = tenantId, Name = $"Run-{Guid.NewGuid():N}.ps1", Content = "Write-Host 'hi'", TimeoutSeconds = 30 };
    db.ScriptDefinitions.Add(script);
    await db.SaveChangesAsync(ct);

    var schedule = new ScriptSchedule
    {
      TenantId = tenantId,
      CreatedById = creatorId,
      ScriptId = script.Id,
      Name = $"Pull schedule {Guid.NewGuid():N}",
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
      ScriptContent = script.Content,
      TimeoutSeconds = script.TimeoutSeconds,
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
      Status = status,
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
