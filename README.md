<p style="text-align:center;">
  <img src=".github/media/controlr-logo-flat.png" alt="ControlR Logo" style="max-width:800px; width:100%; height:auto;" />
</p>

<a href="https://github.com/bitbound/ControlR/actions/workflows/test.yml"><img src="https://github.com/bitbound/ControlR/actions/workflows/test.yml/badge.svg" alt="Tests" hspace="4" vspace="4" /></a>
<a href="https://discord.gg/JWJmMPc72H"><img src="https://img.shields.io/discord/1245426111903699087?label=Discord&logo=discord&logoColor=white&color=7289DA" alt="Discord" hspace="4" vspace="4" /></a>
<a href="https://controlr.app"><img src="https://img.shields.io/badge/Website-controlr.app-2196F3?logo=googlechrome&logoColor=white" alt="Website" hspace="4" vspace="4" /></a>
<a href="https://docs.controlr.app"><img src="https://img.shields.io/badge/Documentation-docs.controlr.app-2196F3?logo=gitbook&logoColor=white" alt="Documentation" hspace="4" vspace="4" /></a>
[![Ask DeepWiki](https://deepwiki.com/badge.svg)](https://deepwiki.com/bitbound/ControlR)
<a href="https://github.com/bitbound/controlr-docs"><img src="https://img.shields.io/badge/Docs_Repo-GitHub-181712?logo=github&logoColor=white" alt="Docs Repo" hspace="4" vspace="4" /></a>
<a href="https://hub.docker.com/r/bitbound/controlr"><img src="https://img.shields.io/docker/pulls/bitbound/controlr?label=Docker&logo=docker&color=2496ED" alt="Docker Pulls" hspace="4" vspace="4" /></a>
<a href="https://github.com/bitbound/ControlR/discussions"><img src="https://img.shields.io/badge/Discussions-Join_the_conversation-2196F3?logo=github&logoColor=white" alt="Discussions" hspace="4" vspace="4" /></a>
<a href="https://github.com/users/bitbound/projects/1"><img src="https://img.shields.io/badge/Project_Board-Roadmap-2196F3?logo=github&logoColor=white" alt="Project Board" hspace="4" vspace="4" /></a>

## Quick Start: 

You can use either environment variables or Docker Secrets to supply sensitive values.  The docker-compose files for both methods are available in the [docker-compose](./docker-compose) folder.

### Using Environment Variables

```
wget https://raw.githubusercontent.com/bitbound/ControlR/main/docker-compose/docker-compose.yml
# Set environment variables for sensitive values or create a .env file
sudo docker compose up -d
```

### Using Docker Secrets

```
wget -O docker-compose.yml https://raw.githubusercontent.com/bitbound/ControlR/main/docker-compose/docker-compose-secrets.yml
# Create secret files and set appropriate permissions (chmod 600)
sudo docker compose up -d
```

You will need to supply sensitive values either via environment variables or Docker Secrets. Choose the method that works best for your setup and security requirements.

See [Docker Secrets](#docker-secrets) section below for more information on supplying sensitive values via Docker Secrets.

See the comments in the docker-compose files for additional configuration info.

Afterward, ControlR should be available on port 5120 (by default). Running `curl http://127.0.0.1:5120/health` should return "Healthy."

> **Important**: Please read the below section regarding [reverse proxy configuration](#reverse-proxy-configuration).

> **Also important**: Until ControlR reaches v1.0, there may be breaking changes between minor version increments.  Please read the release notes for each version before upgrading and follow any migration steps listed.

## Reverse Proxy Configuration:

Some ControlR features require [forwarded headers](https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/proxy-load-balancer). These concepts are not unique to ASP.NET Core, so it's important to understand them when self-hosting.

When using a reverse proxy, including Cloudflare proxying, the proxy IPs must be trusted by the service receiving the forwarded traffic. By default, ControlR will trust the Docker gateway IP. If `EnableCloudflareProxySupport` option is enabled, the [Cloudflare IP ranges](https://www.cloudflare.com/ips/) will automatically be trusted too.

Every proxy server IP needs to be added to the `X-Forwarded-For` header, creating a chain of all hops until it reaches the service that handles the request. Each proxy server in the chain needs to trust all IPs that came before it. When the request reaches the service, the header should have a complete chain of all proxy servers.

If you have another reverse proxy in front of Docker (e.g., Nginx, Caddy, etc.), it must trust the IPs of any proxies that came before it (e.g., Cloudflare). Likewise, your service in Docker (i.e., ControlR) must also trust the IP of your reverse proxy. If the reverse proxy is on the same machine as the service and is forwarding to localhost, the service will automatically trust it.

Additional proxy IPs can be added to the `KnownProxies` list in the docker-compose file.

If your service is guaranteed to only receive traffic from a trusted reverse proxy, you can set the environment variable `ControlR_AppOptions__EnableNetworkTrust` to `true`.  This will trust all IPs in the forwarded headers.  Only enable this if you are sure that untrusted clients cannot connect directly to your service.

If the public IP for your connected devices is not showing correctly, the problem is likely due to a misconfiguration here.  If `ControlR_Logging__LogLevel__Microsoft.AspNetCore.HttpOverrides` is set to `Debug`, you will see internal logs from Microsoft's `ForwardedHeadersMiddleware` showing the IP that isn't being trusted.

## Customer Desktop App Route Allowlist (Cloudflare Access and Similar Proxies)

If you front your server with a browser-authentication proxy, the customer desktop apps have no way to complete the proxy's login page, so the paths they call must bypass the proxy's authentication.

| Path | Transport | Purpose |
|------|-----------|---------|
| `/hubs/agent` | HTTP and WebSockets | SignalR connection between the agent and the server. Carries device registration, heartbeats, status updates, and command dispatch. |
| `/hubs/assist` | HTTP and WebSockets | SignalR connections for a Flash Assist session. Carries session creation, the consent request the customer answers in the app, and viewer presence. |
| `/relay` | WebSockets | Streams screen captures and delivers input events during a remote control session, for both the desktop client on a managed device and the Flash Assist app. |
| `/api/agent` | HTTP | REST endpoints called before anyone signs in: device registration and update metadata. |
| `/downloads` | HTTP | Agent bundles, installers, and `Version.txt` that the agent fetches when checking for and applying updates. |

Configure your proxy to bypass authentication for these prefixes. Every other path should stay protected, including the web UI, the viewer SignalR hub (`/hubs/viewer`), and the rest of the internal and V1 API surfaces.

## Server Configuration:

The environment variables for the server can be found in the [docker-compose.yml](./docker-compose/docker-compose.yml) file.  Follow the instructions at the top to supply sensitive values using environment variables and/or Docker Secrets.

## Docker Secrets

ControlR supports using Docker Secrets to supply sensitive configuration values. This is recommended for production deployments where you want to avoid storing sensitive data in environment variables.

### Using Docker Secrets

When using Docker Secrets, sensitive values are read from secret files mounted into the container rather than from environment variables. Each secret file name is used as the configuration key, and the value is the file's contents.

**To use Docker Secrets:**
1. Download the secrets configuration file: `wget https://raw.githubusercontent.com/bitbound/ControlR/main/docker-compose/docker-compose-secrets.yml`
2. Download the example secret files: `wget https://raw.githubusercontent.com/bitbound/ControlR/main/docker-compose/example-secrets/*`
3. Set appropriate permissions on secret files: `chmod 600 example-secrets/*`
4. Update the secret file contents with your actual values
5. Run: `sudo docker compose -f docker-compose-secrets.yml up -d`

### Using Environment Variables

For simpler setups or development environments, you can use environment variables instead of Docker Secrets.

**To use environment variables:**
1. Download the environment variables configuration file: `wget https://raw.githubusercontent.com/bitbound/ControlR/main/docker-compose/docker-compose.yml`
2. Set environment variables for all sensitive values (e.g., `ControlR_POSTGRES_USER`, `ControlR_POSTGRES_PASSWORD`)
3. Or create a `.env` file with the required variables
4. Run: `sudo docker compose up -d`

### ControlR-Specific Secrets

For ControlR, any environment variable beginning with `ControlR_` can be replaced with a similarly-named secret file, minus the "ControlR_" prefix.  

For example, if you create a secret file named `AppOptions__GitHubClientSecret`, it will override the `ControlR_AppOptions__GitHubClientSecret` environment variable.

> Note: The `ControlR_` prefix only applies to environment variables. ASP.NET Core strips the prefix when adding the key to its configuration builder.  It's not needed when supplying configuration keys via other methods, like JSON files or Docker Secrets.

This means you can supply values like:
- `AppOptions__MicrosoftClientSecret`
- `AppOptions__GitHubClientSecret`
- `AppOptions__SmtpPassword`
- `KeyProtectionOptions__CertificatePassword`

by creating corresponding secret files.

The file name on the host can be anything, but the file name inside the container must match the configuration key it is meant to override.

For more information, see the [Docker documentation on secrets](https://docs.docker.com/compose/how-tos/use-secrets/).

## Multi-tenancy

By default, the server is single-tenant, in the sense that there can only be one admin/tech/MSP tenant.  The first user created will be the server and tenant administrator, and subsequent accounts must be explicitly created by the tenant admin.  Customer devices can be organized using tags.

Setting `ControlR_AppOptions__EnablePublicRegistration` to `true` in the docker-compose file will allow anyone to create a new account on the server. A new tenant is created for each account created this way.

The database uses EF Core's [Global Query Filters](https://learn.microsoft.com/en-us/ef/core/querying/filters) feature to isolate tenant data (devices, users, etc.);

## Single Sign-On (OIDC)

ControlR can hand sign-in to any OpenID Connect provider, such as Microsoft Entra ID, Keycloak, Authentik, or Okta. One provider serves the whole instance.

### 1. Register ControlR at your provider

Create a confidential client (one with a client secret) and register this redirect URI: `https://your-controlr-host/signin-oidc`. Copy the authority URL, the client ID, and the client secret. The authority is the issuer base URL, for example `https://login.microsoftonline.com/<tenant-id>/v2.0` for Entra ID or `https://keycloak.example.com/realms/<realm>` for Keycloak, and the server must be able to reach it over HTTPS.

### 2. Point ControlR at it

Set these in the docker-compose file (or the matching keys in the `Oidc` section of appsettings) and restart:

```
ControlR_Oidc__Authority: "https://your-provider/..."
ControlR_Oidc__ClientId: "your-client-id"
ControlR_Oidc__ClientSecret: "your-client-secret"
```

The login page now shows a Single Sign-On button. Rename it with `Oidc:DisplayName`. On a brand-new instance the first account created, including through SSO, becomes the administrator. On an established instance, each person who signs in through the provider joins the existing tenant automatically. Public registration and invitations are disabled while single sign-on is enabled, so leave `EnablePublicRegistration` off.

### 3. Restrict sign-in to groups or roles (optional)

Set `Oidc:RequiredGroups` to the allowed values, and make sure the provider actually sends them:

- The claim must be a flat, top-level claim. `Oidc:GroupsClaim` names it and defaults to `groups`; set it to whatever your provider emits, such as `roles`. Nested claims like Keycloak's `realm_access.roles` need a provider-side mapper that flattens them.
- Some providers release membership only when a scope asks for it. Add that scope to `Oidc:Scopes`, which defaults to `openid profile email`. The server never guesses a membership scope for you.

Provider notes:

- **Entra ID:** add the groups optional claim (or app roles) in the app registration's token configuration. No extra scope is needed for membership. Keep `email` in the scope list so the sign-up form gets an address.
- **Keycloak:** add a client mapper that emits a flat `groups` claim (a realm-role mapper with claim name `groups` works), and add `groups` to `Oidc:Scopes`.
- **Other providers:** emit a flat membership claim, request whatever scope releases it, and point `Oidc:GroupsClaim` at the claim name.

An account outside the list is refused before it can create a user, and the sign-in page says why. If the provider reports that the account belongs to more groups than it can list, the refusal says that instead.

The list is checked when a person signs in. Someone already signed in keeps working until their session ends, which is at most `SignInSessionExpirationHours` (12 by default) and can be lowered for a stricter window. Removing their role later therefore takes effect by itself within that time. Deleting the user in ControlR revokes access on their next request instead, and works whatever the session timer says.

### SSO-only sign-in

Set `ControlR_AppOptions__DisableLocalAuth` to `true` to remove local passwords and passkeys, leaving the configured providers as the only interactive sign-in methods. If the provider becomes unreachable, set it back to `false` and restart.

## Agent OS Support:

### Windows 11 (x64, x86)

- Full remote control support

### macOS Apple Silicon

Tested on Mac Mini M4 and MacBook Air M1.

- Full remote control support
  - Controlling the login window is only possible after a user has logged in
- Experimental remote control via VNC (Apple Screen Sharing)

### macOS Intel (untested)

ControlR is untested on Intel Macs, but it should work similarly to Apple Silicon Macs.

### Linux AMD64 (latest LTS)

Tested on Fedora KDE, Ubuntu, Kubuntu, and Mint.

- Full remote control support on X11
  - On Ubuntu, you must enable X11 for the login screen
    - Edit `/etc/gdm3/custom.conf` and uncomment the line `WaylandEnable=false`, then reboot
- Full remote control on Wayland via XDG Desktop Portal
  - All dependencies should be preinstalled on the above distributions (except Mint, which is X11).
    - Manual installation: `sudo apt install libgstreamer1.0-0 gstreamer1.0-plugins-base gstreamer1.0-plugins-good`
  - Requires X11 to be used for the login/greeter screen
- Experimental remote control via VNC

### All Operating Systems
- Terminal uses embedded cross-platform PowerShell host

## Agent Log Locations

Agent logs can be streamed in real-time from the Remote Logs page, which can be found at `https://{server-url}/device-access/remote-logs?deviceId={device-id}`.  Please be sure to include relevant log files when reporting issues.

Logs for the agent and desktop client are detailed below. On Windows, the path depends on whether the app is running in Debug or Release mode. On macOS and Linux, the path depends on whether the app is running as root.

Every path below sits under a publisher directory, `{publisher}/{brand_name}`, which is `Bitbound/ControlR` for this project and the vendor's own names for a customized build. An agent already installed before that directory existed moves itself onto it during its next automatic update.

Under normal user circumstances, the main agent will run in Release mode as SYSTEM/root. For Mac and Linux, the desktop client will normally run as the user for the current GUI session.  For Windows, the desktop client runs as SYSTEM due to permissions required for capturing and controlling full-screen UAC prompts and the WinLogon desktop.

**Main Agent**
- **Windows**
  - Release: `C:\ProgramData\Bitbound\ControlR\{hostname}\Logs\ControlR.Agent\LogFile{date}.log`
  - Debug: `C:\ProgramData\Bitbound\ControlR\Debug\{hostname}\Logs\ControlR.Agent\LogFile{date}.log`
- **macOS / Linux**
  - Running as root: `/var/log/bitbound/controlr/{hostname}/ControlR.Agent/LogFile{date}.log`
  - Running as user: `~/.bitbound/controlr/logs/{hostname}/ControlR.Agent/LogFile{date}.log`

**Desktop Client**
- **Windows**
  - Release: `C:\ProgramData\Bitbound\ControlR\{instance}\{username}\DesktopClient\Logs\LogFile{date}.log`
  - Debug: `C:\ProgramData\Bitbound\ControlR\Debug\{instance}\{username}\DesktopClient\Logs\LogFile{date}.log`
  - `{username}` is the user signed in to the desktop session. It reads `System` while the machine is at the sign-in screen.
- **macOS / Linux**
  - Running as root: `/var/log/bitbound/controlr/{hostname}/ControlR.DesktopClient/LogFile{date}.log`
  - Running as user: `~/.bitbound/controlr/logs/{hostname}/ControlR.DesktopClient/LogFile{date}.log`

## Permissions

Permissions are implemented via a combination of role-based and resource-based authorization. When the first account is created, all roles are assigned. Subsequent accounts must be explicitly assigned roles.

To access a device, a user must have either the `DeviceSuperuser` role or a matching tag. Tags can be assigned to both users and devices to grant access.

Role Descriptions:

- `AgentInstaller`
  - Able to deploy/install the agent on new devices
- `DeviceSuperUser`
  - Able to access all devices
- `InstallerKeyManager`
  - Able to create and manage installer keys, which are used by the agent to register the device during installation
- `TenantAdministrator`
  - Able to manage users and permissions for the tenant
- `ServerAdministrator`
  - Able to manage and see stats for the server
  - This does not allow access to other tenants' devices or users

## API Spec

A .NET API client for ControlR is published with each release on NuGet: [ControlR.ApiClient](https://www.nuget.org/packages/ControlR.ApiClient/).

Additionally, an OpenAPI spec is created with each build of the server and committed to the repository.  It can be found [here](./ControlR.Web.Server/ControlR.Web.Server.json), or within the artifacts for each GitHub release.  You can use this file to generate API clients in any language.

While debugging, you can also browse the API at https://localhost:7033/scalar/ or https://localhost:7033/openapi/v1.json.

## Personal Access Tokens

Personal Access Tokens (PATs) allow you to authenticate with the ControlR API as your user account without using a username and password. They can be used for integrations, scripts, automation, and other scenarios where you need to authenticate programmatically.

To create a PAT, follow these steps:

1. Go to the **Access Tokens** page in the ControlR web interface.
2. Enter a friendly name for your token.
3. Click the **Create PAT** button.
4. Copy the generated token. **Make sure to store it securely**, as it will never be shown again.
5. Add the token to the `x-personal-token` header in your API requests.

## Logon Tokens
Logon Tokens are time-limited, single-use tokens that open an authenticated browser session for a **specific device**.

Use `/api/v1/logon-tokens/user` for an existing internal account. A caller can create a token for their own account, or for any account in the tenant when they hold `tenant.permissions.write`. The account is only a sign-in identity, and all authority in the session comes from the token's grants.

Use `/api/v1/logon-tokens/external` when the user comes from an external system and has no ControlR account. The server creates a transient guest account with no permissions, and the token's grants decide what the session can do.

A successful response includes the full URL, including the logon token, that can be opened in the browser to access the target device. Without explicit permissions, the token can only view the device.

Remember that the token is single-use, so the URL can only be accessed once.

## Remote Control Input

### On Desktop
- **Zoom**: Ctrl + Shift + Mouse Wheel

### On Mobile/Touch Devices
- **Zoom**: Pinch gesture
- **Right-Click**: Tap and hold
- **Click-and-Drag**: Tap and hold, then drag

## Metrics

Logs, traces, and metrics will be sent to the Aspire Dashboard container. The web interface is exposed on port 18888, and it's secured by the `aspireToken` value.

By default, the dashboard discards its telemetry whenever its container stops.  To keep it across restarts, uncomment the optional persistence settings in the `aspire` service of the docker-compose file.  They use the dashboard's `Resume` mode, which appends to a single database stored in the `aspire-dashboard-data` volume.  The dashboard is meant for development and short-term diagnostics rather than long-term storage, so keep an eye on that volume's size.  See [Aspire dashboard data persistence](https://aspire.dev/dashboard/data-persistence) for the details.

The dashboard also supports OpenIdConnect authentication. See their [readme](https://github.com/dotnet/aspire/tree/main/src/Aspire.Dashboard) for more information.

You can also add a connection string for Azure Monitor to see your data there. This can be used in combination with the Aspire Dashboard (OTLP) or on its own.


## VNC and Apple Screen Sharing (Experimental)

This is an experimental feature that allows you to control Mac and Linux devices using VNC.  The noVNC client is used for the front-end, and the connection is streamed via websockets through the ControlR server, to the agent, then to the VNC server on the device.

Since the connection to the VNC server is over localhost, you can configure the VNC server to bind to the loopback interface, so it's not exposed to the local network.

## Troubleshooting

### Agent or desktop client not starting or crashing instantly

- Check ControlR logs in the [Log Locations](#agent-log-locations) for any errors.
- Check `Event Viewer -> Windows Logs -> Application` for any .NET runtime errors related to ControlR.
- Check `Event Viewer -> Applications and Services -> Microsoft -> Windows -> CodeIntegrity -> Operational` for any code integrity violations that may be preventing the agent or desktop client from starting.
- Check `Event Viewer -> Applications and Services -> Microsoft -> Windows -> AppLocker -> EXE and DLL` for any AppLocker blocks that may be preventing the agent or desktop client from starting.

## Screenshots

![Login Screen](.assets/screenshots/login-screen.png)

![Device Grid](.assets/screenshots/device-grid.png)

![Device Overview](.assets/screenshots/device-overview.png)

![Remote Terminal](.assets/screenshots/remote-terminal.png)

![Session Select](.assets/screenshots/session-select.png)

![Chat (Desktop)](.assets/screenshots/chat-desktop.png)

![Chat (Web)](.assets/screenshots/chat-web.png)

![Remote File System](.assets/screenshots/file-system.png)
