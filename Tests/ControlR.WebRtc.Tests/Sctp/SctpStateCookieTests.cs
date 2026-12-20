using ControlR.WebRtc.Sctp;

namespace ControlR.WebRtc.Tests.Sctp;

public class SctpStateCookieTests
{
  private static readonly byte[] _secret = [1, 2, 3, 4, 5, 6, 7, 8];

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryVerify_WhenOneByteWasAltered_ReturnsFalse()
  {
    var cookie = SctpStateCookie.Create(_secret, BuildContents(createdAt: 1_000_000));
    cookie[20] ^= 0x01;

    Assert.False(SctpStateCookie.TryVerify(_secret, cookie, 1_000_500, out _, out _, out _));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryVerify_WhenTheCookieAgedPastItsLifespan_ReportsItExpiredWithItsStaleness()
  {
    // RFC 9260 section 5.1.5 step 4 answers an expired cookie with a Stale Cookie error cause.
    var cookie = SctpStateCookie.Create(_secret, BuildContents(createdAt: 1_000_000));

    Assert.True(SctpStateCookie.TryVerify(_secret, cookie, 1_000_000 + 60_000 + 250, out _, out var expired, out var staleness));
    Assert.True(expired);
    Assert.Equal(250_000u, staleness);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryVerify_WhenTheCookieWasJustCreated_ReturnsEveryFieldItCarries()
  {
    var contents = BuildContents(createdAt: 1_000_000);
    var cookie = SctpStateCookie.Create(_secret, contents);

    Assert.True(SctpStateCookie.TryVerify(_secret, cookie, 1_000_500, out var verified, out var expired, out _));
    Assert.False(expired);
    Assert.Equal(contents, verified);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TryVerify_WhenTheSecretDiffers_ReturnsFalse()
  {
    var cookie = SctpStateCookie.Create(_secret, BuildContents(createdAt: 1_000_000));

    Assert.False(SctpStateCookie.TryVerify([9, 9, 9, 9], cookie, 1_000_500, out _, out _, out _));
  }

  private static SctpCookieContents BuildContents(long createdAt)
  {
    return new SctpCookieContents(
        CreatorTag: 0xAAAAAAAA,
        CreatorInitialTsn: 1000,
        CreatorOutboundStreams: 65535,
        CreatorInboundStreams: 65535,
        CreatorReceiveWindow: 1_048_576,
        CreatorPort: 5000,
        InitiatorTag: 0xBBBBBBBB,
        InitiatorInitialTsn: 2000,
        InitiatorOutboundStreams: 65535,
        InitiatorInboundStreams: 65535,
        InitiatorReceiveWindow: 65_536,
        InitiatorPort: 5000,
        CreatedAtUnixMilliseconds: createdAt,
        LifespanMilliseconds: 60_000);
  }
}
