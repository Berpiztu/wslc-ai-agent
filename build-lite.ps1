<#
.SYNOPSIS
    Build and test wslc-agent without the MAUI client (Windows and Android).
.DESCRIPTION
    build.ps1 -NoClient: the agent, its web UI, the tray, wslc-compose and
    the tests; no MAUI client and no plugin. For trying a change that
    touches none of those; build.ps1 whole before a release.
.EXAMPLE
    .\build-lite.ps1
.EXAMPLE
    .\build-lite.ps1 -Configuration Release
#>
param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Debug",
    [switch]$NoTest
)

$ErrorActionPreference = "Stop"
& (Join-Path $PSScriptRoot "build.ps1") -NoClient -Configuration $Configuration -NoTest:$NoTest
