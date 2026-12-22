using System.Net;

namespace ControlR.WebRtc.Ice;

// A local candidate paired with a remote candidate for one component, RFC 8445 section 6.1.2.2.
// Equality follows the section 6.1.2.4 redundancy rule: the same local base and the same remote
// transport address. The pair keeps the original reflexive local candidate rather than its base,
// so the section 7.3.1.4 lookup that builds a pair from received transport addresses still
// matches a checklist pair whose local candidate is reflexive.
public sealed class IceCandidatePair : IEquatable<IceCandidatePair>
{
  public IceCandidatePair(IceCandidate local, IceCandidate remote, IceRole localRole)
  {
    ArgumentNullException.ThrowIfNull(local);
    ArgumentNullException.ThrowIfNull(remote);
    if (local.ComponentId != remote.ComponentId)
    {
      throw new ArgumentException("A pair covers one component, so both candidates need the same component id. RFC 8445 section 6.1.2.2.", nameof(remote));
    }

    if (local.Address.AddressFamily != remote.Address.AddressFamily)
    {
      throw new ArgumentException("Pairs are formed only between candidates of the same IP address family. RFC 8445 section 6.1.2.2.", nameof(remote));
    }

    Local = local;
    Remote = remote;
    LocalRole = localRole;
    var (controlling, controlled) = localRole == IceRole.Controlling
        ? (local.Priority, remote.Priority)
        : (remote.Priority, local.Priority);
    Priority = ComputePriority(controlling, controlled);
    Foundation = $"{local.Foundation}|{remote.Foundation}";
  }

  // RFC 8445 section 7.2.4: the check is sent from the base associated with the local candidate,
  // and section 3 makes a relayed candidate its own base.
  public IPEndPoint BaseEndPoint => Local.Type is IceCandidateType.Host or IceCandidateType.Relay
      ? Local.EndPoint
      : Local.RelatedEndPoint ?? throw new InvalidOperationException("A reflexive candidate needs raddr and rport to have a base.");
  public string Foundation { get; }
  public IceCandidate Local { get; }
  public IceRole LocalRole { get; }
  public bool Nominated { get; set; }
  public ulong Priority { get; }
  public IceCandidate Remote { get; }
  public IceCandidatePairState State { get; set; } = IceCandidatePairState.Frozen;

  // RFC 8445 section 6.1.2.3 with G the priority of the candidate provided by the controlling
  // agent and D the priority of the candidate provided by the controlled agent:
  // pair priority = 2^32*MIN(G,D) + 2*MAX(G,D) + (G>D?1:0).
  public static ulong ComputePriority(uint controllingPriority, uint controlledPriority)
  {
    var g = controllingPriority;
    var d = controlledPriority;
    return ((ulong)Math.Min(g, d) << 32) + (2UL * Math.Max(g, d)) + (g > d ? 1UL : 0UL);
  }

  public bool Equals(IceCandidatePair? other)
  {
    return other is not null
        && BaseEndPoint.Equals(other.BaseEndPoint)
        && Remote.EndPoint.Equals(other.Remote.EndPoint)
        && Local.ComponentId == other.Local.ComponentId;
  }

  public override bool Equals(object? obj)
  {
    return Equals(obj as IceCandidatePair);
  }

  public override int GetHashCode()
  {
    return HashCode.Combine(BaseEndPoint, Remote.EndPoint, Local.ComponentId);
  }
}
