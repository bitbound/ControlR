## Breaking Changes

- Agent, desktop client, and Assist files now live under a publisher directory, for example `C:\Program Files\Bitbound\ControlR`. No action is needed, because an existing install moves itself during its next automatic update. Old logs stay where they are.

## Enhancements

- Single sign-on can now restrict who is allowed to sign in, for the OpenID Connect provider only. `OidcRequiredGroups` lists the permitted groups, and `OidcGroupsClaim` names the claim your identity provider uses for membership, so a provider that calls it `roles` or `appRoles` no longer needs a provider-side mapper that renames it. `OidcScopes` lists the OAuth scopes the server asks the provider for. The server does not add a membership scope for you, so an authority that releases membership only on a requested scope needs that scope added there. Entra ID releases the membership claim from the app registration's optional-claim setting and needs no scope beyond the base `openid` scope for membership. `profile` and `email` still must be requested for the sign-up form. An account outside the list is refused before it can create a user, and a refusal now says why on the sign-in page.
- Flash Assist now ships a download for Windows, macOS, and Linux. The Flash Assist page shows the link for the customer's platform so a technician can send it.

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
