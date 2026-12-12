using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;
using ControlR.Libraries.Shared.Services.Encryption;

namespace ControlR.Web.Server.Services.AgentAuthentication;

/// <summary>
/// Decides whether an agent may connect, proves it holds the device's key, and settles which tenant
/// the device belongs to.
/// </summary>
public interface IAgentAuthenticationManager
{
  /// <summary>
  /// Whether this caller may handshake at all. Unknown devices need self-bootstrap, and a known
  /// device without a stored key must enroll with an installer key.
  /// </summary>
  Result CheckAdmission(Guid deviceId, Device? device);

  /// <summary>
  /// The tenant the device belongs to. A known device's tenant is immutable, so the row wins over
  /// anything the caller sent.
  /// </summary>
  Task<Result<Guid>> ResolveTenant(DeviceUpdateRequestDto agentDto, Device? device);

  /// <summary>
  /// Verifies the signature and the clock skew, returning the caller key to adopt, or null when the
  /// stored key stays.
  /// </summary>
  Result<string?> VerifySignature(SignedDto<DeviceUpdateRequestDto> signedDto, Device? device);
}

public class AgentAuthenticationManager(
  AppDb appDb,
  IOptions<AppOptions> appOptions,
  IOptions<DeveloperOptions> developerOptions,
  IEd25519KeyProvider keyProvider,
  ILogger<AgentAuthenticationManager> logger) : IAgentAuthenticationManager
{
  private readonly AppDb _appDb = appDb;
  private readonly IOptions<AppOptions> _appOptions = appOptions;
  private readonly IOptions<DeveloperOptions> _developerOptions = developerOptions;
  private readonly IEd25519KeyProvider _keyProvider = keyProvider;
  private readonly ILogger<AgentAuthenticationManager> _logger = logger;

  public Result CheckAdmission(Guid deviceId, Device? device)
  {
    if (device is null && !_developerOptions.Value.AllowAgentsToSelfBootstrap)
    {
      _logger.LogWarning(
        "Rejecting update from unknown device {DeviceId}. Self-bootstrap is disabled.",
        deviceId);
      return Result.Fail("Unknown device.");
    }

    if (device is not null && string.IsNullOrEmpty(device.PublicKey))
    {
      _logger.LogWarning(
        "Rejecting update from keyless device {DeviceId}. The device must be enrolled with an installer key.",
        deviceId);
      return Result.Fail("Device requires enrollment.");
    }

    return Result.Ok();
  }

  public async Task<Result<Guid>> ResolveTenant(DeviceUpdateRequestDto agentDto, Device? device)
  {
    if (device is not null && device.TenantId != Guid.Empty)
    {
      return Result.Ok(device.TenantId);
    }

    var tenantId = agentDto.TenantId;

    // Developer-only self-bootstrap. Take the tenant from the server, never the caller, and require
    // exactly one tenant. Multi-tenant servers must use installer keys.
    if (_developerOptions.Value.AllowAgentsToSelfBootstrap)
    {
      var tenants = await _appDb.Tenants
        .OrderByDescending(x => x.CreatedAt)
        .Take(2)
        .ToListAsync();

      if (tenants.Count == 0)
      {
        return Result.Fail<Guid>("No tenants found.");
      }

      if (tenants.Count > 1)
      {
        return Result.Fail<Guid>(
          "Self-bootstrap is only allowed on single-tenant servers. Use an installer key instead.");
      }

      tenantId = tenants[0].Id;
    }

    if (tenantId == Guid.Empty)
    {
      return Result.Fail<Guid>("Invalid tenant ID.");
    }

    // Only a device being created, or one whose tenant is not assigned yet, needs this check. For
    // every other device the tenant came from the row itself.
    if (device is null || device.TenantId == Guid.Empty)
    {
      if (!await _appDb.Tenants.AnyAsync(x => x.Id == tenantId))
      {
        return Result.Fail<Guid>("Invalid tenant ID.");
      }
    }

    return Result.Ok(tenantId);
  }

  public Result<string?> VerifySignature(SignedDto<DeviceUpdateRequestDto> signedDto, Device? device)
  {
    var agentDto = signedDto.Dto;
    var storedPublicKey = device?.PublicKey;
    var publicKeyBase64 = !string.IsNullOrEmpty(storedPublicKey)
      ? storedPublicKey
      : signedDto.PublicKey;

    var keyValidationResult = _keyProvider.ValidatePublicKeyBase64(publicKeyBase64);
    if (!keyValidationResult.IsSuccess)
    {
      _logger.LogWarning(
        "Public key validation failed for device {DeviceId}: {Reason}",
        agentDto.Id,
        keyValidationResult.Reason);
      return Result.Fail<string?>(keyValidationResult.Reason);
    }

    var verified = _keyProvider.Verify(signedDto, keyValidationResult.Value);
    var keyToAdopt = verified && device is null ? publicKeyBase64 : null;

    // A dev machine can lose its persisted private key while its device row survives, leaving a known
    // id signing with a new key. Self-bootstrap already trusts unknown callers, so under the same flag
    // accept a caller key that verifies and replace the stored one.
    if (!verified &&
      _developerOptions.Value.AllowAgentsToSelfBootstrap &&
      device is not null &&
      !string.IsNullOrEmpty(signedDto.PublicKey))
    {
      var callerKeyResult = _keyProvider.ValidatePublicKeyBase64(signedDto.PublicKey);
      if (callerKeyResult.IsSuccess && _keyProvider.Verify(signedDto, callerKeyResult.Value))
      {
        verified = true;
        keyToAdopt = signedDto.PublicKey;

        _logger.LogWarning(
          "Re-adopting the caller-supplied key for device {DeviceId}. The stored key did not verify " +
          "and self-bootstrap is enabled.",
          agentDto.Id);
      }
    }

    if (!verified)
    {
      _logger.LogWarning(
        "Signature verification failed. Device Id: {DeviceId}. Device Name: {DeviceName}",
        agentDto.Id,
        agentDto.Name);
      return Result.Fail<string?>("Signature verification failed.");
    }

    // Disabled when AgentClockSkewTolerance is null.
    var clockSkew = _appOptions.Value.AgentClockSkewTolerance;
    if (clockSkew.HasValue && !_keyProvider.VerifyTimestamp(signedDto, clockSkew.Value))
    {
      _logger.LogWarning(
        "Timestamp expired for device {DeviceId}. " +
        "Are system clocks synchronized on both the server and the device?",
        agentDto.Id);
      return Result.Fail<string?>("Timestamp expired.");
    }

    return Result.Ok(keyToAdopt);
  }
}
