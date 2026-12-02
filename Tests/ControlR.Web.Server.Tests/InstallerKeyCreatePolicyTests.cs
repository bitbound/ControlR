using ControlR.Web.Server.Services.AgentInstaller;

namespace ControlR.Web.Server.Tests;

public class InstallerKeyCreatePolicyTests
{
  [Theory]
  [InlineData(InstallerKeyType.Unknown, null, false)]
  [InlineData(InstallerKeyType.Unknown, 5u, false)]
  [InlineData(InstallerKeyType.Unknown, null, true)]
  [InlineData(InstallerKeyType.Unknown, 5u, true)]
  [InlineData(InstallerKeyType.UsageBased, 5u, false)]
  [InlineData(InstallerKeyType.UsageBased, null, false)]
  [InlineData(InstallerKeyType.UsageBased, 5u, true)]
  [InlineData(InstallerKeyType.TimeBased, null, true)]
  [InlineData(InstallerKeyType.TimeBased, 5u, true)]
  [InlineData(InstallerKeyType.Persistent, null, false)]
  public void ValidateLimits_WhenTheDeclaredTypeAgreesWithItsLimits_AcceptsTheRequest(
    InstallerKeyType declaredType,
    uint? allowedUses,
    bool hasExpiration)
  {
    var result = InstallerKeyCreatePolicy.ValidateLimits(
      declaredType,
      allowedUses,
      hasExpiration ? DateTimeOffset.UtcNow.AddDays(1) : null);

    Assert.True(result.IsSuccess, result.Reason);
  }

  [Theory]
  [InlineData(InstallerKeyType.TimeBased, null, false)]
  [InlineData(InstallerKeyType.TimeBased, 5u, false)]
  [InlineData(InstallerKeyType.Persistent, 5u, false)]
  [InlineData(InstallerKeyType.Persistent, null, true)]
  [InlineData(InstallerKeyType.Persistent, 5u, true)]
  public void ValidateLimits_WhenTheDeclaredTypeContradictsItsLimits_RefusesTheRequest(
    InstallerKeyType declaredType,
    uint? allowedUses,
    bool hasExpiration)
  {
    var result = InstallerKeyCreatePolicy.ValidateLimits(
      declaredType,
      allowedUses,
      hasExpiration ? DateTimeOffset.UtcNow.AddDays(1) : null);

    Assert.False(result.IsSuccess);
    Assert.False(string.IsNullOrWhiteSpace(result.Reason));
  }
}
