using ControlR.WebRtc.Stun;

namespace ControlR.WebRtc.Ice;

// Builds the Binding request for a connectivity check, RFC 8445 section 7.2.4. The request is
// returned unsigned; StunClient adds MESSAGE-INTEGRITY and FINGERPRINT with the peer's password,
// which section 7.2.4 requires, when it sends the request.
public static class IceConnectivityCheck
{
  public static StunMessage BuildRequest(
      IceCandidatePair pair,
      ulong tieBreaker,
      bool useCandidate,
      string localUsernameFragment,
      string remoteUsernameFragment)
  {
    ArgumentNullException.ThrowIfNull(pair);
    ArgumentNullException.ThrowIfNull(localUsernameFragment);
    ArgumentNullException.ThrowIfNull(remoteUsernameFragment);
    if (useCandidate && pair.LocalRole != IceRole.Controlling)
    {
      throw new InvalidOperationException("The controlled agent must not include USE-CANDIDATE. RFC 8445 section 7.1.2.");
    }

    List<StunAttribute> attributes =
    [
      // The credential username is the peer's fragment, a colon, then the local fragment.
      // RFC 8445 section 7.2.2.
      StunAttribute.Create(StunAttributeType.Username, $"{remoteUsernameFragment}:{localUsernameFragment}"),
      StunAttribute.Create(StunAttributeType.Priority, pair.Local.ComputeCheckPriority()),
      StunAttribute.Create(
          pair.LocalRole == IceRole.Controlling ? StunAttributeType.IceControlling : StunAttributeType.IceControlled,
          tieBreaker),
    ];

    if (useCandidate)
    {
      // The attribute has no content and serves as a flag. RFC 8445 section 16.1.
      attributes.Add(StunAttribute.Create(StunAttributeType.UseCandidate, string.Empty));
    }

    return new StunMessage(StunMessageType.BindingRequest, StunMessage.GenerateTransactionId(), attributes);
  }
}
