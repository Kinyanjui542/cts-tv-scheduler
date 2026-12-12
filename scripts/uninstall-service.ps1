#Requires -RunAsAdministrator
<# Stops and removes the CTS TV Automation Engine service. Your schedule and database in ProgramData are kept. #>
param([string]$ServiceName = "CtsTvEngine")

$ErrorActionPreference = "Stop"

if (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue) {
    Stop-Service -Name $ServiceName -Force -ErrorAction SilentlyContinue
    sc.exe delete $ServiceName | Out-Null
    Write-Host "Removed service '$ServiceName'."
} else {
    Write-Host "Service '$ServiceName' is not installed."
}
Write-Host "Data kept in $(Join-Path $env:ProgramData 'CtsTvScheduler')."
