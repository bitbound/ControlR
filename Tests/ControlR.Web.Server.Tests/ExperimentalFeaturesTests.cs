using ControlR.Web.Server.Options;

namespace ControlR.Web.Server.Tests;

public class ExperimentalFeaturesTests
{
  [Theory]
  [InlineData(false, false, false)]
  [InlineData(true, false, true)]
  [InlineData(false, true, true)]
  [InlineData(true, true, true)]
  public void AnyEnabled_ReflectsTheFlagStates(bool enableScripting, bool enableFlashAssist, bool expected)
  {
    var features = new ExperimentalFeatures
    {
      EnableScripting = enableScripting,
      EnableFlashAssist = enableFlashAssist,
    };

    Assert.Equal(expected, features.AnyEnabled());
  }
}