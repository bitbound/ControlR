# ControlR.Mcp

A stdio [Model Context Protocol](https://modelcontextprotocol.io) server that exposes ControlR
remote-device operations as MCP tools: device search and inventory, desktop preview thumbnails,
device logs, the device file system, and PowerShell execution on a device.

It is a thin adapter. Requests go through the in-repo
[ControlR.ApiClient](../ControlR.ApiClient) project using that project's own request and response
contracts, so a tool's input schema matches the server's controller DTOs.

## Configuration

Three environment variables, all required. The server exits at startup with a message naming the
missing one if any is absent or blank. The URL must be an absolute http or https URL, and the tenant
must be a non-empty GUID.

| Variable | Meaning |
| --- | --- |
| `CONTROLR_BASE_URL` | Your hub's root URL, e.g. `https://controlr.example.com`. A path base is not supported. |
| `CONTROLR_PAT` | A ControlR personal access token, sent as the `x-personal-token` header on every request. |
| `CONTROLR_TENANT_ID` | The tenant that owns the devices. Sent as `tenantId` on every device-scoped call. |

Nothing else is configurable, and nothing about your environment is baked into the binary. The token
is never written to the log, never returned in a tool result, and never included in failure text.

## Install

Set the local NuGet feed, then run the publish script. It packs into that feed, bumps the patch
version over what is there, and installs the tool into `~/.local/bin` (override with
`CONTROLR_MCP_TOOL_PATH`):

```powershell
$env:NUGET_LOCAL_SOURCE = "$HOME/.nuget/local-packages"
./.scripts/publish-mcp-local.ps1
```

Or run it straight from a build:

```bash
dotnet build -c Release
dotnet exec ControlR.Mcp/bin/Release/net10.0/ControlR.Mcp.dll
```

## Register with an MCP client

Qwen Code (`~/.qwen/settings.json`) and Claude Desktop (`claude_desktop_config.json`) both take the
same `mcpServers` block:

```json
{
  "mcpServers": {
    "controlr": {
      "command": "controlr-mcp",
      "env": {
        "CONTROLR_BASE_URL": "https://controlr.example.com",
        "CONTROLR_PAT": "your-personal-access-token",
        "CONTROLR_TENANT_ID": "3fa85f64-5717-4562-b3fc-2c963f66afa6"
      }
    }
  }
}
```

To point at a build instead of an installed tool, use `"command": "dotnet"` with
`"args": ["exec", "/absolute/path/to/ControlR.Mcp/bin/Release/net10.0/ControlR.Mcp.dll"]`.

If a tool-host install answers `You must install .NET to run this application`, the apphost could not
find the runtime through the machine's installed-location file. Add `"DOTNET_ROOT": "<sdk root>"`, for
example `/opt/dotnet`, to the `env` block.

## Tools

Each row lists the ControlR permission the server checks for that operation, from the controller and service authorization policies (`DeviceResourcePolicies` and `PermissionNames`). These are the account permissions, not the desktop or file-system permissions inside a remote device.

A missing permission usually surfaces as a 403, which the tool returns as a failed result. Three tools answer differently. `get_device` and `get_desktop_sessions` answer 404, because `DevicesController` returns `NotFound()` when its `device.read` check fails, so a 404 there does not prove the device is absent. `search_devices` does not fail at all. The hub filters the query to the devices the token can reach, so a token without `device.read` gets an empty page rather than an error.

`device.script.execute` belongs to the experimental scripting feature, so the server hides it from the assignable permission list while `EnableScripting` is off. Grants made while it is hidden take effect once the flag is on, and the endpoint keeps evaluating the permission either way.

| Tool | Required permission |
| --- | --- |
| `search_devices` | `device.read` across the devices your account can access |
| `get_device` | `device.read` |
| `get_desktop_sessions` | `device.read` |
| `get_desktop_preview` | `device.desktop-preview.read` |
| `list_device_logs` | `device.logs.read` |
| `get_device_log_contents` | `device.logs.read` |
| `get_directory_contents` | `device.file-system.read` |
| `get_subdirectories` | `device.file-system.read` |
| `get_root_drives` | `device.file-system.read` |
| `get_path_segments` | `device.file-system.read` |
| `validate_path` | `device.file-system.read` |
| `create_directory` | `device.file-system.write` |
| `delete_path` | `device.file-system.delete` |
| `download_file` | `device.file-system.transfer-download` |
| `download_archive` | `device.file-system.transfer-download` |
| `upload_file` | `device.file-system.transfer-upload` |
| `exec_pwsh` | `device.script.execute` |

`list_device_logs` is the one tool whose failure `reason` is only a status line, because the API
client reads that endpoint without the problem+json body its siblings parse. Judge a failed
`list_device_logs` by `statusCode`.

### tenantId comes from the environment

No tool takes a `tenantId` input. The server sends the `CONTROLR_TENANT_ID` value on every
device-scoped call, so the caller never has to carry it. The hub will not infer it on its own.
`TenantIdRequiredFilter` answers `400 tenantId must be a non-empty GUID` before the action runs, and
`TryResolveTenantId` rejects `Guid.Empty` even when the principal carries single-tenant claims, which
is why a missing or empty value is a startup failure rather than a per-call one. `search_devices`,
`get_device`, and `get_desktop_sessions` need no tenant at all.

### exec_pwsh

`exec_pwsh` calls `IDevicePwshApi.RunDevicePwsh` from the API client, which posts
`{ "command": ..., "timeoutSeconds": ... }` to `POST /api/v1/devices/{id}/pwsh` and returns
`exitCode`, `stdout`, `stdoutTruncated`, `stderr`, `stderrTruncated`, and `timedOut`.

A command that runs and reports errors is a successful call, so read `exitCode` and `stderr` instead
of treating the result as a failure. `timeoutSeconds` is between 1 and 300, and a command stopped for
outliving it comes back with `timedOut` set and `exitCode` `-1`. `stdout` also carries host output such
as `Write-Host` and `Write-Information`. A stream too long to return keeps its beginning and its end
with its truncation flag set. The HTTP client's timeout sits above the server's 300-second cap so a
command at the cap is answered by the server's `timedOut` payload rather than cancelled by the client.

### ViewerHub session

On startup the server opens a long-lived SignalR connection to `/hubs/viewer`, authenticated with the same personal access token, through the repository's strongly typed SignalR client convention (`AddStronglyTypedSignalrClient` in `ControlR.Libraries.Signalr.Client`), which owns the protocol and the reconnection policy. No tool calls it yet. It is there so the PAT-authenticated SignalR session exists and is observable in the log.

The session is not invisible on the hub. While it is up, the PAT user shows as online in the server's statistics, because `ViewerHub.OnConnectedAsync` sets `IsOnline` on the user row and only `OnDisconnectedAsync` clears it. The user's `LastLogin` is stamped once when the connection opens, not repeatedly, so a long-lived process writes it a single time and moves it again only on a reconnect or a restart. The timestamp that does keep advancing under this tool's traffic is the token's own `LastUsed`, which the server updates on every PAT-authenticated request.

## Agent skill

`skills/controlr-mcp/SKILL.md` teaches a fresh agent to use these tools: the result envelope most tools
return and the four that do not, what each status code obliges the caller to do, the tenant and token
model, device-side path syntax, and the desktop session and PowerShell traps. Load it by copying the
`controlr-mcp` folder into `.qwen/skills/` (project) or `~/.qwen/skills/` (user), or install it from this
repo's GitHub URL. The committed copy sits under `skills/` rather than `.qwen/skills/` so it survives a
global `.qwen/` ignore rule.

## Logging

The stdio transport owns stdout for JSON-RPC, so all logging goes to stderr and to a daily file:

```
%LOCALAPPDATA%\controlr-mcp\logs\controlr-mcp-yyyyMMdd.log                        (Windows)
~/.local/share/controlr-mcp/logs/controlr-mcp-yyyyMMdd.log                        (Linux)
~/Library/Application Support/controlr-mcp/logs/controlr-mcp-yyyyMMdd.log         (macOS)
```

The path comes from the OS local-application-data folder. On Windows that is `%LOCALAPPDATA%`. On Linux it is `$XDG_DATA_HOME`, falling back to `$HOME/.local/share`, so the variable moves the path from its default. On macOS it is the user's Application Support directory, and `XDG_DATA_HOME` plays no part there.

The file holds the startup line, the ViewerHub connection lifecycle, and failures. It is not a request trail. A successful hub or REST call leaves no record, because the API client logs only failed requests. If the log directory cannot be created the server still runs, logging to stderr only.

## Build and test

```bash
dotnet build ControlR.Mcp/ControlR.Mcp.csproj
dotnet run --project Tests/ControlR.Mcp.Tests/ControlR.Mcp.Tests.csproj
```

The tests drive the real API client over a fake `HttpMessageHandler`, so nothing touches the network.

## Local publish

`.scripts/publish-mcp-local.ps1` packs into `$env:NUGET_LOCAL_SOURCE` and bumps the patch version over whatever is
already there, then refreshes the installed tool from that feed, so set the source first:

```powershell
$env:NUGET_LOCAL_SOURCE = "$HOME/.nuget/local-packages"
./.scripts/publish-mcp-local.ps1
```

The installed tool lands in `~/.local/bin`, which is the path the MCP client's `command` points at, and
`CONTROLR_MCP_TOOL_PATH` overrides it when the client launches from somewhere else. A client already
holding a stdio connection keeps the previous payload until it relaunches the process.
