using ControlR.WebRtc.Stun;

namespace ControlR.WebRtc.Tests.Stun;

public class StunCredentialTests
{
  [OptInFact("ControlR_RunWebRtcTests")]
  public void LongTerm_MatchesTheRfc8489Section102WorkedExample()
  {
    var credential = StunCredential.LongTerm("user", "realm", "pass");

    Assert.Equal("8493fbc53ba582fb4c044c456bdc40eb", Convert.ToHexStringLower(credential.Key.Span));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void LongTerm_WhenTheValuesAreQuotedAndNullPadded_StripsBothBeforeHashing()
  {
    // RFC 8489 section 10.2 hashes the username, the realm, and the password with any quotes
    // and trailing nulls removed.
    var credential = StunCredential.LongTerm("\"user\"", "\"realm\"", "pass\0\0");

    Assert.Equal("8493fbc53ba582fb4c044c456bdc40eb", Convert.ToHexStringLower(credential.Key.Span));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void ShortTerm_UsesTheUtf8BytesOfThePassword()
  {
    var credential = StunCredential.ShortTerm("VOkJxbRl1RmTxUk/WvJxBt");

    Assert.Equal("VOkJxbRl1RmTxUk/WvJxBt", System.Text.Encoding.UTF8.GetString(credential.Key.Span));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void WriteSigned_WithALongTermCredential_ValidatesOnParseWithTheSameCredential()
  {
    // RFC 8489 section 9.2.5: a response to an authenticated request carries an integrity the
    // client validates with the key it signed the request with.
    var credential = StunCredential.LongTerm("user", "realm", "pass");
    var request = new StunMessage(StunMessageType.AllocateRequest, new byte[12], [StunAttribute.RequestedTransport()]);

    var datagram = request.WriteSigned(credential, StunIntegrityAlgorithm.Sha1AndSha256);

    Assert.True(StunMessage.TryParse(datagram, credential, true, out var parsed, out var error), error);
    Assert.False(StunMessage.TryParse(datagram, StunCredential.LongTerm("user", "realm", "wrong"), true, out _, out _));
  }
}
