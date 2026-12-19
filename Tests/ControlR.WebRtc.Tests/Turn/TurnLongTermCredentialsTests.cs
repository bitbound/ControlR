using ControlR.WebRtc.Turn;

namespace ControlR.WebRtc.Tests.Turn;

public class TurnLongTermCredentialsTests
{
  // The vectors come from an independent HMAC-SHA1 implementation, not from this code.
  private const long FixedNowUnix = 1_797_638_400;
  private static readonly DateTimeOffset _fixedNow = new(2026, 12, 19, 0, 0, 0, TimeSpan.Zero);

  [Fact]
  public void Generate_WhenNoUsernameIsGiven_MintsTheExpiryAlone()
  {
    var credentials = TurnLongTermCredentials.Generate("qwerty", now: _fixedNow);

    Assert.Equal($"{FixedNowUnix + 1800}", credentials.Username);
    Assert.Equal("EQTxAPsSlcaO+lSsQYXD0aYHm8o=", credentials.Password);
  }

  [Fact]
  public void Generate_WhenTheClockIsFixed_MatchesTheReferenceVector()
  {
    var credentials = TurnLongTermCredentials.Generate("secret", "alice", now: _fixedNow);

    Assert.Equal($"{FixedNowUnix + 1800}:alice", credentials.Username);
    Assert.Equal("oP5OVmGUNaHuZ95GkjYa3HQPHlU=", credentials.Password);
  }

  [Fact]
  public void Generate_WhenTheLifetimeIsGiven_ExpiresThatFarOut()
  {
    var credentials = TurnLongTermCredentials.Generate("secret", lifetime: TimeSpan.FromHours(1), now: _fixedNow);

    Assert.Equal($"{FixedNowUnix + 3600}", credentials.Username);
  }

  [Theory]
  [InlineData(0.0)]
  [InlineData(-1.0)]
  [InlineData(3651 * 86400.0)]
  public void Generate_WhenTheLifetimeIsOutOfRange_Throws(double lifetimeSeconds)
  {
    Assert.Throws<ArgumentOutOfRangeException>(
        () => TurnLongTermCredentials.Generate("secret", lifetime: TimeSpan.FromSeconds(lifetimeSeconds)));
  }

  [Theory]
  [InlineData("")]
  [InlineData("   ")]
  public void Generate_WhenTheSecretIsBlank_Throws(string secret)
  {
    Assert.Throws<ArgumentException>(() => TurnLongTermCredentials.Generate(secret));
  }

  [Fact]
  public void Generate_WhenTheSecretIsNull_Throws()
  {
    Assert.Throws<ArgumentNullException>(() => TurnLongTermCredentials.Generate(null!));
  }

  [Fact]
  public void ToString_NeverCarriesThePassword()
  {
    var credentials = TurnLongTermCredentials.Generate("secret", "alice", now: _fixedNow);

    Assert.DoesNotContain(credentials.Password, credentials.ToString());
  }
}
