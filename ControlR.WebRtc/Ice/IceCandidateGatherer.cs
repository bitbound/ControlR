using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using ControlR.WebRtc.Stun;
using ControlR.WebRtc.Turn;

namespace ControlR.WebRtc.Ice;

// Gathers the host candidates of RFC 8445 section 5.1.1.1, the server-reflexive candidates of
// section 5.1.1.2, and the relayed candidates of the same section through TURN. Link-local
// addresses are never gathered and loopback is opt-in because neither is reachable by a remote
// peer in the deployments this stack serves.
public static class IceCandidateGatherer
{
  // RFC 8445 section 5.1.2.1 requires the local preference to be unique among same-type
  // candidates of one component, so host, server-reflexive, and relayed candidates take
  // descending values from this top of the allowed range.
  public const ushort DefaultLocalPreference = 65535;

  // Binds one socket per usable unicast address so each candidate has the dedicated socket the
  // RFC 8445 checks expect.
  public static IReadOnlyList<GatheredHostCandidate> GatherHostCandidates(bool includeLoopback = false)
  {
    var gathered = new List<GatheredHostCandidate>();
    var localPreference = DefaultLocalPreference;
    try
    {
      foreach (var networkInterface in NetworkInterface.GetAllNetworkInterfaces())
      {
        if (networkInterface.OperationalStatus != OperationalStatus.Up)
        {
          continue;
        }

        if (!includeLoopback && networkInterface.NetworkInterfaceType == NetworkInterfaceType.Loopback)
        {
          continue;
        }

        foreach (var unicast in networkInterface.GetIPProperties().UnicastAddresses)
        {
          if (!IsGatherableAddress(unicast.Address, includeLoopback))
          {
            continue;
          }

          IceUdpTransport transport;
          try
          {
            transport = new IceUdpTransport(new IPEndPoint(unicast.Address, 0));
            transport.Start();
          }
          catch (SocketException)
          {
            // The address went away between enumeration and bind. One bad address must not
            // abort the gather, and a failed bind leaves no bound socket to release.
            continue;
          }

          var candidate = new IceCandidate
          {
            Foundation = IceCandidate.ComputeFoundation(IceCandidateType.Host, transport.LocalEndPoint.Address, null),
            Priority = IceCandidate.ComputePriority(IceCandidateType.Host, localPreference, 1),
            Address = transport.LocalEndPoint.Address,
            Port = transport.LocalEndPoint.Port,
            Type = IceCandidateType.Host,
          };
          gathered.Add(new GatheredHostCandidate(transport, candidate));
          localPreference--;
        }
      }

      return gathered;
    }
    catch
    {
      // A failure after the first bind would otherwise discard the list with every bound socket
      // and its receive loop still running, and the caller never receives the partial list.
      foreach (var host in gathered)
      {
        host.Transport.DisposeAsync().AsTask().GetAwaiter().GetResult();
      }

      throw;
    }
  }

  // Allocates on the TURN server from the host candidate's address and turns the relayed
  // transport address into a relay candidate. Null means the server gave no usable allocation,
  // which is a gathering miss rather than a failure.
  public static async Task<GatheredRelayedCandidate?> GatherRelayedAsync(GatheredHostCandidate host, TurnServer server, CancellationToken cancellationToken, ushort localPreference = DefaultLocalPreference)
  {
    ArgumentNullException.ThrowIfNull(host);
    ArgumentNullException.ThrowIfNull(server);
    var allocation = new TurnAllocation(server, host.Transport.LocalEndPoint.Address);
    GatheredRelayedCandidate relayed;
    try
    {
      await allocation.AllocateAsync(cancellationToken).ConfigureAwait(false);
      var relayedEndPoint = allocation.RelayedEndPoint ?? throw new InvalidOperationException("A completed allocation has a relayed address.");
      // RFC 8445 section 3 gives a relayed candidate the mapped address of the Allocate response
      // as its related address.
      var mappedEndPoint = allocation.MappedEndPoint ?? host.Transport.LocalEndPoint;
      relayed = new GatheredRelayedCandidate(
          allocation,
          new IceCandidate
          {
            Foundation = IceCandidate.ComputeFoundation(IceCandidateType.Relay, relayedEndPoint.Address, server.EndPoint.Address),
            Priority = IceCandidate.ComputePriority(IceCandidateType.Relay, localPreference, 1),
            Address = relayedEndPoint.Address,
            Port = relayedEndPoint.Port,
            Type = IceCandidateType.Relay,
            RelatedAddress = mappedEndPoint.Address,
            RelatedPort = mappedEndPoint.Port,
          });
    }
    catch (Exception exception) when (exception is TurnException or OperationCanceledException or SocketException)
    {
      await allocation.DisposeAsync().ConfigureAwait(false);
      return null;
    }
    catch
    {
      // An unexpected failure is not a gathering miss, but it must not orphan the bound
      // allocation and its receive loop either, so it is released before it propagates.
      await allocation.DisposeAsync().ConfigureAwait(false);
      throw;
    }

    return relayed;
  }

  // Sends one Binding request from the host candidate's socket and turns the mapped address of
  // the response into the srflx candidate whose base is that socket. Null means the server gave
  // no usable answer, which is a gathering miss rather than a failure.
  public static async Task<IceCandidate?> GatherServerReflexiveAsync(GatheredHostCandidate host, IPEndPoint stunServer, CancellationToken cancellationToken, ushort localPreference = DefaultLocalPreference)
  {
    ArgumentNullException.ThrowIfNull(host);
    ArgumentNullException.ThrowIfNull(stunServer);
    var request = new StunMessage(StunMessageType.BindingRequest, StunMessage.GenerateTransactionId(), []);
    StunMessage? response;
    try
    {
      response = await host.Transport.SendRequestAsync(request, null, stunServer, cancellationToken).ConfigureAwait(false);
    }
    catch (Exception exception) when (exception is OperationCanceledException or SocketException)
    {
      // A silent or unreachable server is a gathering miss, not a failure, so the caller keeps
      // the host candidates it already has.
      return null;
    }

    if (response is null || !response.IsSuccessResponse || !TryGetMappedAddress(response, out var mapped))
    {
      return null;
    }

    var baseEndpoint = host.Candidate.EndPoint;
    return new IceCandidate
    {
      Foundation = IceCandidate.ComputeFoundation(IceCandidateType.ServerReflexive, baseEndpoint.Address, stunServer.Address),
      Priority = IceCandidate.ComputePriority(IceCandidateType.ServerReflexive, localPreference, 1),
      Address = mapped.Address,
      Port = mapped.Port,
      Type = IceCandidateType.ServerReflexive,
      RelatedAddress = baseEndpoint.Address,
      RelatedPort = baseEndpoint.Port,
    };
  }

  internal static bool IsGatherableAddress(IPAddress address, bool includeLoopback)
  {
    if (address.AddressFamily is not (AddressFamily.InterNetwork or AddressFamily.InterNetworkV6))
    {
      return false;
    }

    // RFC 8445 section 5.1.1.1: link-local and the deprecated IPv6 site-local range MUST NOT
    // be gathered.
    if (address.IsIPv6LinkLocal || address.IsIPv6SiteLocal)
    {
      return false;
    }

    if (address.AddressFamily == AddressFamily.InterNetwork)
    {
      var bytes = address.GetAddressBytes();

      // 169.254.0.0/16 is the IPv4 link-local range of RFC 3927.
      if (bytes[0] == 169 && bytes[1] == 254)
      {
        return false;
      }
    }
    else if (address.IsIPv4MappedToIPv6 || (!IPAddress.IsLoopback(address) && IsDeprecatedIpv4CompatibleAddress(address)))
    {
      // RFC 8445 section 5.1.1.1: IPv4-mapped addresses SHOULD NOT be gathered on a stack that
      // also supports IPv4, which this one always does, and the RFC 4291 IPv4-compatible form
      // MUST NOT be gathered. ::1 sits inside ::/96 but is the loopback address rather than an
      // IPv4-compatible one, so it stays exempt and the opt-in return below can still gather it.
      return false;
    }

    return includeLoopback || !IPAddress.IsLoopback(address);
  }

  // The deprecated RFC 4291 form is twelve zero bytes followed by an IPv4 address.
  private static bool IsDeprecatedIpv4CompatibleAddress(IPAddress address)
  {
    var bytes = address.GetAddressBytes();
    for (var i = 0; i < 12; i++)
    {
      if (bytes[i] != 0)
      {
        return false;
      }
    }

    return true;
  }

  private static bool TryGetMappedAddress(StunMessage response, [NotNullWhen(true)] out IPEndPoint? mapped)
  {
    // RFC 8489 section 14.2 prefers XOR-MAPPED-ADDRESS; servers predating it answer with
    // MAPPED-ADDRESS, which pion-stun also accepts.
    if (response.TryGetEndpoint(StunAttributeType.XorMappedAddress, out mapped) && mapped is not null)
    {
      return true;
    }

    return response.TryGetEndpoint(StunAttributeType.MappedAddress, out mapped) && mapped is not null;
  }
}
