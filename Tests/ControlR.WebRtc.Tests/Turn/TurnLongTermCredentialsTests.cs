using ControlR.WebRtc.Turn;

namespace ControlR.WebRtc.Tests.Turn;

public class TurnLongTermCredentialsTests
{
  // The vectors come from an independent HMAC-SHA1 implementation, not from this code.
  private const long FixedNowUnix = 1_797_638_400;
  private static readonly DateTimeOffset _fixedNow = new(2026, 12, 19, 0, 0, 0, TimeSpan.Zero);

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Generate_WhenNoUsernameIsGiven_MintsTheExpiryAlone()
  {
    var credentials = TurnLongTermCredentials.Generate("qwerty", now: _fixedNow);

    Assert.Equal($"{FixedNowUnix + 1800}", credentials.Username);
    Assert.Equal("EQTxAPsSlcaO+lSsQYXD0aYHm8o=", credentials.Password);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Generate_WhenTheClockIsFixed_MatchesTheReferenceVector()
  {
    var credentials = TurnLongTermCredentials.Generate("secret", "alice", now: _fixedNow);

    Assert.Equal($"{FixedNowUnix + 1800}:alice", credentials.Username);
    Assert.Equal("oP5OVmGUNaHuZ95GkjYa3HQPHlU=", credentials.Password);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Generate_WhenTheInputsAreNotAscii_HashesTheUtf8Bytes()
  {
    var credentials = TurnLongTermCredentials.Generate("sécr3t", "aliçe", now: _fixedNow);

    Assert.Equal($"{FixedNowUnix + 1800}:aliçe", credentials.Username);
    Assert.Equal("mT78JejFxNWxh/nNweQTxUdoSE0=", credentials.Password);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Generate_WhenTheLifetimeExceedsTheCeiling_Throws()
  {
    Assert.Throws<ArgumentOutOfRangeException>(
        () => TurnLongTermCredentials.Generate("secret", lifetime: TurnLongTermCredentials.MaxLifetime + TimeSpan.FromSeconds(1)));
  }

  [OptInTheory("ControlR_RunWebRtcTests")]
  [InlineData(0.0)]
  [InlineData(-1.0)]
  [InlineData(0.5)]
  public void Generate_WhenTheLifetimeIsBelowTheFloor_Throws(double lifetimeSeconds)
  {
    Assert.Throws<ArgumentOutOfRangeException>(
        () => TurnLongTermCredentials.Generate("secret", lifetime: TimeSpan.FromSeconds(lifetimeSeconds)));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Generate_WhenTheLifetimeIsGiven_ExpiresThatFarOut()
  {
    var credentials = TurnLongTermCredentials.Generate("secret", lifetime: TimeSpan.FromHours(1), now: _fixedNow);

    Assert.Equal($"{FixedNowUnix + 3600}", credentials.Username);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Generate_WhenTheLifetimeIsTheCeiling_Mints()
  {
    var credentials = TurnLongTermCredentials.Generate("secret", lifetime: TurnLongTermCredentials.MaxLifetime, now: _fixedNow);

    Assert.Equal($"{FixedNowUnix + 86400}", credentials.Username);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Generate_WhenTheLifetimeIsTheFloor_Mints()
  {
    var credentials = TurnLongTermCredentials.Generate("secret", lifetime: TurnLongTermCredentials.MinLifetime, now: _fixedNow);

    Assert.Equal($"{FixedNowUnix + 1}", credentials.Username);
  }

  [OptInTheory("ControlR_RunWebRtcTests")]
  [InlineData("")]
  [InlineData("   ")]
  public void Generate_WhenTheSecretIsBlank_Throws(string secret)
  {
    Assert.Throws<ArgumentException>(() => TurnLongTermCredentials.Generate(secret));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void Generate_WhenTheSecretIsNull_Throws()
  {
    Assert.Throws<ArgumentNullException>(() => TurnLongTermCredentials.Generate(null!));
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void ToString_NeverCarriesThePassword()
  {
    var credentials = TurnLongTermCredentials.Generate("secret", "alice", now: _fixedNow);

    Assert.DoesNotContain(credentials.Password, credentials.ToString());
  }
}
