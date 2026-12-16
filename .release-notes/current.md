### ⚠️ Warning: Manual intervention required for macOS devices before upgrading the server.

- macOS agents on version 0.30.10.0 or earlier cannot finish the automatic update to this release, and they cannot sign in to the upgraded server afterward.
- Failure to do this will leave the macOS agents unable to update and unable to connect to the upgraded server.
- Steps to follow before upgrading the server:
  - Edit the agent's settings file on each Mac.
    - It is `/etc/controlr/default/appsettings.json`, or `/etc/controlr/your-instance-id/appsettings.json` if you set an instance id.
    - Set `DeveloperOptions:DisableAutoUpdate` to `true` and restart the Mac.
  - Upgrade the server as usual.
  - On each Mac, download the newest agent installer from the Deploy page and run it.
  - After the reinstall, remove the `DisableAutoUpdate` setting so the device updates on its own again.
- Windows and Linux devices are unaffected and will update automatically.

## Breaking Changes

- Agent, desktop client, and Assist files now live under a publisher directory, for example `C:\Program Files\Bitbound\ControlR`. No action is needed, because an existing install moves itself during its next automatic update. Old logs stay where they are.
- VNC Relay now requires `AppOptions:PublicBaseUrl` to be set, because the server now tells the device where to connect.
- The installer key type in the shared contracts package (`ControlR.Libraries.Api.Contracts`) gained a `Limited` value, and every limited key now reports it, so a client built against an older package cannot read the key list once any key reports it, and cannot read the result of creating a limited key.
- The authorization change log REST endpoint and its `ControlR.ApiClient` types are now called audit logs. Custom integrations or automation built against the old route or type names must be updated to the new ones.
- The audit log permissions are now `tenant.audit-logs.read` and `server.audit-logs.read`, and the `PermissionNames` and `PolicyNames` constants in the shared contracts package are renamed to match. Existing grants carry over on upgrade, but automation that passes the old permission names must be updated.
- The server setting `AppOptions:AuthorizationChangeLogRetentionDays` is now `AppOptions:AuditLogRetentionDays`, and the default is unchanged at 365 days. A deployment that sets the old key must update it.
- The audit log list endpoint no longer returns each entry's before and after snapshots, and the `AuditLogDto` type no longer carries them. Read them from the new per-entry route, `/api/v1/audit-logs/{auditLogId}`.
- The Authorization Logs pages are now called Audit Logs, and their addresses are `/audit-logs` and `/server-audit-logs`. Bookmarks to the old addresses must be updated.

## Enhancements

- Single sign-on through any OpenID Connect provider, optionally limited to an allow-list of groups or roles.
- Setting `AppOptions:DisableLocalAuth` turns off password and passkey sign-in and local registration, so only your external providers can sign in.
- Browser sign-ins now end after 12 hours by default, so an account you remove from your identity provider stops working instead of staying signed in.
- Signing out now also ends your session with your single sign-on provider.
- A REST endpoint and a `ControlR.ApiClient` method now run one PowerShell command on a device and return its exit code and output.
- An MCP server lets AI assistants work with ControlR.
  - It is completely optional, runs in its own process, and uses the standard REST API with the existing authentication mechanisms.
- The web server can now write its log files to a directory you set with `ServerLogging:LogDirectory`, and the Docker Compose files mount a volume for them.
- Installer keys are now linked to the devices they install, so revoking a key can affect its installed agents.
- Installer keys can now be created with the following revocation policies:
  - Block associated devices from authenticating.
  - Uninstall associated devices when the key is revoked.
  - Automatically remove the key when it's associated.
- Installer keys are now retained indefinitely and can only be deleted if they have no linked devices.
- Installer keys can now be revoked with a reason, which stops the key from installing more agents.
- The Installer Keys page shows each key's state and lets you revoke or restore it.
- A key can be set to refuse its installed agents at their next connection, or to uninstall them, when it is revoked. 
  - Revoking with the reason Compromised always uninstalls them.
- Devices installed before this release are not linked to their key, so revoking that key reaches none of them.
  - Reinstalling those devices with a valid key is the only way to bring them under revocation.
- A key with devices linked to it can no longer be deleted.
- The Deploy page no longer asks for a key type, and any key can be limited to a number of installs, to an expiry date, or both.
- A key limited by installs no longer expires after 24 hours.
- The installer key usage dialog now shows the device name and alias each install was made under, so a device that has since been deleted is still identifiable.
- The installer log now says why an install was refused, such as a revoked key or an exhausted limit.
- A download archive no longer includes symlinked subfolders.
- Permission descriptions now appear as tooltips where you assign permissions or view a user's effective permissions.

## Fixes

- The agent installer now writes its log when run elevated, so a first install no longer finishes with no installer log to read.
- Downloading a log folder from a device now includes the log file the agent is still writing, which was previously left out of the archive.
- Downloading a folder from a device no longer leaves out the files and subfolders that follow one the agent could not read.
- The desktop client no longer opens a second writer on its own log file for each remote control session, which could overwrite entries in that log.
- The Mac desktop client no longer gets stuck half-started when its display is asleep at launch, which left remote control unavailable until it was restarted.
- Remote control commands that report a result now wait for the remote device to answer before the viewer calls them a success. A clipboard write the device refused, or that a Quick Support session's view-only setting dropped, no longer shows as sent.
- A crafted sign-in link can no longer send a signed-in user to another site.
- Deleting a user now clears their pending invitations. Invitations left from before the upgrade can still delete an account that later took the same address, so check an old invitation's address before cancelling it.
- A viewer can no longer choose the address a device connects to for a VNC session.
- A device download that fails partway through no longer leaves its temporary archive behind.
- The Delete option in an installer key's menu now fills the menu like the other options, and confirming a delete uses the same red button as Revoke.

## Removals

- The separate Invite page is gone, and invitations are now created from the Users page, which also lists them.

## Internal

- Log file sinks no longer use shared-writer mode. Each log file has a single writer process, so the cross-process mutex that mode exists to coordinate is only another way for a sink to fail open.
- A file log sink that fails to open now reports it to a ControlR.SelfLog.txt beside the log instead of falling silent with no explanation.

## Experimental

#### Note: Scripting and Flash Assist are still work in progress.  It's recommended to leave them disabled until they're ready.

- Added experimental feature flags for Scripting and Flash Assist.
- The Flash Assist desktop app now ships with the image.
- Multiple technicians can now join the same Assist session.
- Added access code attempt rate limiting.
- Scripts and script schedules now keep a modification history, including the full script body before and after each change.
  - Open it with the History button on the script or schedule page, which needs an audit log read permission.
- An optional Redis backplane that will support horizontal scaling in a future release.