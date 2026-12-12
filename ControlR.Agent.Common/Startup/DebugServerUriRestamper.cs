using System.Text.Json;
using System.Text.Json.Nodes;
using ControlR.Libraries.Shared.Services.FileSystem;
using Microsoft.Extensions.Configuration;

namespace ControlR.Agent.Common.Startup;

/// <summary>
/// Debug builds persist each session's server URI into the instance settings file when they
/// register, and that file is the highest-precedence config source, so the last session's port
/// shadows every later one. Re-stamp the file with the current session's URI before anything
/// reads it.
/// </summary>
internal static class DebugServerUriRestamper
{
  private static readonly JsonSerializerOptions _writeOptions = new() { WriteIndented = true };

  public static void Restamp(
    IFileSystem fileSystem,
    string settingsPath,
    string? sessionServerUri,
    IConfiguration configuration)
  {
    var serverUriKey = $"{AgentAppOptions.SectionKey}:{nameof(AgentAppOptions.ServerUri)}";

    if (!Uri.TryCreate(sessionServerUri, UriKind.Absolute, out var sessionUri) ||
        !fileSystem.FileExists(settingsPath))
    {
      return;
    }

    var contents = fileSystem.ReadAllText(settingsPath);
    var json = JsonNode.Parse(contents)
      ?? throw new InvalidOperationException("Failed to parse the agent app settings JSON.");

    var storedUri = json[AgentAppOptions.SectionKey]?[nameof(AgentAppOptions.ServerUri)]?.ToString();
    if (Uri.TryCreate(storedUri, UriKind.Absolute, out var existingUri) && existingUri == sessionUri)
    {
      return;
    }

    if (json[AgentAppOptions.SectionKey] is not JsonObject appOptionsNode)
    {
      appOptionsNode = new JsonObject();
      json[AgentAppOptions.SectionKey] = appOptionsNode;
    }

    appOptionsNode[nameof(AgentAppOptions.ServerUri)] = sessionUri.ToString();
    fileSystem.WriteAllText(settingsPath, JsonSerializer.Serialize(json, _writeOptions));

    // The file provider serves its loaded data until the file watcher reloads, so put the session
    // value through configuration as well and later binding reads it immediately.
    configuration[serverUriKey] = sessionUri.ToString();
  }
}
