using ControlR.Libraries.Api.Contracts.Constants;
using ControlR.Libraries.Shared.Logging;
using ControlR.Libraries.Shared.Services.Encryption;

namespace ControlR.Agent.Common.Services;

/// <summary>
///   Owns proving who this agent is. Everything that needs the keypair lives here, which is what lets
///   a heartbeat go unsigned.
/// </summary>
internal interface IAgentAuthenticator
{
  /// <summary>
  ///   Proves this agent holds the device's private key and reports the full device state. Failures are
  ///   logged here; the return value reports whether the handshake succeeded so a caller can back off.
  /// </summary>
  Task<bool> Authenticate(CancellationToken cancellationToken = default);

  /// <summary>
  ///   Reports telemetry for the current connection. Cheap enough to run on the heartbeat timer.
  /// </summary>
  Task SendHeartbeat(CancellationToken cancellationToken = default, bool force = false);
}

internal class AgentAuthenticator(
  IHubConnection<IAgentHub> hubConnection,
  IDeviceInfoProvider deviceDataGenerator,
  IOptionsAccessor optionsAccessor,
  IEd25519KeyProvider keyProvider,
  TimeProvider timeProvider,
  ILogger<AgentAuthenticator> logger) : IAgentAuthenticator
{

  // A stuck handshake must not wedge the beat loop forever, so the gate wait is time-bounded.
  private static readonly TimeSpan _gateTimeout = TimeSpan.FromSeconds(60);

  // A failed recovery handshake backs off briefly so a permanent refusal (clock skew, enrollment)
  // cannot re-run a full handshake on every fast debug tick, while a transient failure only suppresses
  // retries for this short window instead of a long one. A successful handshake clears it.
  private static readonly TimeSpan _reauthBackoff = TimeSpan.FromSeconds(30);

  // Authenticate is reachable from connect, reconnect, the beat refusal path, and viewer refresh at
  // once. Without a gate, two overlapping calls while the key is empty each generate a different
  // keypair and overwrite the settings file, leaving the row and the stored key disagreeing.
  private readonly SemaphoreSlim _authenticateGate = new(1, 1);
  private readonly IDeviceInfoProvider _deviceDataGenerator = deviceDataGenerator;
  private readonly IHubConnection<IAgentHub> _hubConnection = hubConnection;
  private readonly IEd25519KeyProvider _keyProvider = keyProvider;
  private readonly ILogger<AgentAuthenticator> _logger = logger;
  private readonly IOptionsAccessor _optionsAccessor = optionsAccessor;
  private readonly object _reauthLock = new();
  private readonly TimeProvider _timeProvider = timeProvider;

  private DateTimeOffset _nextReauthAt = DateTimeOffset.MinValue;

  // The hub proxy takes no token, so a canceled await abandons a call that is still running.
  // Track it to keep the gate held until that call settles.
  private Task? _pendingHandshake;

  public async Task<bool> Authenticate(CancellationToken cancellationToken = default)
  {
    // WaitAsync returns false on timeout without taking a permit; running the core anyway would
    // defeat the gate and the finally would over-release the semaphore.
    if (!await _authenticateGate.WaitAsync(_gateTimeout, cancellationToken))
    {
      _logger.LogWarning("Timed out waiting for the authentication gate; skipping this handshake.");
      return false;
    }

    try
    {
      return await AuthenticateCore(cancellationToken);
    }
    finally
    {
      // A canceled await leaves the hub call in flight. Hold the gate until it settles so a
      // reconnect cannot start an overlapping handshake.
      if (_pendingHandshake is { IsCompleted: false } pending)
      {
        _ = pending.ContinueWith(t =>
        {
          _ = t.Exception;
          _authenticateGate.Release();
        }, TaskScheduler.Default);
      }
      else
      {
        _authenticateGate.Release();
      }
    }
  }

  public async Task SendHeartbeat(CancellationToken cancellationToken = default, bool force = false)
  {
    try
    {
      using var _ = _logger.BeginMemberScope();
      cancellationToken.ThrowIfCancellationRequested();

      if (!_hubConnection.IsConnected)
      {
        _logger.LogWarning("Not connected to the hub when trying to send a device heartbeat.");
        return;
      }

      var device = await _deviceDataGenerator.GetDeviceInfo();

      // The hub proxy takes no token, so the bound is applied to the await, as in AuthenticateCore.
      var beatResult = await _hubConnection.Server
        .SendDeviceHeartbeat(device with { Force = force })
        .WaitAsync(cancellationToken);

      if (!beatResult.IsSuccess)
      {
        _logger.LogWarning("Heartbeat rejected ({Reason}).", beatResult.Reason);

        // A refused beat means this connection has no identity, which happens after a server restart the
        // client has not noticed, or the beat names a different device than the connection authenticated
        // as, which happens after the handshake assigns a new device id. Re-handshaking fixes both, and the
        // next beat lands instead of this device going stale until its next scheduled one.
        //
        // A full server queue is the third refusal, and the one a handshake cannot clear. It must not reach
        // Authenticate, which costs a device enumeration, a signature, and a full signed row write plus
        // a viewer broadcast on every refused beat. That is the load this split exists to remove, and it
        // would fire exactly when the server is already behind.
        bool due;
        lock (_reauthLock)
        {
          due = _timeProvider.GetUtcNow() >= _nextReauthAt;
        }

        if (ShouldRehandshake(beatResult) && due)
        {
          _logger.LogInformation("Re-authenticating before the next beat.");
          var recovered = await Authenticate(cancellationToken);

          // Only a failed recovery arms the backoff; a success already cleared it, so a later identity
          // loss is answered immediately and a transient failure is not suppressed for a long window.
          if (!recovered)
          {
            lock (_reauthLock)
            {
              _nextReauthAt = _timeProvider.GetUtcNow().Add(_reauthBackoff);
            }
          }
        }
      }
    }
    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
    {
      // Shutdown; let it propagate to the timer rather than logging it as an error.
      throw;
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while sending device heartbeat.");
    }
  }

  // Prefer the machine-readable code so recovery does not depend on the human-readable sentence, which
  // can be reworded between independently-upgraded agents and servers. A server that predates the codes
  // sends Unknown, so fall back to the stable reason text for that case.
  private static bool ShouldRehandshake(HubResult result)
  {
    if (result.FailureCode != OperationFailureCode.Unknown)
    {
      return result.FailureCode
        is OperationFailureCode.HeartbeatNotAuthenticated
        or OperationFailureCode.HeartbeatDeviceMismatch;
    }

    return result.Reason
      is AgentHubRejectionReasons.NotAuthenticated
      or AgentHubRejectionReasons.DeviceMismatch;
  }

  private async Task<bool> AuthenticateCore(CancellationToken cancellationToken)
  {
    try
    {
      using var _ = _logger.BeginMemberScope();
      cancellationToken.ThrowIfCancellationRequested();

      if (!_hubConnection.IsConnected)
      {
        _logger.LogWarning("Not connected to the hub when trying to authenticate the agent.");
        return false;
      }

      var device = await _deviceDataGenerator.GetDeviceInfo();

      var privateKeyBase64 = _optionsAccessor.PrivateKey;
      string? publicKeyBase64;

      if (string.IsNullOrWhiteSpace(privateKeyBase64))
      {
        _logger.LogInformationDeduped("No private key found. Generating new Ed25519 keypair for identity bootstrapping.");
        var keyPair = _keyProvider.GenerateKeyPair();
        privateKeyBase64 = Convert.ToBase64String(keyPair.PrivateKey);
        publicKeyBase64 = Convert.ToBase64String(keyPair.PublicKey);

        await _optionsAccessor.UpdatePrivateKey(privateKeyBase64);

        _logger.LogInformationDeduped("New keypair generated and saved.");
      }
      else
      {
        _logger.LogDebugDeduped("Private key found. Using existing key for authentication.");
        publicKeyBase64 = _keyProvider.DerivePublicKeyBase64(privateKeyBase64);
      }

      var privateKey = Convert.FromBase64String(privateKeyBase64);
      var signedDto = _keyProvider.Sign(device, privateKey, publicKeyBase64);
      var handshake = _hubConnection.Server.AuthenticateAgent(signedDto);
      _pendingHandshake = handshake;
      // The hub proxy has no token parameter, so the bound is applied to the await. Without it a
      // shutdown arriving mid-handshake waits on the transport instead of the caller's token.
      var authResult = await handshake.WaitAsync(cancellationToken);

      if (!authResult.IsSuccess)
      {
        _logger.LogResult(authResult);
        return false;
      }

      // A successful handshake clears any refusal backoff, so a later identity loss is answered
      // immediately instead of being suppressed by a window set before this success.
      lock (_reauthLock)
      {
        _nextReauthAt = DateTimeOffset.MinValue;
      }

      if (authResult.Value.Id != device.Id)
      {
        _logger.LogInformation("Device ID changed. Updating appsettings.");
        await _optionsAccessor.UpdateId(authResult.Value.Id);
      }

      return true;
    }
    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
    {
      // Shutdown asked us to stop; let it propagate rather than logging it as an error.
      throw;
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "Error while authenticating the agent.");
      return false;
    }
  }
}
