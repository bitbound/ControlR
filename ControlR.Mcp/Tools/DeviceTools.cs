using System.ComponentModel;
using ControlR.ApiClient.Interfaces.V1;
using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.DevicePwsh;
using ControlR.Libraries.Api.Contracts.FilterSort;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace ControlR.Mcp.Tools;

/// <summary>
/// Device inventory, desktop sessions, desktop preview, and command execution.
/// </summary>
[McpServerToolType]
public sealed class DeviceTools(IControlrV1Api api, ControlRHubConfig config)
{
  private readonly Guid _tenantId = config.TenantId;
  private readonly IControlrV1Api _v1 = api;

  [McpServerTool(Name = "exec_pwsh", ReadOnly = false)]
  [Description(
    "Runs one PowerShell command on a device through the hub and returns its exit code, standard " +
    "output, and standard error. A command that runs and reports errors is still a successful call, " +
    "so read exitCode and stderr rather than treating the result as a failure. Stdout also carries " +
    "host output such as Write-Host and Write-Information. A stream that was too long to return keeps " +
    "its beginning and its end with its truncated flag set. The command runs unattended with the " +
    "agent's privileges, so treat anything that changes state as a deliberate action. A command that " +
    "stops to ask something does not wait, because the host answers it with an empty prompt response, " +
    "the default choice, or an empty credential, so pass everything the command needs as arguments.")]
  public Task<ApiResult<PwshExecutionResponseDto>> ExecutePwsh(
    [Description("The device id, as returned by search_devices.")]
    Guid deviceId,
    [Description("The PowerShell command to run.")]
    string command,
    [Description(
      "How long the server waits before it stops the command and reports timedOut with exitCode -1. " +
      "Between 1 and 300 seconds.")]
    int timeoutSeconds,
    CancellationToken cancellationToken = default)
  {
    return _v1.DevicePwsh.RunDevicePwsh(
      deviceId,
      _tenantId,
      new PwshExecutionRequestDto(command, timeoutSeconds),
      cancellationToken);
  }

  [McpServerTool(Name = "get_desktop_preview", ReadOnly = true)]
  [Description(
    "Captures a single frame of one process's desktop on a device and returns it as a JPEG image. Get " +
    "targetProcessId from get_desktop_sessions first. The device must be online, and desktop preview " +
    "must not be disabled by the hub's configuration.")]
  public async Task<CallToolResult> GetDesktopPreview(
    [Description("The device id, as returned by search_devices.")]
    Guid deviceId,
    [Description(
      "The process id of the desktop session to capture, from get_desktop_sessions. Call that tool " +
      "immediately before this one, because a process id can belong to a different session by the next " +
      "call.")]
    int targetProcessId,
    CancellationToken cancellationToken = default)
  {
    var result = await _v1.DesktopPreview.GetDesktopPreview(
      deviceId,
      _tenantId,
      targetProcessId,
      cancellationToken);

    if (!result.IsSuccess)
    {
      return new CallToolResult
      {
        IsError = true,
        Content = [new TextContentBlock { Text = result.ToString() }],
      };
    }

    if (result.Value is not { Length: > 0 } image)
    {
      // The call succeeded with no frame. Saying so beats handing back a ToString that reads
      // "IsSuccess: True" under an error flag.
      return new CallToolResult
      {
        IsError = true,
        Content = [new TextContentBlock { Text = "The hub reported a successful preview with no image data." }],
      };
    }

    return new CallToolResult
    {
      Content = [ImageContentBlock.FromBytes(image, "image/jpeg")],
    };
  }

  [McpServerTool(Name = "get_desktop_sessions", ReadOnly = true)]
  [Description(
    "Lists the desktop sessions currently reported by the device's agent, each with its process id, " +
    "session id, name, desktop name, username, and session type. Answer the desktop preview tool's " +
    "targetProcessId from here. Each call is a snapshot, and a process id released when a session ends " +
    "can be handed to a different session by the next call, so enumerate again immediately before " +
    "capturing. The device must be online, or the hub answers 409.")]
  public Task<ApiResult<DesktopSessionsResponseDto>> GetDesktopSessions(
    [Description("The device id, as returned by search_devices.")]
    Guid deviceId,
    CancellationToken cancellationToken = default)
  {
    return _v1.Devices.GetActiveDesktopSessions(deviceId, cancellationToken);
  }

  [McpServerTool(Name = "get_device", ReadOnly = true, Idempotent = true)]
  [Description(
    "Reads one device by id, including its platform, agent version, online state, addresses, drives, " +
    "memory and storage usage, tags, and owning customer and tenant.")]
  public Task<ApiResult<DeviceResponseDto>> GetDevice(
    [Description("The device id, as returned by search_devices.")]
    Guid deviceId,
    CancellationToken cancellationToken = default)
  {
    return _v1.Devices.GetDevice(deviceId, cancellationToken);
  }

  [McpServerTool(Name = "search_devices", ReadOnly = true, Idempotent = true)]
  [Description(
    "Searches the devices the caller's personal access token is allowed to see, with filtering, " +
    "tag and device-group matching, sorting, and paging. Returns the matching devices plus counts of " +
    "tagged, untagged, online, and offline devices. Use this first to obtain a device id.")]
  public Task<ApiResult<DeviceSearchResponseDto>> SearchDevices(
    [Description("Free text matched against device name, alias, and other searchable fields.")]
    string? searchText = null,
    [Description("Zero-based page index. Defaults to 0.")]
    int page = 0,
    [Description("Devices per page. Must be at least 1. Defaults to 50.")]
    int pageSize = 50,
    [Description("Exclude devices that are not currently connected.")]
    bool hideOfflineDevices = false,
    [Description("Restrict results to these customer ids.")]
    IReadOnlyList<Guid>? customerIds = null,
    [Description("Restrict results to devices carrying any, or all, of these tag ids.")]
    IReadOnlyList<Guid>? tagIds = null,
    [Description("How tagIds combine: Any or All. Defaults to Any.")]
    FilterMatchMode tagFilterMatchMode = FilterMatchMode.Any,
    [Description("Restrict results to devices belonging to any, or all, of these device group ids.")]
    IReadOnlyList<Guid>? deviceGroupIds = null,
    [Description("How deviceGroupIds combine: Any or All. Defaults to Any.")]
    FilterMatchMode deviceGroupFilterMatchMode = FilterMatchMode.Any,
    [Description("Return only devices that carry no tags.")]
    bool showOnlyUntaggedDevices = false,
    [Description("Return only devices that belong to no device group.")]
    bool showOnlyUngroupedDevices = false,
    [Description(
      "Column filters, each with propertyName, operator, and value, applied by the hub's query layer.")]
    IReadOnlyList<DeviceColumnFilter>? filterDefinitions = null,
    [Description(
      "Column sorts, each with propertyName, descending, and sortOrder, applied in sortOrder order.")]
    IReadOnlyList<DeviceColumnSort>? sortDefinitions = null,
    CancellationToken cancellationToken = default)
  {
    return _v1.Devices.SearchDevices(
      new DeviceSearchRequestDto
      {
        CustomerIds = customerIds,
        DeviceGroupFilterMatchMode = deviceGroupFilterMatchMode,
        DeviceGroupIds = deviceGroupIds,
        FilterDefinitions = filterDefinitions,
        HideOfflineDevices = hideOfflineDevices,
        Page = page,
        PageSize = pageSize,
        SearchText = searchText,
        ShowOnlyUngroupedDevices = showOnlyUngroupedDevices,
        ShowOnlyUntaggedDevices = showOnlyUntaggedDevices,
        SortDefinitions = sortDefinitions,
        TagFilterMatchMode = tagFilterMatchMode,
        TagIds = tagIds,
      },
      cancellationToken);
  }
}
