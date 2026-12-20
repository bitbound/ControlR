using Xunit;

namespace ControlR.Libraries.TestingUtilities;

/// <summary>
/// Xunit attribute to skip theories unless an environment variable holds the expected value.
/// </summary>
public class OptInTheoryAttribute : TheoryAttribute
{
  public OptInTheoryAttribute(string environmentVariableName, string expectedValue = "true")
  {
    if (!string.Equals(Environment.GetEnvironmentVariable(environmentVariableName), expectedValue, StringComparison.Ordinal))
    {
      Skip = $"Test only runs when {environmentVariableName} is \"{expectedValue}\"";
    }
  }
}
