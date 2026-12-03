using System.Text.Json.Nodes;
using ControlR.Agent.Common.Startup;
using ControlR.Agent.Shared.Options;
using ControlR.Libraries.TestingUtilities.FileSystem;
using Microsoft.Extensions.Configuration;

namespace ControlR.Agent.Common.Tests;

public class DebugServerUriRestamperTests
{
  private const string ServerUriKey = $"{AgentAppOptions.SectionKey}:{nameof(AgentAppOptions.ServerUri)}";

  [Fact]
  public void Restamp_WhenNoSessionUriIsProvided_LeavesTheFileAlone()
  {
    var fileSystem = new FakeFileSystem('\\');
    var settingsPath = @"C:\settings\appsettings.json";
    var original = """{ "AppOptions": { "ServerUri": "http://localhost:51378" } }""";
    fileSystem.AddFile(settingsPath, original);
    var configuration = BuildConfiguration("http://localhost:51378");

    DebugServerUriRestamper.Restamp(fileSystem, settingsPath, null, configuration);

    Assert.Equal(original, fileSystem.ReadAllText(settingsPath));
  }

  [Fact]
  public void Restamp_WhenTheFileAlreadyHasTheSessionUri_DoesNotRewriteIt()
  {
    var fileSystem = new FakeFileSystem('\\');
    var settingsPath = @"C:\settings\appsettings.json";
    var original = """{ "AppOptions": { "ServerUri": "http://localhost:54100" } }""";
    fileSystem.AddFile(settingsPath, original);
    var configuration = BuildConfiguration("http://localhost:54100");

    DebugServerUriRestamper.Restamp(fileSystem, settingsPath, "http://localhost:54100", configuration);

    Assert.Equal(original, fileSystem.ReadAllText(settingsPath));
  }

  [Fact]
  public void Restamp_WhenTheFileHoldsAnOlderUri_WritesTheSessionUriAndUpdatesConfig()
  {
    var fileSystem = new FakeFileSystem('\\');
    var settingsPath = @"C:\settings\appsettings.json";
    fileSystem.AddFile(settingsPath, """{ "AppOptions": { "ServerUri": "http://localhost:51378" } }""");
    var configuration = BuildConfiguration("http://localhost:51378");

    DebugServerUriRestamper.Restamp(fileSystem, settingsPath, "http://localhost:54100", configuration);

    // Uri canonicalizes an authority-only HTTP address with a trailing path slash, which is also
    // what the options serializer already stores.
    var stored = JsonNode.Parse(fileSystem.ReadAllText(settingsPath))?["AppOptions"]?["ServerUri"]?.ToString();
    Assert.Equal("http://localhost:54100/", stored);
    Assert.Equal("http://localhost:54100/", configuration[ServerUriKey]);
  }

  [Fact]
  public void Restamp_WhenTheFileIsMissing_DoesNotThrow()
  {
    var fileSystem = new FakeFileSystem('\\');
    var settingsPath = @"C:\settings\appsettings.json";
    var configuration = BuildConfiguration(null);

    DebugServerUriRestamper.Restamp(fileSystem, settingsPath, "http://localhost:54100", configuration);

    Assert.False(fileSystem.FileExists(settingsPath));
  }

  private static IConfiguration BuildConfiguration(string? serverUri)
  {
    return new ConfigurationBuilder()
      .AddInMemoryCollection([new KeyValuePair<string, string?>(ServerUriKey, serverUri)])
      .Build();
  }
}
