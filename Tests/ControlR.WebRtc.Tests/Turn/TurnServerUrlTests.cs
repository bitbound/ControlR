using ControlR.WebRtc.Turn;

namespace ControlR.WebRtc.Tests.Turn;

public class TurnServerUrlTests
{
  [OptInTheory("ControlR_RunWebRtcTests")]
  [InlineData("turn:192.0.2.1", "192.0.2.1", TurnServerUrl.DefaultPort, false, false)]
  [InlineData("turn:192.0.2.1:3478", "192.0.2.1", 3478, false, false)]
  [InlineData("turn:turn.example.com:3478?transport=udp", "turn.example.com", 3478, false, false)]
  [InlineData("turn:turn.example.com:3478?transport=tcp", "turn.example.com", 3478, false, true)]
  [InlineData("turns:turn.example.com", "turn.example.com", TurnServerUrl.DefaultTlsPort, true, true)]
  [InlineData("turns:turn.example.com:5349?transport=tcp", "turn.example.com", 5349, true, true)]
  [InlineData("turn:[2001:db8::1]", "2001:db8::1", TurnServerUrl.DefaultPort, false, false)]
  [InlineData("turn:[2001:db8::1]:3479?transport=udp", "2001:db8::1", 3479, false, false)]
  public void TryParse_AcceptsTheRfc7064AndRfc7065Shapes(
      string url, string host, int port, bool usesTls, bool usesTcp)
  {
    Assert.True(TurnServerUrl.TryParse(url, out var parsed));
    Assert.NotNull(parsed);
    Assert.Equal(host, parsed.Host);
    Assert.Equal(port, parsed.Port);
    Assert.Equal(usesTls, parsed.UsesTls);
    Assert.Equal(usesTcp, parsed.UsesTcp);
  }

  [OptInTheory("ControlR_RunWebRtcTests")]
  [InlineData(null)]
  [InlineData("")]
  [InlineData("stun:192.0.2.1")]
  [InlineData("turn:")]
  [InlineData("turn:?transport=udp")]
  [InlineData("192.0.2.1:3478")]
  [InlineData("turn::3478")]
  [InlineData("turn:user@192.0.2.1")]
  [InlineData("turn:192.0.2.1:0")]
  [InlineData("turn:192.0.2.1:65536")]
  [InlineData("turn:192.0.2.1:347a")]
  [InlineData("turn:192.0.2.1:3478:9")]
  [InlineData("turn:192.0.2.1?transport=sctp")]
  [InlineData("turn:192.0.2.1?transport=")]
  [InlineData("turn:192.0.2.1?transport=tcp&transport=tcp")]
  [InlineData("turn:192.0.2.1?realm=x")]
  [InlineData("turn:192.0.2.1/path")]
  [InlineData("turn://192.0.2.1")]
  [InlineData("turn:192.0.2.1#frag")]
  [InlineData("turn:192.0.2.1 ")]
  [InlineData("turn:192.0.2\t.1")]
  [InlineData("turns:192.0.2.1?transport=udp")]
  [InlineData("turn:2001:db8::1")]
  [InlineData("turn:[2001:db8::1") ]
  [InlineData("turn:[2001:db8::1]x")]
  public void TryParse_RejectsAnythingOutsideTheGrammar(string? url)
  {
    Assert.False(TurnServerUrl.TryParse(url, out var parsed));
    Assert.Null(parsed);
  }
}
