using ControlR.Agent.Shared.Constants;
using ControlR.Libraries.Api.Contracts.Constants;

namespace ControlR.Agent.Shared.Tests;

public class InstallerKeyRejectionMessagesTests
{
  [Fact]
  public void Describe_WhenCausesDiffer_ReturnsDistinctSentences()
  {
    var messages = new[]
    {
      "unknown-key",
      "invalid-secret",
      "revoked-auth-blocked",
      "revoked-auto-uninstall",
      "expired",
      "uses-exhausted",
      "incomplete-key"
    }.Select(Describe).ToList();

    Assert.Equal(messages.Count, messages.Distinct().Count());
  }

  [Fact]
  public void Describe_WhenServerNamesACauseThisBuildDoesNotKnow_ReturnsNull()
  {
    Assert.Null(Describe("key-melted"));
  }

  [Theory]
  [InlineData("unknown-key")]
  [InlineData("invalid-secret")]
  [InlineData("revoked-auth-blocked")]
  [InlineData("revoked-auto-uninstall")]
  [InlineData("expired")]
  [InlineData("uses-exhausted")]
  [InlineData("incomplete-key")]
  public void Describe_WhenServerNamesACause_ReturnsASentenceForIt(string token)
  {
    var message = Describe(token);

    Assert.False(string.IsNullOrWhiteSpace(message));
  }

  [Fact]
  public void Describe_WhenServerSentNoExtensions_ReturnsNull()
  {
    Assert.Null(InstallerKeyRejectionMessages.Describe(extensions: null));
  }

  private static string? Describe(string token) =>
    InstallerKeyRejectionMessages.Describe(
      new Dictionary<string, string?> { [ProblemDetailsExtensionKeys.InstallerKeyRejectionCause] = token });
}
