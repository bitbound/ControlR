namespace ControlR.WebRtc.Stun;

public enum StunIntegrityAlgorithm
{
  Sha1,
  Sha256,

  // The RFC 8489 section 9.1.2 request form when no external mechanism has narrowed the
  // algorithm: MESSAGE-INTEGRITY followed by MESSAGE-INTEGRITY-SHA256.
  Sha1AndSha256,
}
