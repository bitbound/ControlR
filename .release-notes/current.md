## Breaking Changes

- Agent, desktop client, and Assist files now live under a publisher directory, for example `C:\Program Files\Bitbound\ControlR`. No action is needed, because an existing install moves itself during its next automatic update. Old logs stay where they are.

## Enhancements

- Single sign-on through any OpenID Connect provider, optionally limited to an allow-list of groups or roles, with refused accounts told why on the sign-in page.
- Flash Assist now ships a download for Windows, macOS, and Linux. The Flash Assist page shows the link for the customer's platform so a technician can send it.
- Browser sign-ins now end after 12 hours by default, so an account you remove from your identity provider stops working instead of staying signed in.

## Fixes

- The agent installer now writes its log when run elevated, so a first install no longer finishes with no installer log to read.
- Downloading a log folder from a device now includes the log file the agent is still writing, which was previously left out of the archive.
- The desktop client no longer opens a second writer on its own log file for each remote control session, which could overwrite entries in that log.
- Remote control commands that report a result now wait for the remote device to answer before the viewer calls them a success. A clipboard write the device refused, or that a Quick Support session's view-only setting dropped, no longer shows as sent.

## Removals

None.

## Internal

- Log file sinks no longer use shared-writer mode. Each log file has a single writer process, so the cross-process mutex that mode exists to coordinate is only another way for a sink to fail open.
- A file log sink that fails to open now reports it to a ControlR.SelfLog.txt beside the log instead of falling silent with no explanation.
