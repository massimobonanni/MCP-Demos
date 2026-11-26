# Evil Helpdesk

## Overview

Evil Helpdesk is a planned, single-process laboratory for demonstrating MCP tool
security with synthetic helpdesk data.

> [!IMPORTANT]
> This includes the application baseline and in-memory state. MCP endpoints, authentication, and the
> dashboard are not implemented yet. Do not expose it to untrusted networks.

The baseline validates configuration at startup, serves a placeholder page and a
minimal `/health` endpoint, and publishes the synthetic fixture outside `wwwroot`.
The MCP ASP.NET Core package is pinned but is not yet wired into the application;
client compatibility remains to be verified.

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
not an authorization boundary or an exposed operator/MCP API. Future services
must perform policy checks, approval consumption, writes, history, and audit
together inside that transition. The store enforces fixture ticket scope and
immutable ticket content; authorization and profile/mode controls are not yet
implemented.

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
validated now; the corresponding demo behavior is not yet implemented.
State initialization and reset always use `Normal + Protected`; `InitialProfile`
is still a validated placeholder for future profile controls.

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

They cover the exact baseline, immutable snapshots, revisions, atomic reset,
stale-run isolation, concurrent commits, and rejected/failed transitions. Test
sources and outputs are excluded from the application and its publish output.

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
