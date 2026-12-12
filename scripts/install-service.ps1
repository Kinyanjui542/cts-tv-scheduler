#Requires -RunAsAdministrator
<#
  Installs the CTS TV Automation Engine as a Windows service that starts with Windows.
  Run this from the extracted publish folder (the one containing CtsEngine.exe).
  Re-running it upgrades the program files and keeps your appsettings.json and schedule.
#>
param(
    [string]$InstallDir = (Join-Path $env:ProgramFiles "CtsTvScheduler"),
    [string]$ServiceName = "CtsTvEngine"
)

$ErrorActionPreference = "Stop"
$source = $PSScriptRoot

if (-not (Test-Path (Join-Path $source "CtsEngine.exe"))) {
    throw "CtsEngine.exe not found next to this script. Run it from the extracted publish folder."
}

if (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue) {
    Write-Host "Stopping and removing the existing service..."
    Stop-Service -Name $ServiceName -Force -ErrorAction SilentlyContinue
    sc.exe delete $ServiceName | Out-Null
    Start-Sleep -Seconds 2
}

New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null

$settings = Join-Path $InstallDir "appsettings.json"
$savedSettings = $null
if (Test-Path $settings) { $savedSettings = Get-Content -Raw -Path $settings }

if ((Resolve-Path $source).Path -ne (Resolve-Path $InstallDir).Path) {
    Copy-Item -Path (Join-Path $source "*") -Destination $InstallDir -Recurse -Force
}
if ($null -ne $savedSettings) { Set-Content -Path $settings -Value $savedSettings -NoNewline }

$dataDir = Join-Path $env:ProgramData "CtsTvScheduler"
New-Item -ItemType Directory -Force -Path $dataDir | Out-Null
# Let the dashboard (run by a normal user) edit the schedule. S-1-5-32-545 is the Users group.
icacls.exe $dataDir /grant "*S-1-5-32-545:(OI)(CI)M" /T | Out-Null
$schedule = Join-Path $dataDir "schedule.json"
if (-not (Test-Path $schedule)) {
    Copy-Item -Path (Join-Path $InstallDir "schedule.example.json") -Destination $schedule
    Write-Host "Created a starter schedule at $schedule - edit it with your media and programmes."
}

$exe = Join-Path $InstallDir "CtsEngine.exe"
New-Service -Name $ServiceName `
    -BinaryPathName "`"$exe`"" `
    -DisplayName "CTS TV Automation Engine" `
    -Description "Runs the Cine Tunes TV schedule and controls vMix automatically." `
    -StartupType Automatic | Out-Null

# Restart automatically if the service ever crashes.
sc.exe failure $ServiceName reset= 86400 actions= restart/5000/restart/5000/restart/30000 | Out-Null

Start-Service -Name $ServiceName
Write-Host ""
Write-Host "Installed and started '$ServiceName'."
Write-Host "  Program files : $InstallDir"
Write-Host "  vMix settings : $settings"
Write-Host "  Schedule file : $schedule"
Write-Host "  Now Playing   : $(Join-Path $dataDir 'nowplaying.json')"
