using System.Net;
using ControlR.Web.Server.Data;
using ControlR.Web.Server.Data.Entities;
using ControlR.Web.Server.Primitives;
using ControlR.Web.Server.Services.AgentInstaller;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControlR.Web.Server.Tests.Helpers;

/// <summary>
/// Drives installer-key consumption and enrollment for tests, through the real key-manager and
/// coordinator paths rather than a test-only wrapper.
/// </summary>
internal static class InstallerKeyTestEnrollment
{
  /// <summary>
  /// Consumes one install for setup and fails the test if the claim is refused.
  /// </summary>
  public static async Task ConsumeTestUse(
    IServiceProvider services,
    IAgentInstallerKeyManager keyManager,
    Guid keyId,
    Guid? deviceId = null,
    string? remoteIpAddress = null)
  {
    using var scope = services.CreateScope();
    await using var db = scope.ServiceProvider.GetRequiredService<AppDb>();

    var key = await db.AgentInstallerKeys.SingleAsync(x => x.Id == keyId, TestContext.Current.CancellationToken);
    var device = deviceId is null
      ? null
      : await db.Devices.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(x => x.Id == deviceId.Value, TestContext.Current.CancellationToken);

    var result = await keyManager.ConsumeKey(
      db,
      key,
      deviceId ?? Guid.NewGuid(),
      device?.Name,
      device?.Alias,
      remoteIpAddress,
      TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess, result.Reason);
  }

  /// <summary>
  /// Enrolls a device through the coordinator and returns the outcome for tests that assert it.
  /// </summary>
  public static async Task<HttpResult<Device>> EnrollTestDevice(
    IServiceProvider services,
    Guid tenantId,
    Guid keyId,
    string keySecret,
    Guid? deviceId = null,
    string? remoteIpAddress = null)
  {
    using var scope = services.CreateScope();
    var coordinator = scope.ServiceProvider.GetRequiredService<IAgentEnrollmentCoordinator>();
    var deviceDto = TestDeviceDtos.Create(tenantId, deviceId);

    return await coordinator.Enroll(
      keyId,
      keySecret,
      deviceDto,
      tagIds: null,
      publicKeyBase64: null,
      customerId: null,
      remoteIpAddress: remoteIpAddress is null ? null : IPAddress.Parse(remoteIpAddress),
      TestContext.Current.CancellationToken);
  }
}