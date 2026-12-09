using ControlR.Web.Server.Services.Users;

namespace ControlR.Web.Server.Tests;

public class SsoAccountClaimRulesTests
{
  [Theory]
  [InlineData(true, false, false, true)]
  [InlineData(true, true, false, true)]
  [InlineData(true, true, true, true)]
  [InlineData(true, false, false, false)]
  [InlineData(true, false, false, null)]
  public void Decide_WhenAlreadyLinked_ReturnsRefusedLinked(
    bool alreadyLinked,
    bool hasPassword,
    bool hasPendingInvite,
    bool? emailVerified)
  {
    Assert.Equal(
      SsoClaimDecision.RefusedLinked,
      SsoAccountClaimRules.Decide(alreadyLinked, hasPassword, hasPendingInvite, emailVerified));
  }

  [Fact]
  public void Decide_WhenPasswordAccountHasNoInvite_ReturnsNotClaimable()
  {
    Assert.Equal(
      SsoClaimDecision.NotClaimable,
      SsoAccountClaimRules.Decide(
        alreadyLinked: false,
        hasPassword: true,
        hasPendingInvite: false,
        emailVerified: true));
  }

  [Theory]
  [InlineData(true)]
  [InlineData(null)]
  public void Decide_WhenPasswordAccountHasPendingInvite_ReturnsClaim(bool? emailVerified)
  {
    Assert.Equal(
      SsoClaimDecision.Claim,
      SsoAccountClaimRules.Decide(
        alreadyLinked: false,
        hasPassword: true,
        hasPendingInvite: true,
        emailVerified: emailVerified));
  }

  [Theory]
  [InlineData(true)]
  [InlineData(null)]
  public void Decide_WhenPasswordlessAndEmailNotRefuted_ReturnsClaim(bool? emailVerified)
  {
    Assert.Equal(
      SsoClaimDecision.Claim,
      SsoAccountClaimRules.Decide(
        alreadyLinked: false,
        hasPassword: false,
        hasPendingInvite: false,
        emailVerified: emailVerified));
  }

  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public void Decide_WhenProviderEmailNotVerified_ReturnsRefusedUnverifiedEmail(bool hasPassword)
  {
    Assert.Equal(
      SsoClaimDecision.RefusedUnverifiedEmail,
      SsoAccountClaimRules.Decide(
        alreadyLinked: false,
        hasPassword: hasPassword,
        hasPendingInvite: true,
        emailVerified: false));
  }
}
