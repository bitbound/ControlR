namespace ControlR.Mcp.Tests;

/// <summary>
/// Groups tests that read or write process-wide state, such as environment variables and
/// Console.Error. The collection runs alone, so those tests never race other test classes.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public class EnvironmentSensitiveCollection
{
  public const string Name = "Environment-sensitive";
}