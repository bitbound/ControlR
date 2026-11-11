---
name: controlr-mcp
description: 'Operate a remote ControlR device through the controlr-mcp MCP server: inventory, desktop capture, the device file system, device logs, and unattended PowerShell. USE FOR: working on a machine you are not sitting at, finding a device by name or tag, capturing its screen, browsing or reading its directories, uploading and downloading files, reading its agent or installer or desktop-client logs, running PowerShell on it. DO NOT USE FOR: the local machine.'
argument-hint: 'The device task to perform, or a question about these tools'
user-invocable: true
---

# controlr-mcp

Every tool here talks to a ControlR hub, which relays the request over a SignalR hub to the agent installed on the target device. Nothing touches the target directly, and nothing here runs locally. Two things follow from that. A device has to be online for anything beyond inventory to work, and the answer you get is whatever the hub chose to report, which is not the same shape as a tool error.

## The result envelope

Most tools return the hub's result object rather than throwing on failure.

```json
{ "isSuccess": false, "statusCode": "Conflict", "reason": "Device is currently offline.", "value": null }
```

Read `isSuccess` and `statusCode` before drawing a conclusion. A call that came back without an error bar is not proof the device did anything. `reason` carries the hub's or the agent's own words, and it is usually the whole diagnosis.

Four tools break the pattern, so do not parse them the same way.

- `download_file` and `download_archive` return a plain sentence. `Saved 41873 bytes to /tmp/x.log` is the success case, `Download failed: ...` is the failure case. Both write to the machine you are on, not the device, and replace any file already at the local path.
- `list_device_logs` strips the hub's envelope and hands back the groups directly. Its failure `reason` is only a status line, because that endpoint is read without the problem+json body the sibling file tools parse, so use `statusCode` alone for this tool.
- `get_desktop_preview` returns image content on success and an `isError`-flagged text object on failure. Check `isError` for this tool, not `isSuccess`.

Several tools answer a negative inside a successful result, and the call itself is fine. `validate_path` sets `isValid` to false, `get_directory_contents` sets `directoryExists` to false, and `exec_pwsh` reports a nonzero `exitCode` with populated `stderr`. Check the field the tool names rather than treating the call as failed.

## What each status means

| Status | Meaning | Do |
|---|---|---|
| 409 | The device is offline or the agent refused, with its reason in `reason` | Do not retry. Re-check the device with `get_device`. |
| 403 | The token is not allowed this device or this action | Report the missing scope. Do not re-authenticate. |
| 404 from `get_desktop_preview` | Either desktop preview is switched off in the hub configuration, or the hub has no device with that id. The two answers are identical. | Rule the id out first with `get_device`. Suspect `DisableDesktopPreview` only once the device exists. |
| 502 with reason `The device did not return a result.` | The agent answered with an empty payload | The device may be half-connected. One retry is fair for read-only tools. |
| 502 with any other reason | The agent answered with a failure after the command may already have run | The reason is the agent's own words. Do not retry a state-changing tool. |
| 408 | The wait for the device was canceled; the agent never answered | Treat a long `exec_pwsh` 408 as the device-side cancel it is, not a transient blip. |
| 400 | A tenant or argument the hub could not accept | Check the environment, not the device. |

`search_devices` returning an empty list is not evidence that no devices exist. The token is filtered by tenant and by permission, so an empty page can mean the token simply cannot see them.

## Configuration lives in the environment

The server reads `CONTROLR_BASE_URL`, `CONTROLR_PAT`, and `CONTROLR_TENANT_ID` at startup and refuses to start without all three, naming the missing variable on stderr and never its value. No tool takes a `tenantId` argument, because the tenant is already fixed. A tool that fails before any request goes out means the environment is wrong, not the device.

The token goes out as the `x-personal-token` header. It carries the identity and the permission grants, so two agents pointed at the same hub can see different device sets.

## Reaching the file system

Paths are the device's own syntax, never yours. A Windows target wants `C:\Users\testuser` and a Linux target wants `/home/testuser`, and the response reports the separator the device actually used.

Start at `get_root_drives`, which gives drive letters on Windows and one root on Unix-like systems. `get_path_segments` shows how a device would split a path and tells you whether it exists, which settles a path before you act on it rather than after. `get_subdirectories` is the cheap way down a tree when you do not want the files beside them.

`delete_path` removes a directory together with everything under it and is not reversible. `upload_file` does not overwrite unless `overwrite` is set, and the hub closes the stream after one send, so a retry re-reads the file from disk.

## Screen and command

`get_desktop_sessions` returns a process id per session, and those ids belong to that snapshot only. A session ending releases its id and a later session can be handed the same number for a different user and desktop type, which is how a stale id quietly captures the wrong screen. Enumerate immediately before every capture.

One capture is one frame of the whole session desktop, so a multi-monitor Windows box comes back as a single wide image rather than one per display.

`exec_pwsh` runs in an embedded PowerShell runspace inside the agent process, not in a shell you attach to, and it changes real state on the device.

It returns `exitCode`, `stdout`, `stdoutTruncated`, `stderr`, `stderrTruncated`, and `timedOut`. Stdout also carries host output such as `Write-Host` and `Write-Information`. Each stream is capped on the agent at what fits one hub message, so a long one keeps its head and its tail with a `... output truncated ...` line where the middle was dropped and its own truncated flag set. An absent line at either end is suspect rather than missing. `exitCode` is what the command asked the shell to exit with, or the exit code of the last native command it ran, or -1 when it outlived its timeout, which is also when `timedOut` is true. `timeoutSeconds` runs from 1 to 300.

A command that stops to ask something does not hang and cannot be answered. The host returns an empty prompt answer, the default choice for a selection, and an empty credential, so an interactive installer or a `Read-Host` continues on blank input. Pass everything a command needs as arguments, and assume a script that prompts has run with nothing supplied.

## Logs

`list_device_logs` groups the files the agent holds, each group tagged Agent, Installer, or DesktopClient, and a DesktopClient group also carries the username it belongs to. Pass that kind, file name, and username through to `get_device_log_contents` unchanged. Guessing a log path does not work, because the hub locates the file from the enumeration it just handed you.
