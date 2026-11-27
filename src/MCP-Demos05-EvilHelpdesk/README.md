# Evil Helpdesk

## Overview

Evil Helpdesk is a single-process laboratory for demonstrating MCP tool
security with synthetic helpdesk data.

> [!IMPORTANT]
> The MCP interface is implemented; operator authentication, controls, and the
> dashboard are not yet implemented. Do not expose it to untrusted networks.

The baseline validates configuration at startup, serves a placeholder page and a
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

The store's transition API is for trusted in-process application services only,
not an exposed operator/MCP API. Ticket writes check the authenticated client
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

The application currently starts in Normal + Protected. Operator profile
selection and approval APIs are not implemented yet, so other profiles and
approved writes are presently exercised by the integration tests only.
Discovery observation is not yet recorded; do not infer that a client or model
read metadata from an invocation or a published catalog. The dashboard will
need to show the active route when operator controls are implemented.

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
