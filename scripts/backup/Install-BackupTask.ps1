<#
.SYNOPSIS
	Registers (or re-registers) the nightly backup task on this host.

.DESCRIPTION
	Runs Backup-All.ps1 every day at 03:45 local time, after the DNS zone
	backup at 03:30 so the two do not overlap. The task runs as SYSTEM with
	highest privileges, is allowed to run on battery, and is restarted once if
	it fails.

	The task is deliberately NOT configured to stop on idle or on a time limit:
	a large SQL backup must be allowed to finish.

.EXAMPLE
	powershell -NoProfile -ExecutionPolicy Bypass -File C:\Services\Backup\Install-BackupTask.ps1
#>
[CmdletBinding()]
param(
	[string]$TaskName = 'BG-Backup-All',
	[string]$ScriptPath = 'C:\Services\Backup\Backup-All.ps1',
	[string]$At = '03:45',
	[int]$DailyKeep = 7,
	[int]$WeeklyKeep = 4,
	[int]$MinFreeGb = 5
)

$ErrorActionPreference = 'Stop'

if (-not (Test-Path -LiteralPath $ScriptPath)) {
	throw "Backup script not found: $ScriptPath"
}

$arguments = @(
	'-NoProfile'
	'-ExecutionPolicy Bypass'
	'-NonInteractive'
	'-File "{0}"' -f $ScriptPath
	'-DailyKeep {0}' -f $DailyKeep
	'-WeeklyKeep {0}' -f $WeeklyKeep
	'-MinFreeGb {0}' -f $MinFreeGb
) -join ' '

$action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument $arguments
$trigger = New-ScheduledTaskTrigger -Daily -At $At

$settings = New-ScheduledTaskSettingsSet `
	-AllowStartIfOnBatteries `
	-DontStopIfGoingOnBatteries `
	-StartWhenAvailable `
	-ExecutionTimeLimit (New-TimeSpan -Hours 4) `
	-MultipleInstances IgnoreNew `
	-RestartCount 1 `
	-RestartInterval (New-TimeSpan -Minutes 15)

$principal = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest

if (Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue) {
	Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false
	Write-Host "Removed the previous '$TaskName' task."
}

Register-ScheduledTask -TaskName $TaskName -Action $action -Trigger $trigger `
	-Settings $settings -Principal $principal `
	-Description 'Nightly full backup: SQL Server, MailEnable, IIS, DNS and the backgammon game database.' | Out-Null

Write-Host "Registered '$TaskName' (daily at $At, keep $DailyKeep daily + $WeeklyKeep weekly)."
Get-ScheduledTask -TaskName $TaskName | Select-Object TaskName, State | Format-Table -AutoSize
