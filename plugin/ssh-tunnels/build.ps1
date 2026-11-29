<#
Builds the SSH tunnels plugin into out\, ready to be installed from the agent's
Settings, Plugins: pick out\Berpiztu.SshTunnels.dll there.

  .\build.ps1
#>
$ErrorActionPreference = "Stop"
$out = Join-Path $PSScriptRoot "out"
if (Test-Path -LiteralPath $out) { Remove-Item -LiteralPath $out -Recurse -Force }
dotnet publish (Join-Path $PSScriptRoot "Berpiztu.SshTunnels.csproj") -c Release -o $out -nologo
if ($LASTEXITCODE -ne 0) { throw "The plugin did not build (exit code $LASTEXITCODE)" }
Write-Host "Built $(Join-Path $out 'Berpiztu.SshTunnels.dll'): install it from Settings, Plugins."
