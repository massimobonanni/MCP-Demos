# Evil Helpdesk

## Overview

Evil Helpdesk is a planned, single-process laboratory for demonstrating MCP tool
security with synthetic helpdesk data.

> [!IMPORTANT]
> This is only the application baseline. MCP endpoints, authentication, and the
> dashboard are not implemented yet. Do not expose it to untrusted networks.

The baseline validates configuration at startup, serves a placeholder page and a
minimal `/health` endpoint, and publishes the synthetic fixture outside `wwwroot`.
The MCP ASP.NET Core package is pinned but is not yet wired into the application;
client compatibility remains to be verified.

## Installation

Install the .NET 10 SDK. The repository's `global.json` selects the SDK. These
commands use Windows PowerShell path separators. From the repository root,
restore the pinned dependencies and build:

```powershell
dotnet restore .\src\MCP-Demos05-EvilHelpdesk\EvilHelpdesk.csproj --locked-mode
dotnet build .\src\MCP-Demos05-EvilHelpdesk\EvilHelpdesk.csproj --no-restore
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
$secrets | ConvertTo-Json -Compress | dotnet user-secrets set --project .\src\MCP-Demos05-EvilHelpdesk\EvilHelpdesk.csproj
Remove-Variable secrets
```

User Secrets is for development and does not encrypt its local store. In other
environments, provide the secrets through a protected configuration mechanism,
such as environment variables named `DemoSecurity__McpToken` and
`DemoSecurity__OperatorCredential`. Never commit credentials.

From the repository root, start the local profile:

```powershell
dotnet run --project .\src\MCP-Demos05-EvilHelpdesk
```

It listens on `http://127.0.0.1:5187`; `/health` is the liveness check. If the
port is occupied, choose another loopback port:

```powershell
dotnet run --project .\src\MCP-Demos05-EvilHelpdesk -- --urls http://127.0.0.1:5188
```

`AllowedHosts` defaults to `127.0.0.1`; other hosts must be configured
explicitly. `Demo:InitialProfile` accepts `Normal`, `PromptInjection`, or
`ToolPoisoning`. Permissive simulation is disabled by default; both durations
must be 1-3600 seconds, and audit capacity must be 1-10000. These settings are
validated now; the corresponding demo behavior is not yet implemented.

Publish the same project with:

```powershell
dotnet publish .\src\MCP-Demos05-EvilHelpdesk\EvilHelpdesk.csproj -c Release --no-restore
```

With PowerShell 7.5 or later, verify the published baseline:

```powershell
pwsh -File .\src\MCP-Demos05-EvilHelpdesk\tests\Verify-Baseline.ps1
```

## Class diagram

```mermaid
classDiagram
    class Program
    class DemoOptions
    class DemoSecurityOptions
    Program ..> DemoOptions : validates at startup
    Program ..> DemoSecurityOptions : validates at startup
```
