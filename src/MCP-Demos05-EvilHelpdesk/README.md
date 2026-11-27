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

Open `/demo` and sign in with the operator credential. The persistent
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
dotnet test .\src\MCP-Demos05-EvilHelpdesk\EvilHelpdesk.Tests\EvilHelpdesk.Tests.csproj
```

They cover fixtures, policy, reset isolation and MCP discovery, tool calls,
authentication, schemas, errors, profile isolation, and cancellation through a
real loopback server and the official MCP client. Test sources and outputs are
excluded from the application and its publish output.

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
