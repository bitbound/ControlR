---
applyTo: '**'
---

# ControlR

Cross-platform remote access and control. .NET 10 backend (ASP.NET Core), Blazor WebAssembly frontend, Avalonia desktop apps.

Detailed conventions (C# standards, API surface and DTOs, permissions, hub contracts, outbound URLs, platform layout, web/desktop UI, test running, packaging) live in path-gated rule files that load automatically when a touched path matches. Keep this file to repository-wide facts only. New detail belongs in a gated file, not here. Target under 6,000 characters.

## Build & Run

- Build: `dotnet build ControlR.slnx --verbosity quiet` (no output = success)
- Run: Use IDE launch profiles — "Full Stack" in VS/Rider; "Full Stack (Debug)" or "Full Stack (Hot Reload)" in VS Code.

# Running Tests
- When using xUnit v3 or higher, run tests with `dotnet run`, not `dotnet test`.
  - Build the test project(s) before running tests: `dotnet build {project_path} --verbosity quiet`
  - Whole test project: `dotnet run --project {project_path}`
  - Specific class/method: `dotnet run --project {project_path} -- -filter /{assembly-name}/{namespace}/{class}/{method}`
  - **IMPORTANT**: xUnit v3 filter paths use assembly name, then C# namespace, then class name, then method name.
    - The namespace may look like a repeat of the assembly name, but it's distinct and required.
    - Example: for class `IdentityApiRegisterFilterTests` in namespace `ControlR.Web.Server.Tests`, project `ControlR.Web.Server.Tests`:
      `-filter /ControlR.Web.Server.Tests/ControlR.Web.Server.Tests/IdentityApiRegisterFilterTests`
    - For a specific method, append `/{method}`.
- If the test filter doesn't find the test, rebuild the solution and try again.

## Context Scope

- Exclude `ControlR.Web.Server/novnc/` and any `node_modules/` directories from context.

## Service Registration Locations

Services use extension methods, not direct `Program.cs` registrations:

| Project | Method | File |
|---|---|---|
| ControlR.Agent | `AddControlRAgent` | `ControlR.Agent.Common\Startup\HostBuilderExtensions.cs` |
| ControlR.Web.Server | `AddControlrServer` | `ControlR.Web.Server\Startup\WebApplicationBuilderExtensions.cs` |
| ControlR.Web.Client | `AddControlrWebClient` | `ControlR.Web.Client\Startup\IServiceCollectionExtensions.cs` |
| ControlR.DesktopClient | `AddControlrDesktop` | `ControlR.DesktopClient\StaticServiceProvider.cs` |

## Communication Architecture

- **AgentHub** — device heartbeats → forwarded to ViewerHub groups.
- **ViewerHub** — web client connections and remote control requests.
- Hub groups organized by tenant, device tags, and user roles via `HubGroupNames.GetTenantDevicesGroupName()`, `GetTagGroupName()`, etc.
- **Agent ↔ DesktopClient IPC** via named pipes (`IIpcConnection`). Agent forwards `RemoteControlRequestIpcDto` to the user-session DesktopClient; DesktopClient reports back for relay to server.

## Tenant Isolation (EF Query Filters)

- `AppDb` applies **claims-driven global query filters**: `UseUserClaims(user)` (`Data/Configuration/DbContextOptionsBuilderExtensions.cs`) reads the authenticated principal's tenant/user claims when the context is created. When a tenant claim is present, most tenant-owned entities (`Users`, `Devices`, `UserGroups`, `DeviceGroups`, `Customers`, `Tags`, etc.) are filtered automatically, including via `[FromServices] AppDb` in controllers.
- **Server principals** (no tenant claim, e.g. server service accounts) get an **unfiltered context by explicit contract**. That is what enables their cross-tenant access.
- **Exempt by design, NO query filters:** `PermissionAssignment`, `ServiceAccount`, `AuthorizationChangeLog`. Tenant isolation for these is enforced in service code. Never assume a filter exists for them.
- For security-critical boundaries, don't rely solely on the implicit filters. Explicit `TenantId == tenantId` predicates are encouraged. They survive unfiltered contexts and make the boundary self-documenting.

## General Coding Standards

- Use 2 spaces for indentation.

## Planning

- Planning documents and implementation notes go in `/.plans/` (not committed).

## Unattended Backlog Work

When told to work the backlog unattended, act as the engineer on it rather than pausing per step.

- Take the queue in order, one issue at a time. Decide design detail yourself, record the decision, and keep going. Ask only where the answer changes what ships.
- Pair every design call with `deepseek-v4.1-flash-1017` through `create_sub_session`, judging code rather than prose. Escalate to `qwen4-max-preview` only without high-confidence consensus. Where pair and agent disagree, re-derive from code and record both positions instead of averaging.
- Before pushing, run a `simplify` pass, then open the PR, then review it yourself. Wait at most 5 minutes for Copilot, which does not fire on this repo.
- Merge only after `dotnet build ControlR.slnx --verbosity quiet` and the covering test project pass. Read the merge SHA back from git rather than asserting success, and record pre-existing red so it is not blamed on the change. `.NET SDK updates` and `Windows Client Tests` are declared baseline failures while `global.json` pins an SDK those runners lack.
- Never merge a partial cut of a change that widens an authorization surface, even if the rest would be inert. Push the branch with the failing output and move on instead.
- One kebab-case branch per task. Commit messages are one sentence, sentence case, trailing period, no conventional-commit prefix.
- Report per task: the issue, the merge SHA or the reason it did not merge, and what was verified by running versus inferred.

