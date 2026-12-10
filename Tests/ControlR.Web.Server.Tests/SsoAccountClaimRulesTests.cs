using System.Security.Claims;
using ControlR.Web.Server.Authn;
using ControlR.Web.Server.Services.Users;

namespace ControlR.Web.Server.Tests;

public class SsoAccountClaimRulesTests
{
  [Theory]
  [InlineData(true, false, false, true)]
  [InlineData(true, false, false, false)]
  [InlineData(true, true, true, null)]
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

  [Fact]
  public void ParseEmailVerified_WhenClaimIsAbsent_YieldsNull()
  {
    var principal = new ClaimsPrincipal(new ClaimsIdentity());

    Assert.Null(SsoAccountClaimRules.ParseEmailVerified(principal));
  }

  // MapJsonKey writes the userinfo boolean as its string form, so the value arrives in either casing,
  // absent, or not a boolean at all. Only a parseable true or false becomes a verdict.
  [Theory]
  [InlineData("true", true)]
  [InlineData("False", false)]
  [InlineData("", null)]
  [InlineData("garbage", null)]
  public void ParseEmailVerified_WhenClaimValueVaries_ParsesOrYieldsNull(
    string claimValue,
    bool? expected)
  {
    var principal = new ClaimsPrincipal(
      new ClaimsIdentity([new Claim(OidcAdmissionGate.EmailVerifiedClaimType, claimValue)]));

    Assert.Equal(expected, SsoAccountClaimRules.ParseEmailVerified(principal));
  }
}
