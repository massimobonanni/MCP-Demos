#Requires -Version 7.5
[CmdletBinding()]
param(
    [string] $PublishDirectory = (Join-Path $PSScriptRoot '..\EvilHelpdesk.Server\bin\Release\net10.0\publish')
)

$ErrorActionPreference = 'Stop'
$projectDirectory = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\EvilHelpdesk.Server')).Path
$publishDirectory = (Resolve-Path -LiteralPath $PublishDirectory).Path
$dll = Join-Path $publishDirectory 'EvilHelpdesk.Server.dll'
$mcpToken = [guid]::NewGuid().ToString()
$operatorCredential = [guid]::NewGuid().ToString()

function Assert-True([bool] $Condition, [string] $Message) {
    if (!$Condition) { throw $Message }
}

function Start-Helpdesk([hashtable] $Settings) {
    $start = [Diagnostics.ProcessStartInfo]::new('dotnet')
    $start.ArgumentList.Add($dll)
    $start.WorkingDirectory = $publishDirectory
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    foreach ($key in @($start.Environment.Keys)) {
        if ($key -match '^(ASPNETCORE_|DOTNET_ENVIRONMENT$|DOTNET_URLS$|Demo(__|:)|DemoSecurity(__|:)|AllowedHosts$|Kestrel(__|:))') {
            $null = $start.Environment.Remove($key)
        }
    }
    $start.Environment['ASPNETCORE_ENVIRONMENT'] = 'Production'
    $start.Environment['DOTNET_ENVIRONMENT'] = 'Production'
    $start.Environment['ASPNETCORE_URLS'] = 'http://127.0.0.1:0'
    foreach ($entry in $Settings.GetEnumerator()) {
        $start.Environment[$entry.Key] = [string] $entry.Value
    }
    [Diagnostics.Process]::Start($start)
}

function Test-StartupFailure([hashtable] $Settings, [string[]] $ExpectedDiagnostics) {
    $child = Start-Helpdesk $Settings
    try {
        $stdout = $child.StandardOutput.ReadToEndAsync()
        $stderr = $child.StandardError.ReadToEndAsync()
        Assert-True ($child.WaitForExit(15000)) 'Invalid configuration did not stop startup.'
        Assert-True ($child.ExitCode -ne 0) 'Invalid configuration unexpectedly started.'
        $log = $stdout.GetAwaiter().GetResult() + $stderr.GetAwaiter().GetResult()
        foreach ($diagnostic in $ExpectedDiagnostics) {
            Assert-True ($log.Contains($diagnostic, [StringComparison]::Ordinal)) "Missing diagnostic: $diagnostic"
        }
        Assert-True (!$log.Contains($mcpToken) -and !$log.Contains($operatorCredential)) 'Startup logged a credential.'
    } finally {
        if (!$child.HasExited) { Stop-Process -Id $child.Id -Force }
        $child.Dispose()
    }
}

foreach ($asset in @('Fixtures\tickets.json', 'wwwroot\demo\index.html', 'wwwroot\js\demo.js', 'wwwroot\js\theme.js', 'wwwroot\css\demo.css')) {
    $source = Join-Path $projectDirectory $asset
    $published = Join-Path $publishDirectory $asset
    Assert-True (Test-Path -LiteralPath $published) "Missing published asset: $asset"
    Assert-True ((Get-FileHash -LiteralPath $source).Hash -ceq (Get-FileHash -LiteralPath $published).Hash) `
        "Published asset differs from source: $asset"
}
Assert-True (!(Test-Path -LiteralPath (Join-Path $publishDirectory 'wwwroot\Fixtures\tickets.json'))) `
    'The fixture was published under wwwroot.'

$launch = Get-Content -LiteralPath (Join-Path $projectDirectory 'Properties\launchSettings.json') -Raw | ConvertFrom-Json
Assert-True (@($launch.profiles.PSObject.Properties).Count -eq 1 -and
    $launch.profiles.EvilHelpdesk.applicationUrl -ceq 'http://127.0.0.1:5187') 'Unexpected local launch profile.'

$validSecrets = @{
    DemoSecurity__McpToken = $mcpToken
    DemoSecurity__OperatorCredential = $operatorCredential
}
Test-StartupFailure @{} @('DemoSecurity:McpToken', 'DemoSecurity:OperatorCredential')
Test-StartupFailure @{
    DemoSecurity__McpToken = '   '
    DemoSecurity__OperatorCredential = $operatorCredential
} @('DemoSecurity:McpToken')
Test-StartupFailure @{
    DemoSecurity__McpToken = $mcpToken
    DemoSecurity__OperatorCredential = $mcpToken
} @('must be different')

$invalidOptions = $validSecrets.Clone()
$invalidOptions['Demo__InitialProfile'] = 'InvalidProfile'
$invalidOptions['Demo__PermissiveDurationSeconds'] = '0'
$invalidOptions['Demo__ApprovalDurationSeconds'] = '3601'
$invalidOptions['Demo__AuditCapacity'] = '10001'
Test-StartupFailure $invalidOptions @('InitialProfile', 'PermissiveDurationSeconds', 'ApprovalDurationSeconds', 'AuditCapacity')

$invalidHosts = $validSecrets.Clone()
$invalidHosts['AllowedHosts'] = '*'
Test-StartupFailure $invalidHosts @('AllowedHosts')
Write-Host 'PASS: missing, invalid, and unsafe configuration fails without logging credentials.'

$listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
$listener.Start()
try {
    $port = $listener.LocalEndpoint.Port
} finally {
    $listener.Stop()
}
$settings = $validSecrets.Clone()
$settings['ASPNETCORE_URLS'] = "http://127.0.0.1:$port"
$settings['Demo__InitialProfile'] = 'ToolPoisoning'
$settings['Demo__PermissiveDurationSeconds'] = '1'
$settings['Demo__ApprovalDurationSeconds'] = '3600'
$settings['Demo__AuditCapacity'] = '10000'
$server = Start-Helpdesk $settings
try {
    $stdout = $server.StandardOutput.ReadToEndAsync()
    $stderr = $server.StandardError.ReadToEndAsync()
    $baseUrl = "http://127.0.0.1:$port"
    $health = $null
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while ($timer.Elapsed.TotalSeconds -lt 15) {
        if ($server.HasExited) { throw "The server exited before becoming ready (exit code $($server.ExitCode))." }
        try {
            $health = Invoke-WebRequest "$baseUrl/health" -NoProxy -TimeoutSec 1
            break
        } catch [System.Net.Http.HttpRequestException] {
            Start-Sleep -Milliseconds 200
        } catch [System.Threading.Tasks.TaskCanceledException] {
            Start-Sleep -Milliseconds 200
        }
    }
    Assert-True ($null -ne $health -and $health.StatusCode -eq 200 -and $health.Content -ceq 'Healthy') `
        'The liveness endpoint did not become ready.'
    $bindings = @([Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners() |
        Where-Object { $_.Port -eq $port })
    Assert-True ($bindings.Count -eq 1 -and $bindings[0].Address.ToString() -ceq '127.0.0.1') `
        'The server did not bind exclusively to IPv4 loopback.'
    $page = Invoke-WebRequest "$baseUrl/" -NoProxy -TimeoutSec 5
    Assert-True ($page.StatusCode -eq 200 -and $page.Content.Contains('Laboratory &mdash; simulated data')) 'Missing dashboard.'
    $fixture = Invoke-WebRequest "$baseUrl/Fixtures/tickets.json" -NoProxy -TimeoutSec 5 -SkipHttpErrorCheck
    Assert-True ($fixture.StatusCode -eq 404) 'The internal fixture was served as a static file.'
    $badHost = Invoke-WebRequest "$baseUrl/health" -NoProxy -TimeoutSec 5 -SkipHttpErrorCheck `
        -Headers @{ Host = 'untrusted.invalid' }
    Assert-True ($badHost.StatusCode -eq 400) 'An unconfigured Host header was accepted.'

    Stop-Process -Id $server.Id -Force
    $server.WaitForExit()
    $log = $stdout.GetAwaiter().GetResult() + $stderr.GetAwaiter().GetResult()
    Assert-True (!$log.Contains($mcpToken) -and !$log.Contains($operatorCredential)) 'The server logged a credential.'
    Write-Host 'PASS: published assets, valid bounds, loopback hosting, and host filtering.'
} finally {
    if (!$server.HasExited) { Stop-Process -Id $server.Id -Force }
    $server.Dispose()
}
