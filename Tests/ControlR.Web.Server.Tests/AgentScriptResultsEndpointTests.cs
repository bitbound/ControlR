using System.Net;
using System.Net.Http.Json;
using System.Text;
using ControlR.Libraries.Api.Contracts.Dtos.AgentApi;
using ControlR.Libraries.Shared.Services.Encryption;
using ControlR.Web.Server.Data;
using ControlR.Web.Server.Data.Entities;
using ControlR.Web.Server.Extensions.Database;
using ControlR.Web.Server.Services.AgentInstaller;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControlR.Web.Server.Tests;

/// <summary>
///   Pins the intake boundary. The signature proves which device is calling, but it does not cover the
///   body, so a result naming a different device is refused here. A row the tick timed out is still
///   writable, because the tick only inferred that from silence, while a row that already recorded a real
///   outcome is closed.
/// </summary>
public class AgentScriptResultsEndpointTests(ITestOutputHelper testOutput)
{
  private readonly ITestOutputHelper _testOutput = testOutput;

  [Fact]
  public async Task Upload_WhenAStreamCarriesANulByte_IsStoredOnPostgres()
  {
    // The relational path is the only one that reproduces the failure: Postgres rejects NUL in text with
    // SQLSTATE 22021, and the in-memory provider stores the character without complaint.
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput, useInMemoryDatabase: false);
    var (client, tenantId, deviceId, keyProvider, keyPair) = await SetupTenantAndDevice(testServer);
    var runId = await SeedWaitingRow(testServer, tenantId, deviceId);

    var body = new ScriptResultRequestDto(deviceId, runId, ScriptRunResultStatus.Succeeded, 0, "out\u0000put", false, "err\u0000or", false);
    using var request = CreateSignedPost(keyProvider, keyPair, deviceId, body);
    var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);

    using var verifyScope = testServer.TestServer.Services.CreateScope();
    var verifyDb = verifyScope.ServiceProvider.GetRequiredService<AppDb>();
    var row = await verifyDb.ScriptRunResults
      .IgnoreQueryFilters()
      .SingleAsync(x => x.RunId == runId && x.DeviceId == deviceId, TestContext.Current.CancellationToken);

    Assert.Equal("output", row.Stdout);
    Assert.Equal("error", row.Stderr);
  }

  [Fact]
  public async Task Upload_WhenAStreamCarriesANulByte_StoresTheStreamWithoutIt()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    var (client, tenantId, deviceId, keyProvider, keyPair) = await SetupTenantAndDevice(testServer);
    var runId = await SeedWaitingRow(testServer, tenantId, deviceId);

    // A script printing U+0000 is ordinary, for example Get-Content of a UTF-16 file with no BOM.
    var body = new ScriptResultRequestDto(deviceId, runId, ScriptRunResultStatus.Succeeded, 0, "out\u0000put", false, "err\u0000or", false);
    using var request = CreateSignedPost(keyProvider, keyPair, deviceId, body);
    var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);

    using var verifyScope = testServer.TestServer.Services.CreateScope();
    var verifyDb = verifyScope.ServiceProvider.GetRequiredService<AppDb>();
    var row = await verifyDb.ScriptRunResults
      .IgnoreQueryFilters()
      .SingleAsync(x => x.RunId == runId && x.DeviceId == deviceId, TestContext.Current.CancellationToken);

    Assert.Equal("output", row.Stdout);
    Assert.Equal("error", row.Stderr);
  }

  [Theory]
  [InlineData("stdout")]
  [InlineData("stderr")]
  public async Task Upload_WhenAStreamIsNull_IsBadRequest(string stream)
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    var (client, tenantId, deviceId, keyProvider, keyPair) = await SetupTenantAndDevice(testServer);
    var runId = await SeedWaitingRow(testServer, tenantId, deviceId);

    // Both streams are non-nullable on the contract, so only an explicit null in the JSON reaches the
    // handler as null. Storing one would put a value the read paths do not expect into the column.
    var body = stream == "stdout"
      ? $$"""{"deviceId":"{{deviceId}}","runId":"{{runId}}","status":1,"exitCode":1,"stdout":null,"stderr":"","stdoutTruncated":false,"stderrTruncated":false}"""
      : $$"""{"deviceId":"{{deviceId}}","runId":"{{runId}}","status":1,"exitCode":1,"stdout":"boom","stderr":null,"stdoutTruncated":false,"stderrTruncated":false}""";

    using var request = CreateSignedPost(keyProvider, keyPair, deviceId, body);
    var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
  }

  [Fact]
  public async Task Upload_WhenBodyNamesAnotherDevice_IsForbidden()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    var (client, tenantId, deviceId, keyProvider, keyPair) = await SetupTenantAndDevice(testServer);
    var runId = await SeedWaitingRow(testServer, tenantId, deviceId);

    // The signature proves the caller is deviceId, but the body names a different device. That is a
    // forged result regardless of whether a matching row exists.
    var body = new ScriptResultRequestDto(Guid.NewGuid(), runId, ScriptRunResultStatus.Succeeded, 0, "ok", false, string.Empty, false);
    using var request = CreateSignedPost(keyProvider, keyPair, deviceId, body);
    var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
  }

  [Theory]
  [InlineData("""
    "exitCode":1,"stdout":"boom","stdoutTruncated":false,"stderr":"","stderrTruncated":false
    """)]
  [InlineData("""
    "status":null,"exitCode":1,"stdout":"boom","stdoutTruncated":false,"stderr":"","stderrTruncated":false
    """)]
  public async Task Upload_WhenTheBodyCarriesNoStatus_IsBadRequestAndTheRowKeepsWaiting(string tail)
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    var (client, tenantId, deviceId, keyProvider, keyPair) = await SetupTenantAndDevice(testServer);
    var runId = await SeedWaitingRow(testServer, tenantId, deviceId);

    // An omitted status binds to Succeeded, which is zero and inside the accepted set, so the field has to
    // be required at the contract rather than filtered by value. A body that reports exit code 1 with no
    // status would otherwise be written as a success.
    var body = $$"""{"deviceId":"{{deviceId}}","runId":"{{runId}}",{{tail}}}""";
    using var request = CreateSignedPost(keyProvider, keyPair, deviceId, body);
    var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

    using var verifyScope = testServer.TestServer.Services.CreateScope();
    var verifyDb = verifyScope.ServiceProvider.GetRequiredService<AppDb>();
    var row = await verifyDb.ScriptRunResults
      .IgnoreQueryFilters()
      .SingleAsync(x => x.RunId == runId && x.DeviceId == deviceId, TestContext.Current.CancellationToken);

    Assert.Equal(ScriptRunResultStatus.Created, row.Status);
    Assert.Null(row.ExitCode);
  }

  [Fact]
  public async Task Upload_WhenTheDevicesInstallerKeyIsRevokedBlocking_IsForbidden()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    var (client, tenantId, deviceId, keyProvider, keyPair) = await SetupTenantAndDevice(testServer);
    var runId = await SeedWaitingRow(testServer, tenantId, deviceId);

    // A key whose revocation blocks auth, linked to the calling device.
    using (var scope = testServer.TestServer.Services.CreateScope())
    {
      var db = scope.ServiceProvider.GetRequiredService<AppDb>();
      var creator = await scope.ServiceProvider.CreateTestUser(tenantId, $"creator-{Guid.NewGuid():N}@test.local", PermissionPresets.TenantAdministrator);
      var keyManager = scope.ServiceProvider.GetRequiredService<IAgentInstallerKeyManager>();
      var key = await keyManager.CreateKey(tenantId, creator.Id, InstallerKeyCreatorKind.User, null, null, "Blocked Key", revokeBlocksAuth: true);
      await keyManager.RevokeKey(key.Id, InstallerKeyRevokedReason.Retired, TestActors.UserPrincipal(creator.Id, tenantId), tenantId, TestContext.Current.CancellationToken);

      var device = await db.Devices.IgnoreQueryFilters()
        .SingleAsync(x => x.Id == deviceId, TestContext.Current.CancellationToken);
      device.AgentInstallerKeyId = key.Id;
      await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    var body = new ScriptResultRequestDto(deviceId, runId, ScriptRunResultStatus.Succeeded, 0, "ok", false, string.Empty, false);
    using var request = CreateSignedPost(keyProvider, keyPair, deviceId, body);
    var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

    // The signature proves the device, not its key, so without this check a revoked device could still
    // report; the upload refuses it and the waiting row stays unwritten.
    Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

    using var verifyScope = testServer.TestServer.Services.CreateScope();
    var verifyDb = verifyScope.ServiceProvider.GetRequiredService<AppDb>();
    var row = await verifyDb.ScriptRunResults
      .IgnoreQueryFilters()
      .SingleAsync(x => x.RunId == runId && x.DeviceId == deviceId, TestContext.Current.CancellationToken);
    Assert.Equal(ScriptRunResultStatus.Created, row.Status);
  }

  [Fact]
  public async Task Upload_WhenTheRowAlreadyRecordedAResult_IsNotFoundAndStaysClosed()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    var (client, tenantId, deviceId, keyProvider, keyPair) = await SetupTenantAndDevice(testServer);
    var runId = await SeedWaitingRow(testServer, tenantId, deviceId);

    var first = new ScriptResultRequestDto(deviceId, runId, ScriptRunResultStatus.Succeeded, 0, "first result", false, string.Empty, false);
    using (var firstRequest = CreateSignedPost(keyProvider, keyPair, deviceId, first))
    {
      var firstResponse = await client.SendAsync(firstRequest, TestContext.Current.CancellationToken);
      Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
    }

    var second = new ScriptResultRequestDto(deviceId, runId, ScriptRunResultStatus.Failed, 1, "second result", false, string.Empty, false);
    using var secondRequest = CreateSignedPost(keyProvider, keyPair, deviceId, second);
    var response = await client.SendAsync(secondRequest, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);

    using var verifyScope = testServer.TestServer.Services.CreateScope();
    var verifyDb = verifyScope.ServiceProvider.GetRequiredService<AppDb>();
    var row = await verifyDb.ScriptRunResults
      .IgnoreQueryFilters()
      .SingleAsync(x => x.RunId == runId && x.DeviceId == deviceId, TestContext.Current.CancellationToken);

    Assert.Equal(ScriptRunResultStatus.Succeeded, row.Status);
    Assert.Equal("first result", row.Stdout);
  }

  [Theory]
  [InlineData(ScriptRunResultStatus.TimedOut, "The device did not report a result before the deadline.")]
  [InlineData(ScriptRunResultStatus.Cancelled, "The script was deleted before this device ran it.")]
  public async Task Upload_WhenTheRowAlreadyTimedOutOrWasCancelled_IsSupersededByTheAgentsReport(
    ScriptRunResultStatus status,
    string reason)
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    var (client, tenantId, deviceId, keyProvider, keyPair) = await SetupTenantAndDevice(testServer);
    var runId = await SeedWaitingRow(testServer, tenantId, deviceId);

    using (var scope = testServer.TestServer.Services.CreateScope())
    {
      var db = scope.ServiceProvider.GetRequiredService<AppDb>();
      await db.ScriptRunResults
        .IgnoreQueryFilters()
        .Where(x => x.RunId == runId && x.DeviceId == deviceId)
        .ExecuteUpdateCompat(
          db,
          query => query.ExecuteUpdateAsync(
            setters => setters
              .SetProperty(x => x.Status, status)
              .SetProperty(x => x.Reason, reason),
            TestContext.Current.CancellationToken),
          entity =>
          {
            entity.Status = status;
            entity.Reason = reason;
          },
          TestContext.Current.CancellationToken);
    }

    // A whole-hour instant past the seeded start, so a stamp taken from the wall clock cannot match it.
    var finishedAt = testServer.TimeProvider.GetUtcNow() + TimeSpan.FromHours(1);
    testServer.TimeProvider.SetUtcNow(finishedAt);

    // A timeout was only inferred from silence, and a cancel cannot reach a device that already had the
    // text, so the report of what actually happened wins.
    var body = new ScriptResultRequestDto(deviceId, runId, ScriptRunResultStatus.Expired, null, string.Empty, false, string.Empty, false);
    using var request = CreateSignedPost(keyProvider, keyPair, deviceId, body);
    var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);

    using var verifyScope = testServer.TestServer.Services.CreateScope();
    var verifyDb = verifyScope.ServiceProvider.GetRequiredService<AppDb>();
    var row = await verifyDb.ScriptRunResults
      .IgnoreQueryFilters()
      .SingleAsync(x => x.RunId == runId && x.DeviceId == deviceId, TestContext.Current.CancellationToken);

    Assert.Equal(ScriptRunResultStatus.Expired, row.Status);
    Assert.Null(row.ExitCode);
    Assert.Null(row.Reason);
    Assert.Equal(finishedAt, row.FinishedAt);
  }

  [Fact]
  public async Task Upload_WhenTheRowWasDeniedByPull_IsSupersededByTheAgentsReport()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    var (client, tenantId, deviceId, keyProvider, keyPair) = await SetupTenantAndDevice(testServer);
    var runId = await SeedWaitingRow(testServer, tenantId, deviceId);

    using (var scope = testServer.TestServer.Services.CreateScope())
    {
      var db = scope.ServiceProvider.GetRequiredService<AppDb>();
      await db.ScriptRunResults
        .IgnoreQueryFilters()
        .Where(x => x.RunId == runId && x.DeviceId == deviceId)
        .ExecuteUpdateCompat(
          db,
          query => query.ExecuteUpdateAsync(
            setters => setters
              .SetProperty(x => x.Status, ScriptRunResultStatus.Unauthorized)
              .SetProperty(x => x.Reason, "The schedule's creator does not have permission to run commands on this device."),
            TestContext.Current.CancellationToken),
          entity =>
          {
            entity.Status = ScriptRunResultStatus.Unauthorized;
            entity.Reason = "The schedule's creator does not have permission to run commands on this device.";
          },
          TestContext.Current.CancellationToken);
    }

    // The pull denied the row after the push had already landed and the script ran. The agent's observed
    // outcome must win over the server's denial, or a completed run is mislabeled.
    var body = new ScriptResultRequestDto(deviceId, runId, ScriptRunResultStatus.Succeeded, 0, "ok", false, string.Empty, false);
    using var request = CreateSignedPost(keyProvider, keyPair, deviceId, body);
    var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);

    using var verifyScope = testServer.TestServer.Services.CreateScope();
    var verifyDb = verifyScope.ServiceProvider.GetRequiredService<AppDb>();
    var row = await verifyDb.ScriptRunResults
      .IgnoreQueryFilters()
      .SingleAsync(x => x.RunId == runId && x.DeviceId == deviceId, TestContext.Current.CancellationToken);

    Assert.Equal(ScriptRunResultStatus.Succeeded, row.Status);
    Assert.Null(row.Reason);

    // The supersede must persist the observed fields, not just the status.
    Assert.Equal(0, row.ExitCode);
    Assert.NotNull(row.FinishedAt);
  }

  [Fact]
  public async Task Upload_WhenTheRowWasRefusedAtCreation_StaysClosed()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    var (client, tenantId, deviceId, keyProvider, keyPair) = await SetupTenantAndDevice(testServer);
    var runId = await SeedWaitingRow(testServer, tenantId, deviceId);

    using (var scope = testServer.TestServer.Services.CreateScope())
    {
      var db = scope.ServiceProvider.GetRequiredService<AppDb>();
      await db.ScriptRunResults
        .IgnoreQueryFilters()
        .Where(x => x.RunId == runId && x.DeviceId == deviceId)
        .ExecuteUpdateCompat(
          db,
          query => query.ExecuteUpdateAsync(
            setters => setters
              .SetProperty(x => x.Status, ScriptRunResultStatus.Unauthorized)
              .SetProperty(x => x.Deadline, (DateTimeOffset?)null)
              .SetProperty(x => x.Reason, "The schedule's creator does not have permission to run commands on this device."),
            TestContext.Current.CancellationToken),
          entity =>
          {
            entity.Status = ScriptRunResultStatus.Unauthorized;
            entity.Deadline = null;
            entity.Reason = "The schedule's creator does not have permission to run commands on this device.";
          },
          TestContext.Current.CancellationToken);
    }

    // A refusal at creation never dispatched the script (null deadline), so the agent has no observed
    // outcome to report and the row stays closed.
    var body = new ScriptResultRequestDto(deviceId, runId, ScriptRunResultStatus.Succeeded, 0, "ok", false, string.Empty, false);
    using var request = CreateSignedPost(keyProvider, keyPair, deviceId, body);
    var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);

    using var verifyScope = testServer.TestServer.Services.CreateScope();
    var verifyDb = verifyScope.ServiceProvider.GetRequiredService<AppDb>();
    var row = await verifyDb.ScriptRunResults
      .IgnoreQueryFilters()
      .SingleAsync(x => x.RunId == runId && x.DeviceId == deviceId, TestContext.Current.CancellationToken);

    Assert.Equal(ScriptRunResultStatus.Unauthorized, row.Status);
  }

  [Theory]
  [InlineData(ScriptRunResultStatus.Created)]
  [InlineData(ScriptRunResultStatus.Dispatched)]
  [InlineData(ScriptRunResultStatus.Unauthorized)]
  [InlineData(ScriptRunResultStatus.Cancelled)]
  [InlineData(999)]
  public async Task Upload_WithAStatusTheAgentMayNotReport_IsBadRequest(ScriptRunResultStatus status)
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    var (client, tenantId, deviceId, keyProvider, keyPair) = await SetupTenantAndDevice(testServer);
    var runId = await SeedWaitingRow(testServer, tenantId, deviceId);

    // The agent reports what it observed on the device. Anything else is either a waiting state, which an
    // upload must not reopen, or a state only the server assigns, or a number that is not a state at all.
    var body = new ScriptResultRequestDto(deviceId, runId, status, null, string.Empty, false, string.Empty, false);
    using var request = CreateSignedPost(keyProvider, keyPair, deviceId, body);
    var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
  }

  [Fact]
  public async Task Upload_WithAValidDispatch_ReturnsOk()
  {
    // The only CI run of the result-intake update's SQL, so it needs a relational provider.
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput, useInMemoryDatabase: false);
    var (client, tenantId, deviceId, keyProvider, keyPair) = await SetupTenantAndDevice(testServer);
    var runId = await SeedWaitingRow(testServer, tenantId, deviceId);

    // Postgres stores microseconds, so the sentinel is a whole second. A stamp from the wall clock cannot
    // equal it, which pins this relational setter's FinishedAt to the injected provider.
    var finishedAt = DateTimeOffset.FromUnixTimeSeconds(testServer.TimeProvider.GetUtcNow().ToUnixTimeSeconds() + 120);
    testServer.TimeProvider.SetUtcNow(finishedAt);

    var body = new ScriptResultRequestDto(deviceId, runId, ScriptRunResultStatus.Succeeded, 0, "ok", false, string.Empty, false);
    using var request = CreateSignedPost(keyProvider, keyPair, deviceId, body);
    var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

    // A 200 means the row is written, not queued, so the agent may drop its spooled copy.
    Assert.Equal(HttpStatusCode.OK, response.StatusCode);

    using var verifyScope = testServer.TestServer.Services.CreateScope();
    var verifyDb = verifyScope.ServiceProvider.GetRequiredService<AppDb>();
    var row = await verifyDb.ScriptRunResults
      .IgnoreQueryFilters()
      .SingleAsync(x => x.RunId == runId && x.DeviceId == deviceId, TestContext.Current.CancellationToken);

    Assert.Equal(finishedAt, row.FinishedAt);
  }

  [Fact]
  public async Task Upload_WithNoSignature_IsRejected()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    var (client, _, deviceId, _, _) = await SetupTenantAndDevice(testServer);

    var body = new ScriptResultRequestDto(deviceId, Guid.NewGuid(), ScriptRunResultStatus.Succeeded, 0, "ok", false, string.Empty, false);
    var response = await client.PostAsJsonAsync(
      HttpConstants.Agent.ScriptResultsEndpoint,
      body,
      TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
  }

  private static HttpRequestMessage CreateSignedPost(
    IEd25519KeyProvider keyProvider,
    Ed25519KeyPair keyPair,
    Guid deviceId,
    ScriptResultRequestDto body)
  {
    var attestation = new AgentRequestAttestationDto(deviceId, HttpMethod.Post.Method, HttpConstants.Agent.ScriptResultsEndpoint);
    var signedDto = keyProvider.Sign(attestation, keyPair.PrivateKey, Convert.ToBase64String(keyPair.PublicKey));

    var request = new HttpRequestMessage(HttpMethod.Post, HttpConstants.Agent.ScriptResultsEndpoint);
    request.Headers.TryAddWithoutValidation(AgentSignatureHeader.Name, AgentSignatureHeader.Encode(signedDto));
    request.Content = JsonContent.Create(body);
    return request;
  }

  /// <summary>
  /// Signs a body written by hand, for the shapes the contract type cannot express because a missing field
  /// binds to a value before the endpoint ever sees it.
  /// </summary>
  private static HttpRequestMessage CreateSignedPost(
    IEd25519KeyProvider keyProvider,
    Ed25519KeyPair keyPair,
    Guid deviceId,
    string body)
  {
    var attestation = new AgentRequestAttestationDto(deviceId, HttpMethod.Post.Method, HttpConstants.Agent.ScriptResultsEndpoint);
    var signedDto = keyProvider.Sign(attestation, keyPair.PrivateKey, Convert.ToBase64String(keyPair.PublicKey));

    var request = new HttpRequestMessage(HttpMethod.Post, HttpConstants.Agent.ScriptResultsEndpoint);
    request.Headers.TryAddWithoutValidation(AgentSignatureHeader.Name, AgentSignatureHeader.Encode(signedDto));
    request.Content = new StringContent(body, Encoding.UTF8, "application/json");
    return request;
  }

  private static async Task<Guid> SeedWaitingRow(
    TestWebServer testServer,
    Guid tenantId,
    Guid deviceId)
  {
    using var scope = testServer.TestServer.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    var ct = TestContext.Current.CancellationToken;

    var creator = await scope.ServiceProvider.CreateTestUser(tenantId, $"creator-{Guid.NewGuid():N}@test.local", PermissionPresets.TenantAdministrator);
    var script = new ScriptDefinition { TenantId = tenantId, Name = "Run.ps1", Content = "Write-Host 'hi'", TimeoutSeconds = 30 };
    db.ScriptDefinitions.Add(script);
    await db.SaveChangesAsync(ct);

    var schedule = new ScriptSchedule
    {
      TenantId = tenantId,
      CreatedById = creator.Id,
      ScriptId = script.Id,
      Name = "Intake schedule",
      RepeatInterval = ScriptRepeatInterval.Hourly,
      StartAt = new DateTime(2026, 1, 1, 0, 17, 0),
      TimeZoneId = "UTC",
    };
    db.ScriptSchedules.Add(schedule);
    await db.SaveChangesAsync(ct);

    // The endpoint stamps FinishedAt from the harness clock, so the row must start on that same clock or
    // the stored row finishes before it began.
    var startedAt = testServer.TimeProvider.GetUtcNow();

    var run = new ScriptRun
    {
      TenantId = tenantId,
      ScheduleId = schedule.Id,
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
      Deadline = startedAt.AddMinutes(5),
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
