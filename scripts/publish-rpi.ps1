# Builds AstroHub for Raspberry Pi 5 (linux-arm64, self-contained: no .NET needed on the Pi)
# and gathers everything in dist\rpi. Then copy that folder to the Pi and run install.sh.
#
#   .\scripts\publish-rpi.ps1
#   scp -r dist\rpi pi@raspberrypi.local:~/astrohub
#   ssh pi@raspberrypi.local "cd ~/astrohub && chmod +x install.sh && sudo ./install.sh"
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root 'dist\rpi'
if (Test-Path $out) { Remove-Item -Recurse -Force $out }
New-Item -ItemType Directory -Force $out | Out-Null

dotnet publish (Join-Path $root 'src\AstroHub.Server\AstroHub.Server.csproj') `
  -c Release -r linux-arm64 --self-contained true -p:PublishSingleFile=false `
  -o (Join-Path $out 'astrohub-server')
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish a échoué' }

Copy-Item (Join-Path $root 'scripts\rpi\*') $out
# Shell scripts and unit files must have Unix line endings.
Get-ChildItem $out -File | Where-Object { $_.Extension -in '.sh', '.service', '.env' } | ForEach-Object {
  $text = [IO.File]::ReadAllText($_.FullName) -replace "`r`n", "`n"
  [IO.File]::WriteAllText($_.FullName, $text, (New-Object System.Text.UTF8Encoding $false))
}
Write-Host "Prêt : $out"
Write-Host "Copiez ce dossier sur le Pi puis lancez : sudo ./install.sh"
