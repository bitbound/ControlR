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

- Single sign-on through any OpenID Connect provider, optionally limited to an allow-list of groups or roles, with refused accounts told why on the sign-in page.
- Setting `AppOptions:DisableLocalAuth` turns off password and passkey sign-in and local registration, so only your external providers can sign in.
- Flash Assist is experimental and off by default. Set `ExperimentalFeatures:EnableFlashAssist` to `true` in the server configuration to turn it on.
- Flash Assist now ships a download for Windows, macOS, and Linux. The Flash Assist page shows the link for the customer's platform so a technician can send it.
- Several technicians can join the same access code, the customer sees each technician's display name and never their email address, and a technician who enters ten wrong access codes has to wait 15 minutes before trying another.
- Browser sign-ins now end after 12 hours by default, so an account you remove from your identity provider stops working instead of staying signed in.
- Scripting is new and experimental. Set `ExperimentalFeatures:EnableScripting` to `true` to get a script library with folders and an editor, schedules with run history, and runs that execute on the device and send their output back.
- A REST endpoint and a `ControlR.ApiClient` method now run one PowerShell command on a device and return its exit code and output.
- The web server can now write its log files to a directory you set with `ServerLogging:LogDirectory`, and the Docker Compose files mount a volume for them.
- Installer keys can be revoked with a reason, which always stops new installs, and the Installer Keys page shows each key's state and offers Revoke and Restore.
- A key can be created to refuse its enrolled devices at their next connection or to uninstall its agents when it is revoked, and revoking any key with the reason Compromised always uninstalls them.
- Devices installed before this release are not linked to their key, so revoking that key reaches none of them. Reinstalling those devices with a valid key is the only way to bring them under revocation.
- A key with devices linked to it can no longer be deleted, so revoke it instead.
- Expired and used-up installer keys now stay on the Installer Keys page instead of disappearing, and a key with no linked devices can be set to be deleted the next time an install is refused because it has expired or its installs are used up.
- The Deploy page no longer asks for a key type, and any key can be limited to a number of installs, to an expiry date, or both.
- A key limited by installs no longer expires after 24 hours.
- The installer key usage dialog now shows the device name and alias each install was made under, so a device that has since been deleted is still identifiable, and it says how much history it is showing.
- The installer log now says why an install was refused, such as a revoked key or an exhausted limit.
- A download archive no longer includes symlinked subfolders.
- Scripts and script schedules now keep a modification history, including the full script body before and after each change. Open it with the History button on the script or schedule page, which needs an audit log read permission.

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
