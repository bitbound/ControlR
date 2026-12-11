## Breaking Changes

- Agent, desktop client, and Assist files now live under a publisher directory, for example `C:\Program Files\Bitbound\ControlR`. No action is needed, because an existing install moves itself during its next automatic update. Old logs stay where they are.
- Flash Assist is now an experimental feature and is off by default. Set `ExperimentalFeatures:EnableFlashAssist` to `true` in the server configuration to keep using it.

## Enhancements

- Single sign-on through any OpenID Connect provider, optionally limited to an allow-list of groups or roles, with refused accounts told why on the sign-in page.
- Setting `DisableLocalAuth` leaves the identity provider as the only interactive sign-in method.
- Flash Assist now ships a download for Windows, macOS, and Linux. The Flash Assist page shows the link for the customer's platform so a technician can send it.
- Several technicians can now join the same assist code, and the customer sees each technician's name instead of their email address.
- Browser sign-ins now end after 12 hours by default, so an account you remove from your identity provider stops working instead of staying signed in.
- Scripting is new and experimental. Set `ExperimentalFeatures:EnableScripting` to `true` to get a script library with folders and an editor, schedules with run history, and runs that execute on the device and send their output back.
- Installer keys can be revoked with a reason, which always stops new installs, and the Installer Keys page shows each key's state and carries the revoke controls.
- A key can be created to also refuse its enrolled devices at their next connection when it is revoked, or to uninstall them.
- Installer keys now come in two shapes, Limited with a use limit or an expiration and Persistent with neither.
- A refused install now says why, such as a revoked key or an exhausted limit.

## Fixes

- The agent installer now writes its log when run elevated, so a first install no longer finishes with no installer log to read.
- Downloading a log folder from a device now includes the log file the agent is still writing, which was previously left out of the archive.
- The desktop client no longer opens a second writer on its own log file for each remote control session, which could overwrite entries in that log.
- Remote control commands that report a result now wait for the remote device to answer before the viewer calls them a success. A clipboard write the device refused, or that a Quick Support session's view-only setting dropped, no longer shows as sent.
- A crafted sign-in link can no longer send a signed-in user to another site.
- Deleting a user now clears their pending invitations, so a leftover invitation can no longer delete an account that later took the same address.
- A technician can no longer join an assist code created in another tenant.
- A spent use-limited installer key no longer regains its allowance when its usage history ages out. A key whose history was already purged on an older server stays usable until you revoke or delete it.
- A download archive no longer includes symlinked subfolders, which also stops a folder that links back to itself from failing the download.
- A device download that fails partway through no longer leaves its temporary archive behind.

## Removals

None.

## Internal

- Log file sinks no longer use shared-writer mode. Each log file has a single writer process, so the cross-process mutex that mode exists to coordinate is only another way for a sink to fail open.
- A file log sink that fails to open now reports it to a ControlR.SelfLog.txt beside the log instead of falling silent with no explanation.
