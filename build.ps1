<#
.SYNOPSIS
    Build and test wslc-agent, the same steps CI runs.
.DESCRIPTION
    Restores, builds WslcAgent.slnx and the plugins under plugin\, and runs
    the tests. Works from any
    current directory. Use -NoTest to build only and -Configuration Release
    to match CI exactly. -NoClient leaves out the MAUI client (Windows and
    Android), which needs the MAUI workloads: it builds and tests the agent,
    its web UI, the tray and the tests, as CI's quick build does, and no
    plugin; the client
    has a CI build of its own (.github/workflows/client.yml).
.EXAMPLE
    .\build.ps1
.EXAMPLE
    .\build.ps1 -Configuration Release
.EXAMPLE
    .\build.ps1 -Configuration Release -NoClient
#>
param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Debug",
    [switch]$NoTest,
    [switch]$NoClient
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $RepoRoot
. (Join-Path $RepoRoot "packaging\Packaging.ps1")

# The whole solution; without the client, the projects that are everything
# else: the tests (and through them the agent, its web UI and the dashboard),
# the tray with its toasts, and the wslc-compose command.
# Wrapped in @(): a single target or none would otherwise come back as a bare
# string or as nothing at all.
$Targets = @(if ($NoClient) {
    @("tests\WslcAgent.Server.Tests\WslcAgent.Server.Tests.csproj", "src\WslcAgent.Tray\WslcAgent.Tray.csproj", "src\Berpiztu.Wslc.Compose\Berpiztu.Wslc.Compose.csproj") |
        ForEach-Object { Join-Path $RepoRoot $_ }
} else {
    Join-Path $RepoRoot "WslcAgent.slnx"
})
$Scope = @(if (-not $NoClient) { Get-WslcAgentSolutionScope })

# Restored first, every target: the list of libraries security-watch is asked
# about is read from what the restores leave (obj\project.assets.json), so it
# has to be this build's. Asked before, it was the last restore's on this
# machine, an editor's with the Android client in it, and the build that
# then restored without it sent a second list at its end.
foreach ($target in $Targets) {
    $name = Split-Path -Leaf $target

    # Restore with the same configuration as the build: the MAUI Windows target
    # needs the win-x64 runtime pack only in Release (NETSDK1112 otherwise).
    Write-Host "Restoring $name ($Configuration)..." -ForegroundColor Cyan
    dotnet restore $target -nologo -v q -p:Configuration=$Configuration @Scope
    if ($LASTEXITCODE -ne 0) { throw "dotnet restore of $name failed with exit code $LASTEXITCODE" }
}

# security-watch before anything is built: a library this build uses with a
# known vulnerability, moderate or worse, stops it here.
Test-SecurityWatch

foreach ($target in $Targets) {
    $name = Split-Path -Leaf $target
    Write-Host "Building $name ($Configuration)..." -ForegroundColor Cyan
    dotnet build $target -c $Configuration --no-restore -nologo -v q @Scope
    if ($LASTEXITCODE -ne 0) { throw "dotnet build of $name failed with exit code $LASTEXITCODE" }
}

# The plugins of this repository (plugin\<name>\<assembly>.csproj), which the
# agent's installer carries: built in the whole build only, never in CI's
# quick one (-NoClient).
if (-not $NoClient) {
    foreach ($plugin in Get-ChildItem -Path (Join-Path $RepoRoot "plugin") -Filter *.csproj -Recurse -File | Where-Object { $_.FullName -notmatch '\\(bin|obj|out)\\' }) {
        Write-Host "Building the plugin $($plugin.BaseName) ($Configuration)..." -ForegroundColor Cyan
        dotnet build $plugin.FullName -c $Configuration -nologo -v q
        if ($LASTEXITCODE -ne 0) { throw "dotnet build of the plugin $($plugin.BaseName) failed with exit code $LASTEXITCODE" }
    }
}

if (-not $NoTest) {
    Write-Host "Testing..." -ForegroundColor Cyan
    dotnet test $Targets[0] -c $Configuration --no-build -nologo @Scope
    if ($LASTEXITCODE -ne 0) { throw "dotnet test failed with exit code $LASTEXITCODE" }
}

# Built: security-watch gets this checkout's list of libraries when it changed.
Send-SecurityWatchInventory
Write-Host "Done." -ForegroundColor Green
