# Starts the INDI simulators in WSL and the AstroHub server on Windows, then opens the interface.
#   .\scripts\start-dev.ps1          (INDI simulators)
#   .\scripts\start-dev.ps1 -Sim     (built-in simulated devices, no WSL needed, real-looking stars)
param([switch]$Sim)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $Sim) {
  $wslScript = '/mnt/' + $root.Substring(0,1).ToLower() + ($root.Substring(2) -replace '\\','/') + '/scripts/wsl-indi-simulators.sh'
  Start-Process -WindowStyle Minimized wsl -ArgumentList @('-d','Ubuntu','--','bash',$wslScript)
  Start-Sleep -Seconds 2
}
Start-Process 'http://localhost:8624/'
$extra = @(); if ($Sim) { $extra += '--sim' }
dotnet run --project (Join-Path $root 'src\AstroHub.Server') -- @extra
