<#
.SYNOPSIS
    Build the iOS client in Debug on a Mac, deploy it to a simulator and launch it.
.DESCRIPTION
    iOS builds only on a Mac: this copies the sources to the one -Mac names
    (over SSH, with a key), builds there, installs the app on a simulator and
    launches it pointed at -AgentUrl. The simulator opens on the Mac's screen,
    so -Mac signs in as the user logged in there. When none is booted it starts
    one: -Simulator names it, otherwise you pick it from the list.
    The simulator is on the Mac's own network: the agent of this PC is
    http://10.0.2.2:8020/ from a Mac that is a QEMU virtual machine on this PC
    (the default); from any other Mac, pass this PC's LAN address.
    The Mac needs Xcode with an iOS simulator, and the .NET SDK of global.json
    with the maui-ios workload that goes with that Xcode.
    -MacApp builds the Mac app (Mac Catalyst) instead and opens it on the Mac's
    desktop; it needs the maui-maccatalyst workload there. Visual Studio on
    Windows builds that target but cannot start it.
    -Mac and -Key come from WSLC_AGENT_MAC and WSLC_AGENT_MAC_KEY, which
    private\env.psd1 can hold.
.EXAMPLE
    .\debug-ios.ps1
.EXAMPLE
    .\debug-ios.ps1 -MacApp -AgentUrl http://10.0.2.2:8069/
.EXAMPLE
    .\debug-ios.ps1 -Mac ssh://me@192.168.1.20 -Simulator "iPhone 17" -AgentUrl http://192.168.1.10:8020/
#>
[CmdletBinding()]
param(
    # ssh://user@host or ssh://user@host:port
    [string]$Mac,
    # The private key that signs in to the Mac; none leaves it to ssh's own.
    [string]$Key,
    [string]$Simulator,
    [string]$AgentUrl = "http://10.0.2.2:8020/",
    # The Mac app on the Mac's desktop, not the iOS one on a simulator.
    [switch]$MacApp,
    [switch]$NoBuild,
    [switch]$Quiet
)

# Verbose unless asked not to: every command and dotnet's whole log are what
# the owner reads a build by (Get-WslcAgentDotnetOutput follows this).
if (-not $Quiet) { $VerbosePreference = "Continue" }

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
# It travels on the Mac's command line: an absolute address and nothing a shell reads.
if ($AgentUrl -notmatch '^https?://[\w.-]+(:\d+)?(/[\w./-]*)?$') { throw "'$AgentUrl' is not an agent address." }

$KnownHosts = Join-Path $RepoRoot "private\mac_known_hosts"
$SshOptions = @("-o", "BatchMode=yes", "-o", "ConnectTimeout=10", "-o", "StrictHostKeyChecking=accept-new", "-o", "UserKnownHostsFile=`"$KnownHosts`"")
if ($Key) { $SshOptions += @("-i", "`"$Key`"") }
$Work = Join-Path ([IO.Path]::GetTempPath()) "wslc-agent-ios"
New-Item -ItemType Directory -Force $Work | Out-Null

function Invoke-Mac {
    <# Runs a command on the Mac with a file as its input; returns the exit code. Binary safe, which a PowerShell pipe is not. #>
    param([string]$Command, [string]$InputFile)
    Write-Verbose "ssh $Mac $Command"
    $arguments = ($SshOptions + @($Mac, "`"$Command`"")) -join " "
    $process = Start-Process -FilePath "ssh" -ArgumentList $arguments -RedirectStandardInput $InputFile -NoNewWindow -Wait -PassThru
    return $process.ExitCode
}

# The Mac's side is one script, fed to its shell: a checkout on Windows may
# carry CRLF line ends, which sh does not take.
$MacScript = Join-Path $Work "debug-ios.sh"
[IO.File]::WriteAllText($MacScript, [IO.File]::ReadAllText((Join-Path $RepoRoot "packaging\debug-ios.sh")).Replace("`r`n", "`n"))

function Invoke-MacStep {
    param([string[]]$Step)
    $code = Invoke-Mac "sh -s -- $($Step -join ' ')" $MacScript
    if ($code -ne 0) { throw "'$($Step[0])' failed on the Mac with exit code $code" }
}

function Get-Simulators {
    $arguments = ($SshOptions + @($Mac, "`"sh -s -- devices`"")) -join " "
    $listing = Join-Path $Work "devices.txt"
    $process = Start-Process -FilePath "ssh" -ArgumentList $arguments -RedirectStandardInput $MacScript -RedirectStandardOutput $listing -NoNewWindow -Wait -PassThru
    if ($process.ExitCode -ne 0) { throw "Cannot reach the Mac $Mac (exit code $($process.ExitCode)). Is it on, with Remote Login enabled and your key in its authorized_keys?" }
    foreach ($line in [IO.File]::ReadAllLines($listing)) {
        $parts = $line -split '\|'
        if ($parts.Count -eq 3) { [pscustomobject]@{ Id = $parts[0]; Name = $parts[1]; State = $parts[2] } }
    }
}

if (-not $MacApp) {
# Quoted for a list of one; the Mac answers udid|name|state.
$simulators = @(Get-Simulators)
if ($simulators.Count -eq 0) { throw "No iOS simulator on the Mac: install one in Xcode, Settings, Components." }
$booted = @($simulators | Where-Object { $_.State -eq "Booted" })
if ($Simulator) {
    $target = $simulators | Where-Object { $_.Name -eq $Simulator -or $_.Id -eq $Simulator } | Select-Object -First 1
    if (-not $target) { throw "No simulator '$Simulator'. The Mac has: $(($simulators | ForEach-Object { $_.Name }) -join ', ')" }
} elseif ($booted.Count -gt 0) {
    $target = $booted[0]
} else {
    Write-Host "No simulator booted. Available simulators:" -ForegroundColor Cyan
    for ($i = 0; $i -lt $simulators.Count; $i++) { Write-Host ("  [{0}] {1}" -f ($i + 1), $simulators[$i].Name) }
    do {
        $answer = Read-Host "Start which one? [1-$($simulators.Count)]"
        $index = 0
        $valid = [int]::TryParse($answer, [ref]$index) -and $index -ge 1 -and $index -le $simulators.Count
    } until ($valid)
    $target = $simulators[$index - 1]
}
Write-Host "Target simulator: $($target.Name) ($($target.Id))" -ForegroundColor DarkGray
Invoke-MacStep @("boot", $target.Id)
}

if (-not $NoBuild) {
    Write-Host "Copying the sources to the Mac..." -ForegroundColor Cyan
    # What git knows or would take: never bin, obj or private.
    $files = @(git -c core.quotepath=off ls-files -co --exclude-standard -- src global.json Directory.Build.props Directory.Packages.props | Where-Object { Test-Path -LiteralPath $_ })
    if ($LASTEXITCODE -ne 0 -or $files.Count -eq 0) { throw "git ls-files found no sources" }
    $list = Join-Path $Work "files.txt"
    [IO.File]::WriteAllText($list, ($files -join "`n") + "`n", (New-Object Text.UTF8Encoding $false))
    $archive = Join-Path $Work "sources.tar"
    & "$env:SystemRoot\System32\tar.exe" -cf $archive -C $RepoRoot -T $list
    if ($LASTEXITCODE -ne 0) { throw "tar failed with exit code $LASTEXITCODE" }
    $code = Invoke-Mac "mkdir -p wslc-agent-ios && cat > wslc-agent-ios/.files" $list
    if ($code -eq 0) { $code = Invoke-Mac "tar -xf - -C wslc-agent-ios" $archive }
    if ($code -ne 0) { throw "Copying to the Mac failed with exit code $code" }
    Invoke-MacStep @("prune")

    if ($MacApp) {
        Write-Host "Building WSLC AI Client for the Mac (Debug, Mac Catalyst)..." -ForegroundColor Cyan
        Invoke-MacStep (@("build-mac") + @(Get-WslcAgentDotnetOutput))
    } else {
        Write-Host "Building WSLC AI Client for iOS (Debug, simulator)..." -ForegroundColor Cyan
        Invoke-MacStep (@("build") + @(Get-WslcAgentDotnetOutput))
    }
}

if ($MacApp) {
    Write-Host "Opening the Mac app with agent $AgentUrl" -ForegroundColor Green
    Invoke-MacStep @("run-mac", $AgentUrl)
    return
}
Write-Host "Launching on $($target.Name) with agent $AgentUrl" -ForegroundColor Green
Invoke-MacStep @("run", $target.Id, $AgentUrl)
Write-Host "Logs, on the Mac: xcrun simctl spawn $($target.Id) log stream --predicate 'process == `"wslc-ai-client`"'" -ForegroundColor DarkGray
