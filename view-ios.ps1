<#
.SYNOPSIS
    See and use the Mac's iOS simulator from this PC, in the browser.
.DESCRIPTION
    Runs serve-sim on the Mac -Mac names and brings its page here through an
    SSH tunnel: nothing is opened to the network, on either side. A simulator
    has to be booted (debug-ios.ps1 does); -Simulator names one when several
    are. Ctrl+C in this window closes it.
    The Mac needs Node 20 or later; serve-sim is installed the first time, in
    a folder of its own in the user's home.
    -Mac and -Key come from WSLC_AGENT_MAC and WSLC_AGENT_MAC_KEY, which
    private\env.psd1 can hold.
.EXAMPLE
    .\view-ios.ps1
.EXAMPLE
    .\view-ios.ps1 -Simulator "iPhone 17"
#>
[CmdletBinding()]
param(
    # ssh://user@host or ssh://user@host:port
    [string]$Mac,
    # The private key that signs in to the Mac; none leaves it to ssh's own.
    [string]$Key,
    [string]$Simulator
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $RepoRoot
. (Join-Path $RepoRoot "packaging\Packaging.ps1")
Import-WslcAgentPrivateSettings

if (-not $Mac) { $Mac = $env:WSLC_AGENT_MAC }
if (-not $Key) { $Key = $env:WSLC_AGENT_MAC_KEY }
if (-not $Mac) { throw "No Mac: pass -Mac ssh://user@host, or set WSLC_AGENT_MAC (private\env.psd1)." }
if ($Mac -notmatch '^ssh://[\w.-]+@[\w.-]+(:\d+)?$') { throw "'$Mac' is not ssh://user@host or ssh://user@host:port." }
if ($Key -and -not (Test-Path -LiteralPath $Key)) { throw "The key '$Key' does not exist." }
# It travels on the Mac's command line, between quotes.
if ($Simulator -notmatch '^[\w ().-]*$') { throw "'$Simulator' is not a simulator's name." }

$KnownHosts = Join-Path $RepoRoot "private\mac_known_hosts"
$SshOptions = @("-o", "BatchMode=yes", "-o", "ConnectTimeout=10", "-o", "StrictHostKeyChecking=accept-new", "-o", "UserKnownHostsFile=`"$KnownHosts`"")
if ($Key) { $SshOptions += @("-i", "`"$Key`"") }

$PagePort = 3200
if (Get-NetTCPConnection -State Listen -LocalPort $PagePort -ErrorAction SilentlyContinue) { throw "Port $PagePort of this PC is in use." }

# The Mac's side, without the CRLF line ends a checkout on Windows may carry.
$Work = Join-Path ([IO.Path]::GetTempPath()) "wslc-agent-ios"
New-Item -ItemType Directory -Force $Work | Out-Null
$MacScript = Join-Path $Work "view-ios.sh"
[IO.File]::WriteAllText($MacScript, [IO.File]::ReadAllText((Join-Path $RepoRoot "packaging\view-ios.sh")).Replace("`r`n", "`n"))
$copy = ($SshOptions + @($Mac, "`"mkdir -p wslc-agent-ios-view && cat > wslc-agent-ios-view/view-ios.sh`"")) -join " "
$process = Start-Process -FilePath "ssh" -ArgumentList $copy -RedirectStandardInput $MacScript -NoNewWindow -Wait -PassThru
if ($process.ExitCode -ne 0) { throw "Cannot reach the Mac $Mac (exit code $($process.ExitCode))." }

$Page = "http://localhost:$PagePort/"
# The browser opens once the page answers.
$opener = Start-Job -ArgumentList $Page {
    param($Page)
    for ($i = 0; $i -lt 90; $i++) {
        Start-Sleep -Seconds 1
        try {
            if ((Invoke-WebRequest $Page -UseBasicParsing -TimeoutSec 3).StatusCode -eq 200) { Start-Process $Page; break }
        } catch {
            # Not up yet.
        }
    }
}
Write-Host "Opening $Page (Ctrl+C here closes it)" -ForegroundColor Cyan
$view = $SshOptions + @("-t", "-o", "ExitOnForwardFailure=yes", "-L", "127.0.0.1:${PagePort}:127.0.0.1:$PagePort", $Mac, "`"sh wslc-agent-ios-view/view-ios.sh $PagePort '$Simulator'`"")
try {
    $process = Start-Process -FilePath "ssh" -ArgumentList ($view -join " ") -NoNewWindow -Wait -PassThru
} finally {
    $opener | Remove-Job -Force
}
