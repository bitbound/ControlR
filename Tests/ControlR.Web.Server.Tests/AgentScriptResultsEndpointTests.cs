using System.Net;
using System.Net.Http.Json;
using ControlR.Libraries.Api.Contracts.Dtos.AgentApi;
using ControlR.Libraries.Shared.Services.Encryption;
using ControlR.Web.Server.Data;
using ControlR.Web.Server.Data.Entities;
using Microsoft.EntityFrameworkCore;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.Extensions.DependencyInjection;

namespace ControlR.Web.Server.Tests;

/// <summary>
///   Pins the intake boundary. The signature proves which device is calling, but it does not cover the
///   body, so the endpoint must accept a result only for a dispatch the server made to that same device.
///   These cases are what stop a captured header or a compromised agent from writing into runs it was
///   never targeted by.
/// </summary>
public class AgentScriptResultsEndpointTests(ITestOutputHelper testOutput)
{
  private readonly ITestOutputHelper _testOutput = testOutput;

  [Fact]
  public async Task Upload_WhenBodyNamesAnotherDevice_IsForbidden()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    var (client, tenantId, deviceId, keyProvider, keyPair) = await SetupTenantAndDevice(testServer);
    var (runId, executionId) = await SeedDispatchedRow(testServer, tenantId, deviceId);

    // The signature proves the caller is deviceId, but the body names a different device. That is a
    // forged result regardless of whether a matching row exists.
    var body = new ScriptResultRequestDto(Guid.NewGuid(), runId, executionId, 0, "ok", false, string.Empty, false, false);
    using var request = CreateSignedPost(keyProvider, keyPair, deviceId, body);
    var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
  }

  [Fact]
  public async Task Upload_WhenExecutionIdDoesNotMatchTheDispatch_IsNotFound()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    var (client, tenantId, deviceId, keyProvider, keyPair) = await SetupTenantAndDevice(testServer);
    var (runId, _) = await SeedDispatchedRow(testServer, tenantId, deviceId);

    var body = new ScriptResultRequestDto(deviceId, runId, Guid.NewGuid(), 0, "ok", false, string.Empty, false, false);
    using var request = CreateSignedPost(keyProvider, keyPair, deviceId, body);
    var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
  }

  [Fact]
  public async Task Upload_WhenNoDispatchMatches_IsNotFound()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    var (client, _, deviceId, keyProvider, keyPair) = await SetupTenantAndDevice(testServer);

    var body = new ScriptResultRequestDto(deviceId, Guid.NewGuid(), Guid.NewGuid(), 0, "ok", false, string.Empty, false, false);
    using var request = CreateSignedPost(keyProvider, keyPair, deviceId, body);
    var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
  }

  [Fact]
  public async Task Upload_WithAValidDispatch_AcceptsAndPersists()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    var (client, tenantId, deviceId, keyProvider, keyPair) = await SetupTenantAndDevice(testServer);
    var (runId, executionId) = await SeedDispatchedRow(testServer, tenantId, deviceId);

    var body = new ScriptResultRequestDto(deviceId, runId, executionId, 0, "ok", false, string.Empty, false, false);
    using var request = CreateSignedPost(keyProvider, keyPair, deviceId, body);
    var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);

    // The 2xx must mean the row is already durable, so the agent can drop its spooled copy safely.
    using var scope = testServer.TestServer.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDb>();
    var row = await db.ScriptRunResults
      .IgnoreQueryFilters()
      .FirstAsync(x => x.RunId == runId && x.DeviceId == deviceId, TestContext.Current.CancellationToken);
    Assert.Equal(ScriptRunResultStatus.Succeeded, row.Status);
    Assert.Equal("ok", row.Stdout);
    Assert.NotNull(row.FinishedAt);
  }

  [Fact]
  public async Task Upload_WithNoSignature_IsRejected()
  {
    using var testServer = await TestWebServerBuilder.CreateTestServer(_testOutput);
    var (client, _, deviceId, _, _) = await SetupTenantAndDevice(testServer);

    var body = new ScriptResultRequestDto(deviceId, Guid.NewGuid(), Guid.NewGuid(), 0, "ok", false, string.Empty, false, false);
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

  private static async Task<(Guid RunId, Guid ExecutionId)> SeedDispatchedRow(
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
      IntervalMinutes = 60,
    };
    db.ScriptSchedules.Add(schedule);
    await db.SaveChangesAsync(ct);

    var run = new ScriptRun
    {
      TenantId = tenantId,
      ScheduleId = schedule.Id,
      StartedAt = DateTimeOffset.UtcNow,
      Status = ScriptRunStatus.InProgress,
      TotalTargets = 1,
      DispatchCompleted = true,
    };
    db.ScriptRuns.Add(run);
    await db.SaveChangesAsync(ct);

    var executionId = Guid.NewGuid();
    db.ScriptRunResults.Add(new ScriptRunResult
    {
      TenantId = tenantId,
      RunId = run.Id,
      DeviceId = deviceId,
      DeviceName = "Device",
      StartedAt = DateTimeOffset.UtcNow,
      Status = ScriptRunResultStatus.Dispatched,
      ExecutionId = executionId,
      Deadline = DateTimeOffset.UtcNow.AddMinutes(5),
    });
    await db.SaveChangesAsync(ct);

    return (run.Id, executionId);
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