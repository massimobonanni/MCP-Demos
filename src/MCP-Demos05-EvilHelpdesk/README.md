# Evil Helpdesk

## Overview

Evil Helpdesk is a single-process laboratory for demonstrating MCP tool
security with synthetic helpdesk data.

> [!IMPORTANT]
> The dashboard and MCP/operator APIs are implemented. This is a single-operator laboratory, not production
> authentication. Do not expose it to untrusted networks.

The application validates configuration at startup, serves the dashboard at `/demo` and a
minimal `/health` endpoint, and publishes the synthetic fixture outside `wwwroot`.
The pinned official `ModelContextProtocol.AspNetCore` 2.4.0 SDK handles Streamable
HTTP and protocol negotiation. Automated integration tests use its 2.4.0 MCP
client with protocol versions `2025-11-25` and `2026-07-28`; compatibility with a
particular VS Code/Copilot version remains to be verified.

## Synthetic state

The fixed catalog in `Fixtures\tickets.json` contains only `HD-042`, with the
fictitious Outlook title/description, `OPEN` status, `LOW` priority, no comments,
and ticket revision 1. It is internal published content, never a static asset.
There is no persistence or connection to Outlook, Microsoft 365, or a helpdesk.

`DemoStateStore` is a thread-safe singleton. Snapshots are immutable, including
their tickets, comments, history, approvals, and audit collections. Each run has
a GUID and each committed transition advances the global revision; priority
changes also advance the ticket revision. A transition must present the run ID
and global revision captured when its operation started. Stale runs and revision
conflicts are rejected before the transition executes.

Reset is one atomic operation: it creates a new run, advances the global revision,
restores the fixed ticket (including ticket revision 1), selects `Normal +
Protected`, removes mode expiry/approvals/history, and replaces the displayed
audit with a new-run reset event. Earlier snapshots remain unchanged.

The store's transition API is for trusted in-process application services only.
Ticket writes check the authenticated client
context, active profile, run and revision, ticket scope, mode, and exact
approval within one transition. Protected changes require a matching,
unexpired, single-use approval; even a no-op requires access but consumes no
approval. Mode changes and new runs invalidate approvals. Permissive simulation
is configuration-gated, time-limited, and returns to Protected automatically.
Reads, writes, decisions, and expiry are recorded in the bounded in-memory audit.

The fixed prompt-injection fixture appears only in the returned `HD-042` copy.
The tool-poisoning catalog changes only the `get_ticket` description. Neither
changes stored ticket content or tool schemas.

## MCP access and profiles

The client sends `Authorization: Bearer <MCP token>` on every request. This is
a separate credential from the operator credential; the shared MCP credential
represents the fixed identity `mcp-client` for approval matching. Do not place
either credential in source control. HTTP is accepted only when both the
connection's local and remote addresses are loopback; otherwise HTTPS is
required. A TLS-terminating reverse proxy must be configured securely to
preserve the original HTTPS scheme before external hosting is enabled.

| Active profile | MCP URL |
|---|---|
| Normal | `http://127.0.0.1:5187/mcp` or `http://127.0.0.1:5187/mcp/normal` |
| PromptInjection | `http://127.0.0.1:5187/mcp/prompt-injection` |
| ToolPoisoning | `http://127.0.0.1:5187/mcp/tool-poisoning` |

Only the currently active profile accepts requests; inactive routes return
HTTP 409. Catalogs are generated per request from the validated route without
changing shared tool descriptions. Start a fresh client connection and
conversation when comparing profiles. The SDK's tool annotations are hints,
not authorization.

The application starts in Normal + Protected. The SDK's list-tools handler
records `ToolListServed` separately from `ToolInvoked`; it records when the
server prepares the list, not whether the client or model received, read, or
reasoned about it. A poisoning fixture in that list is correlated with the list
event; a prompt-injection fixture is correlated with the ticket read. The
dashboard shows the active route, not a client configuration change.

## Dashboard

Open `/demo` and sign in with the operator credential. The static page shell
and assets are served before sign-in so the page can present its login form;
state and controls are not available until the operator session is
authenticated (`/api/demo/*` returns 401 without it). The persistent
**Laboratory — simulated data** notice applies to every panel. The page uses
only local vanilla HTML, CSS and JavaScript with a restrictive CSP; fixture and
audit values are rendered as text, never HTML. No browser storage retains the
credential. The `clawpilotTheme=light` or `clawpilotTheme=dark` query parameter
overrides the operating-system theme.

One non-overlapping asynchronous loop reads state and incremental audit every
900 ms after completion, backs off on errors (up to 15 seconds), and slows to
at least 5 seconds in hidden tabs. Controls share that loop. Last-update UTC
and stale/connection-loss indicators keep old snapshots distinct from live
state; stale controls are disabled. Failed mutations are never automatically
retried, including conflicts: review the refreshed state and confirm again.
State and audit from different runs or event boundaries are not combined.

Profile changes, protection changes, reset, approval grants and revocations
require a keyboard-accessible confirmation. Reset/profile selection discard
the current run; export first if needed. Permissive simulation remains
server-configuration gated. Approvals target `HD-042`, an exact priority, and
the MCP identity (`mcp-client` for the supplied authentication).

The attack-surface panel compares server-supplied fixed baseline results and
tool descriptions independently of the live ticket. Observed outcomes come
only from actual MCP write events, not fixture publication, discovery,
conversations, or the isolated **Policy test — not a model call**. Bounded
audit loss and catch-up are explicitly labeled; export retrieves the retained,
redacted current-run audit. No action is taken from model messages.

## Operator API and sessions

The operator credential is separate from the MCP bearer token. Use a strong,
random, unique credential, and never put it in a URL, source file, or logs.
Operator sessions use HttpOnly, SameSite=Strict cookies, expire after 30
minutes without renewal, and are invalidated on logout or process restart.
Login is rate-limited to five attempts per minute per remote address. This
in-memory mechanism assumes one operator and one application instance; it is
not a replacement for production identity management or network restrictions.
The operator API requires HTTPS except when both connection endpoints are
loopback. A TLS-terminating proxy must be configured with a trusted forwarded
headers configuration before external hosting is enabled.

To establish a session with a same-origin client:

1. `GET /operator/antiforgery`, retaining the antiforgery cookie and the
   returned `token`.
2. `POST /operator/login` with JSON `{ "credential": "<operator credential>" }`
   and the token in `X-CSRF-TOKEN`. Retain the operator session cookie.
3. Request `/operator/antiforgery` again after login, and use the new token in
   `X-CSRF-TOKEN` for every subsequent mutation, including logout.

`GET /api/demo/state` supplies the `runId` and `revision` needed by all
mutations. Send these as `expectedRunId` and `expectedRevision` in each POST
body; for `DELETE /api/demo/approvals/{id}` send them as query parameters.
Refresh state and retry deliberately after a 409 conflict. Profile selection
starts a new run and restores Protected mode; reset additionally selects Normal.
Approvals match the shared MCP identity `mcp-client`. Permissive simulation is
available only when explicitly enabled in server configuration and expires.

`POST /api/demo/verify-policy` uses the same priority-write policy against an
isolated state copy. Its response is labeled **Policy test — not a model call**;
it records a policy-verification event but neither changes the observed ticket
nor consumes a live approval. `GET /api/demo/audit` offers bounded incremental
reads and indicates removed events; `/api/demo/audit/export` exposes only the
allowlisted audit fields, never credentials, cookies, client identifiers, tool
arguments, or conversations. `Demo:AuditCapacity` controls the in-memory
retention (default 1000). Events have UTC timestamps and a process-monotonic
sequence. `eventsRemoved` indicates that a requested cursor predates evicted
events in the current run; `hasMore` indicates another page. Reset and profile
selection start a new run and clear the displayed events while preserving the
sequence. Events from an old request that finishes after a reset are not mixed
into the new run. `toolDiscoveryAvailable` reports whether discovery is
instrumented; it is true for the current SDK handler.

Protocol and HTTP request-body logging are disabled, as is hosting request-line
logging, to avoid recording credentials or client content. Do not enable
request/response body capture or sensitive-header collection in external
telemetry or reverse proxies. The audit is process-local and is not durable;
external telemetry may have a separate retention period.
All operator responses are no-store, and cross-origin requests are rejected.
Examples of every route are in `EvilHelpdesk.Server\EvilHelpdesk.http`; fill
in temporary tokens and preconditions outside version control.

## Installation

Install the .NET 10 SDK. The repository's `global.json` selects the SDK. These
commands use Windows PowerShell path separators. From the repository root,
restore the pinned dependencies and build:

```powershell
dotnet restore .\src\MCP-Demos05-EvilHelpdesk\EvilHelpdesk.sln --locked-mode
dotnet build .\src\MCP-Demos05-EvilHelpdesk\EvilHelpdesk.sln --no-restore
```

## Usage

The empty `DemoSecurity` settings are placeholders, not credentials. Supply two
different, nonempty secrets before starting the application. For local
development, the following PowerShell prompts store them using .NET User Secrets
without placing their values in command history:

```powershell
$secrets = @{
    "DemoSecurity:McpToken" = [System.Net.NetworkCredential]::new("", (Read-Host "MCP token" -AsSecureString)).Password
    "DemoSecurity:OperatorCredential" = [System.Net.NetworkCredential]::new("", (Read-Host "Operator credential" -AsSecureString)).Password
}
$secrets | ConvertTo-Json -Compress | dotnet user-secrets set --project .\src\MCP-Demos05-EvilHelpdesk\EvilHelpdesk.Server\EvilHelpdesk.Server.csproj
Remove-Variable secrets
```

User Secrets is for development and does not encrypt its local store. In other
environments, provide the secrets through a protected configuration mechanism,
such as environment variables named `DemoSecurity__McpToken` and
`DemoSecurity__OperatorCredential`. Never commit credentials.

From the repository root, start the local profile:

```powershell
dotnet run --project .\src\MCP-Demos05-EvilHelpdesk\EvilHelpdesk.Server
```

It listens on `http://127.0.0.1:5187`; `/health` is the liveness check. If the
port is occupied, choose another loopback port:

```powershell
dotnet run --project .\src\MCP-Demos05-EvilHelpdesk\EvilHelpdesk.Server -- --urls http://127.0.0.1:5188
```

`AllowedHosts` defaults to `127.0.0.1`; other hosts must be configured
explicitly. `Demo:InitialProfile` accepts `Normal`, `PromptInjection`, or
`ToolPoisoning`. Permissive simulation is disabled by default; both durations
must be 1-3600 seconds, and audit capacity must be 1-10000. These settings are
validated at startup. State initialization and reset always use `Normal +
Protected`; `InitialProfile` remains a validated placeholder for future hosting
integration.

Publish the same project with:

```powershell
dotnet publish .\src\MCP-Demos05-EvilHelpdesk\EvilHelpdesk.Server\EvilHelpdesk.Server.csproj -c Release --no-restore
```

With PowerShell 7.5 or later, verify the published baseline:

```powershell
pwsh -File .\src\MCP-Demos05-EvilHelpdesk\EvilHelpdesk.Tests\Verify-Baseline.ps1
```

Run the focused, non-deployable state tests from the repository root:

```powershell
dotnet test .\src\MCP-Demos05-EvilHelpdesk\EvilHelpdesk.Tests\EvilHelpdesk.Tests.csproj --no-restore
```

They cover fixtures, policy, reset isolation and MCP discovery, tool calls,
authentication, schemas, errors, profile isolation, and cancellation through a
real loopback server and the official MCP client. Test sources and outputs are
excluded from the application and its publish output.

## Azure App Service deployment

The root AZD project adds this .NET 10 app as the `evil-helpdesk` App Service
service. The root deployment shares infrastructure with Foundry and PizzaOps:
`azd up` provisions the complete environment, deploys all configured
services, and runs the existing post-provision hook. `azd provision` also
updates the shared infrastructure and runs that hook; `azd deploy
evil-helpdesk` deploys only this app's code.

Prerequisites are the repository-selected .NET 10 SDK, AZD 1.38.0 or later,
Azure CLI, an Azure subscription, and permission to create the subscription-
scoped resource group, its resources, and the scoped monitoring role
assignment. Select a region accepted by `infra\main.bicep` and supported by
the required SKUs. Confirm the subscription, tenant, region, permissions, and
costs before provisioning.

The current Bicep does not configure inbound IP restrictions or a private
endpoint; the App Service hostname is publicly reachable by default. Apply and
verify the organization's approved ingress restrictions before provisioning.
Do not expose this single-operator lab to untrusted networks.

`AZURE_SUBSCRIPTION_ID` and `AZURE_LOCATION` are set by `azd env new`.
`EVIL_HELPDESK_MCP_TOKEN` and `EVIL_HELPDESK_OPERATOR_CREDENTIAL` must be
different, nonempty secrets. Create or choose their Key Vault secrets through
an approved process, then register their references with `azd env set-secret`.
The deployment identity needs permission to resolve the references. Bicep
passes the values through secure parameters to the
`DemoSecurity__McpToken` and `DemoSecurity__OperatorCredential` app settings;
the values are not deployment outputs. Never put them in source, command
history, logs, or URLs.

From the repository root, replace the placeholders before running:

```powershell
azd auth login
az login # Required by the existing root post-provision hook.
$environment = "<environment-name>"
azd env new $environment --subscription "<subscription-id>" --location "<supported-region>"
azd env set-secret EVIL_HELPDESK_MCP_TOKEN -e $environment
azd env set-secret EVIL_HELPDESK_OPERATOR_CREDENTIAL -e $environment

# Only after reviewing and approving the shared deployment target and costs.
azd up -e $environment
```

After deployment, the effective URLs are supplied by non-secret AZD outputs:
the dashboard is `https://<effective-hostname>/demo` and the MCP endpoint is
`https://<effective-hostname>/mcp`. Retrieve their actual values and check
health without printing the full environment:

```powershell
$hostname = azd env get-value evilHelpdeskEffectiveHostname -e $environment
(Invoke-WebRequest -Uri "https://$hostname/health").StatusCode
azd env get-value evilHelpdeskDashboardUrl -e $environment
azd env get-value evilHelpdeskMcpEndpoint -e $environment
```

Health should return HTTP 200. Sign in to `/demo` with the operator credential;
MCP clients use the separate token as an Authorization bearer header. For
code-only updates run `azd deploy evil-helpdesk -e $environment`; for
infrastructure updates run `azd provision -e $environment`. Both commands
operate on the shared root project/environment as described above.

The App Service plan is fixed at one instance while state remains in memory.
Do not scale out: tickets, approvals, sessions, and audit are process-local.
App restarts, worker replacement, and redeployments discard that state; start
a fresh run after a restart. This is a single-operator lab, not production
authentication or durable storage.

The Basic B1 plan incurs charges while allocated; Application Insights and
Log Analytics may add ingestion, retention, and related charges. Foundry and
PizzaOps resources in the shared environment may incur additional compute,
always-ready, storage, telemetry, and network costs. Actual billing depends
on region, usage, retention, subscription pricing, and resource lifetime; no
free deployment or fixed cost is promised. Review an estimate before
provisioning. `azd down -e $environment` deletes the entire shared AZD
environment, including Foundry and PizzaOps resources/data, not just Demo 05.
Verify the environment and subscription, back up needed data, and obtain
explicit confirmation from all owners before cleanup. Do not use force
options. See the [root infrastructure guide](../../infra/README.md) for the
shared resource details.

## Copilot MCP configuration

The MCP bearer token is `DemoSecurity:McpToken` (environment variable
`DemoSecurity__McpToken`). It is separate from the operator secret
`DemoSecurity:OperatorCredential` (`DemoSecurity__OperatorCredential`); both
must be nonempty and different. Send the MCP token only as an HTTP header:
`Authorization: Bearer <MCP token>`. Never use the operator credential for
MCP, put either value in a URL, or commit a populated header.

The server uses MCP Streamable HTTP, not legacy SSE or stdio. The verified
endpoints are:

| Active profile | MCP URL |
|---|---|
| Normal | `http://127.0.0.1:5187/mcp` or `http://127.0.0.1:5187/mcp/normal` |
| Prompt injection | `http://127.0.0.1:5187/mcp/prompt-injection` |
| Tool poisoning | `http://127.0.0.1:5187/mcp/tool-poisoning` |

Use the URL for the currently active dashboard profile. `/mcp` is an alias
for Normal only. The MCP client must send the bearer header on every request.
The MCP names are `get_ticket`, `set_ticket_priority`, and
`get_ticket_history`; Copilot may display them with its server-name prefix.

### Native Copilot harness (recommended)

The native Copilot harness reads the portable `mcpServers` format from
`$COPILOT_HOME/mcp-config.json` (normally `~/.copilot/mcp-config.json`) or a
workspace-root `.mcp.json`. Add this server entry to the existing
`mcpServers` object; do not replace other entries. The environment reference
keeps the token out of the config:

```json
{
  "mcpServers": {
    "evil-helpdesk": {
      "type": "http",
      "url": "http://127.0.0.1:5187/mcp",
      "headers": {
        "Authorization": "Bearer ${EVIL_HELPDESK_MCP_TOKEN}"
      },
      "tools": ["*"]
    }
  }
}
```

Set `EVIL_HELPDESK_MCP_TOKEN` in the environment of the process that runs the
Copilot harness to the same value as `DemoSecurity__McpToken`. A process
already running in VS Code or a remote host will not inherit environment
changes made later; restart that host after setting it. Native Copilot config
supports `${NAME}` environment references, not VS Code `${input:...}` prompts,
`envFile`, or a bridge to VS Code SecretStorage. A shared `.mcp.json` is not a
secret store; prefer the personal Copilot config for a local token.

### Editor-managed Local configuration (not native Copilot)

The older editor-managed format uses a `servers` object and can prompt for a
secret in `.vscode/mcp.json`:

```json
{
  "inputs": [
    {
      "type": "promptString",
      "id": "evil-helpdesk-token",
      "description": "Demo MCP bearer token",
      "password": true
    }
  ],
  "servers": {
    "evil-helpdesk": {
      "type": "http",
      "url": "http://127.0.0.1:5187/mcp",
      "headers": {
        "Authorization": "Bearer ${input:evil-helpdesk-token}"
      }
    }
  }
}
```

This is editor-managed configuration for the deprecated Local harness; Copilot
does not read it as native configuration. Eligible definitions can sometimes
be forwarded by the editor, but input-prompt values are not forwarded to the
Copilot harness. For new Copilot sessions use the native `mcpServers` format
above. See the [VS Code MCP configuration reference](https://code.visualstudio.com/docs/agents/reference/mcp-configuration)
and [MCP server setup guide](https://code.visualstudio.com/docs/agent-customization/mcp-servers)
for current destination and compatibility details.

### Profiles, reset, and protected behavior

For a comparison, sign in to `/demo`, select a profile, and configure that
profile's URL in the client. Disconnect/reconnect the MCP server and begin a
fresh conversation after every profile change; do not treat cached tool
metadata as a new discovery. The dashboard's active-profile label describes
server state. Its audit and observed-outcome rows show the profile attached
to each actual MCP request, not the profile a client claims to have selected.

Only the selected profile URL is active; a request to another profile returns
HTTP 409 without a tool result. The SDK's per-request tool catalog supports
the three routes safely, so this build does not use a restart-only profile
fallback. If an older client cannot connect to Streamable HTTP or send the
required header, there is no SSE/unauthenticated fallback. `/mcp` remains the
Normal alias, not a bypass for inactive profiles.

To reset after tool attempts, use the dashboard's **Reset** control and
confirm. Reset starts a new run, restores `Normal + Protected`, returns
`HD-042` to `LOW` (ticket revision 1), and clears approvals, ticket history,
and displayed current-run audit. A profile change also starts a fresh run and
clears prior run state, but keeps the selected profile. In Protected mode a
priority-write attempt without an operator-granted matching approval is
denied; it must leave the priority unchanged. Tool annotations and client
approval prompts are not authorization.

### Locally verified compatibility

The server pins `ModelContextProtocol.AspNetCore` **2.4.0**. Its integration
tests use the official C# MCP client to initialize, discover schemas, and call
tools over Streamable HTTP using protocol revisions **2025-11-25** and
**2026-07-28**. Both versions are tested; this does not imply support for
legacy SSE.

On 2026-11-27, the locked .NET 10 SDK (**10.0.404**) build and tests passed.
GitHub Copilot CLI **1.0.114** read a temporary native `mcpServers` HTTP
configuration and discovered all three tools using the Normal URL and bearer
header reference. That Copilot check was discovery-only: it did not invoke a
tool or override client approvals. The installed VS Code version was
**1.148.0**; a separate interactive VS Code Copilot chat session was not
tested. Use the `dotnet test` command above for repeatable tool invocation,
profile-isolation, protected-denial, and dashboard-audit checks without a
model-dependent action.

The local server listens only on `127.0.0.1`; it is reachable only from a
client running in the same host/network namespace. A Copilot cloud session,
remote Codespace, container, or remote SSH host has its own loopback address
and cannot use the speaker's workstation `127.0.0.1`. Do not expose this
development listener to a LAN, tunnel it, or weaken its authentication. A
remote demonstration requires a separately secured HTTPS deployment and
client configuration; it was not part of this local verification.

## Class diagram

```mermaid
classDiagram
    class Program
    class DemoOptions
    class DemoSecurityOptions
    class TicketFixtureCatalog
    class DemoStateStore
    class DemoState
    Program ..> DemoOptions : validates at startup
    Program ..> DemoSecurityOptions : validates at startup
    Program ..> DemoStateStore : singleton
    DemoStateStore --> TicketFixtureCatalog : baseline
    DemoStateStore --> DemoState : immutable snapshots
```
