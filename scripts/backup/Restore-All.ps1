<#
.SYNOPSIS
	Verifies a backup set and restores it.

.DESCRIPTION
	Two modes:

	-Verify only
		Recomputes the SHA256 of every artefact in manifest.json and reports
		mismatches. Safe to run at any time; changes nothing.

	Restore
		Restores the selected components. Every destructive step asks for
		confirmation unless -Force is supplied.

	Restoring SQL databases and IIS content while the services are running is
	refused: stop the services first (the script tells you which ones).

.PARAMETER Set
	Path to a backup set, e.g. C:\Backups\Daily\20261116-034500.

.PARAMETER Verify
	Only verify the manifest.

.PARAMETER RestoreSql
	Restore SQL Server databases from the set.

.PARAMETER RestoreMail
	Restore MailEnable mailboxes and configuration.

.PARAMETER RestoreIis
	Restore IIS configuration and site content.

.PARAMETER RestoreGame
	Restore the backgammon SQLite database.

.PARAMETER Force
	Skip the confirmation prompts.

.EXAMPLE
	powershell -NoProfile -ExecutionPolicy Bypass -File C:\Services\Backup\Restore-All.ps1 -Set C:\Backups\Daily\20261116-034500 -Verify
#>
[CmdletBinding()]
param(
	[Parameter(Mandatory = $true)][string]$Set,
	[switch]$Verify,
	[switch]$RestoreSql,
	[switch]$RestoreMail,
	[switch]$RestoreIis,
	[switch]$RestoreGame,
	[switch]$Force,
	[string]$SqlInstance = '.',
	[string]$GameDataDir = 'C:\Services\BackgammonServer\Data'
)

$ErrorActionPreference = 'Stop'

if (-not (Test-Path -LiteralPath $Set)) { throw "Backup set not found: $Set" }
$manifestPath = Join-Path $Set 'manifest.json'
if (-not (Test-Path -LiteralPath $manifestPath)) { throw "manifest.json missing in $Set" }

$manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
Write-Host ("Backup {0} created {1} on {2} ({3} MB)" -f
	$manifest.Stamp, $manifest.CreatedUtc, $manifest.HostName,
	[math]::Round($manifest.TotalBytes / 1MB, 1))

if ($manifest.Problems -and $manifest.Problems.Count -gt 0) {
	Write-Host "This set recorded problems during creation:" -ForegroundColor Yellow
	$manifest.Problems | ForEach-Object { Write-Host "  - $_" -ForegroundColor Yellow }
}

# ---------------------------------------------------------------------------
# Integrity check
# ---------------------------------------------------------------------------
$bad = 0
foreach ($artefact in $manifest.Artefacts) {
	$path = Join-Path $Set $artefact.File
	if (-not (Test-Path -LiteralPath $path)) {
		Write-Host ("MISSING  {0}" -f $artefact.File) -ForegroundColor Red
		$bad++
		continue
	}
	$actual = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
	if ($actual -ne $artefact.Sha256) {
		Write-Host ("CORRUPT  {0}" -f $artefact.File) -ForegroundColor Red
		$bad++
	}
	else {
		Write-Host ("OK       {0}" -f $artefact.File) -ForegroundColor Green
	}
}

if ($bad -gt 0) {
	Write-Host "$bad artefact(s) failed verification. Do not restore from this set." -ForegroundColor Red
	exit 1
}
Write-Host "All artefacts verified." -ForegroundColor Green

if ($Verify) { exit 0 }

if (-not ($RestoreSql -or $RestoreMail -or $RestoreIis -or $RestoreGame)) {
	Write-Host "Nothing selected. Use -RestoreSql / -RestoreMail / -RestoreIis / -RestoreGame." -ForegroundColor Yellow
	exit 0
}

function Confirm-Step {
	param([string]$Message)
	if ($Force) { return }
	$answer = Read-Host "$Message [y/N]"
	if ($answer -notin @('y', 'Y', 'yes', 'YES')) {
		throw "Aborted by the operator."
	}
}

# ---------------------------------------------------------------------------
# SQL
# ---------------------------------------------------------------------------
if ($RestoreSql) {
	$sqlDir = Join-Path $Set 'sql'
	$files = @(Get-ChildItem -LiteralPath $sqlDir -Filter '*.bak' -ErrorAction SilentlyContinue)
	if ($files.Count -eq 0) { throw "No .bak files in $sqlDir" }

	Confirm-Step ("Restore {0} SQL database(s) from {1}? Existing data will be overwritten." -f $files.Count, $sqlDir)

	$connection = New-Object System.Data.SqlClient.SqlConnection(
		"Server=$SqlInstance;Integrated Security=SSPI;TrustServerCertificate=True;Connect Timeout=15")
	$connection.Open()
	foreach ($file in $files) {
		$db = [System.IO.Path]::GetFileNameWithoutExtension($file.Name)
		Write-Host "Restoring $db ..."
		$command = $connection.CreateCommand()
		$command.CommandTimeout = 3600
		$command.CommandText = "RESTORE DATABASE [{0}] FROM DISK = N'{1}' WITH REPLACE, RECOVERY, STATS = 25" -f $db, $file.FullName
		$command.ExecuteNonQuery() | Out-Null
		Write-Host "  $db restored." -ForegroundColor Green
	}
	$connection.Close()
}

# ---------------------------------------------------------------------------
# MailEnable
# ---------------------------------------------------------------------------
if ($RestoreMail) {
	$mailDir = Join-Path $Set 'mail'
	Confirm-Step "Restore MailEnable mailboxes and configuration? Stop the MailEnable services first."

	foreach ($service in @('MEMTAS', 'MEPOPS', 'MEIMAPS', 'MESMTPCS', 'MEADMIN')) {
		$svc = Get-Service -Name $service -ErrorAction SilentlyContinue
		if ($svc -and $svc.Status -eq 'Running') {
			throw "Service $service is still running. Stop it before restoring mail."
		}
	}

	$mailRoot = 'C:\Program Files (x86)\Mail Enable'
	foreach ($pair in @(
		@{ Zip = 'postoffices.zip'; Target = Join-Path $mailRoot 'Postoffices' },
		@{ Zip = 'config.zip'; Target = Join-Path $mailRoot 'Config' }
	)) {
		$zip = Join-Path $mailDir $pair.Zip
		if (-not (Test-Path -LiteralPath $zip)) { continue }
		Write-Host "Extracting $($pair.Zip) -> $($pair.Target)"
		Add-Type -AssemblyName System.IO.Compression.FileSystem
		[System.IO.Compression.ZipFile]::ExtractToDirectory($zip, $pair.Target, $true)
	}
	Write-Host "Mail restored. Start the MailEnable services again." -ForegroundColor Green
}

# ---------------------------------------------------------------------------
# IIS
# ---------------------------------------------------------------------------
if ($RestoreIis) {
	$iisDir = Join-Path $Set 'iis'
	Confirm-Step "Restore IIS configuration and site content? Stop the W3SVC service first."

	$w3svc = Get-Service -Name 'W3SVC' -ErrorAction SilentlyContinue
	if ($w3svc -and $w3svc.Status -eq 'Running') {
		throw "W3SVC is still running. Stop it before restoring IIS."
	}

	$appHost = Join-Path $iisDir 'applicationHost.config'
	if (Test-Path -LiteralPath $appHost) {
		$backup = "$env:SystemRoot\System32\inetsrv\config\applicationHost.config"
		Copy-Item -LiteralPath $backup -Destination ($backup + '.before-restore') -Force
		Copy-Item -LiteralPath $appHost -Destination $backup -Force
		Write-Host "applicationHost.config restored (previous copy kept as .before-restore)." -ForegroundColor Green
	}

	$mapPath = Join-Path $iisDir 'sites.json'
	if (Test-Path -LiteralPath $mapPath) {
		$map = Get-Content -LiteralPath $mapPath -Raw | ConvertFrom-Json
		Add-Type -AssemblyName System.IO.Compression.FileSystem
		foreach ($entry in $map) {
			$zip = Join-Path $iisDir $entry.Archive
			if (-not (Test-Path -LiteralPath $zip)) { continue }
			Write-Host "Extracting $($entry.Archive) -> $($entry.Source)"
			[System.IO.Compression.ZipFile]::ExtractToDirectory($zip, $entry.Source, $true)
		}
	}
	Write-Host "IIS restored. Start W3SVC again." -ForegroundColor Green
}

# ---------------------------------------------------------------------------
# Game database
# ---------------------------------------------------------------------------
if ($RestoreGame) {
	$source = Join-Path $Set 'game\backgammon.db'
	if (-not (Test-Path -LiteralPath $source)) { throw "No game database in this set." }

	Confirm-Step "Restore the backgammon database? Stop the BackgammonServer service first."

	$svc = Get-Service -Name 'BackgammonServer' -ErrorAction SilentlyContinue
	if ($svc -and $svc.Status -eq 'Running') {
		throw "BackgammonServer is still running. Stop it before restoring the database."
	}

	$target = Join-Path $GameDataDir 'backgammon.db'
	Copy-Item -LiteralPath $source -Destination $target -Force
	foreach ($suffix in @('-wal', '-shm')) {
		$side = $target + $suffix
		if (Test-Path -LiteralPath $side) { Remove-Item -LiteralPath $side -Force }
	}
	Write-Host "Game database restored. Start BackgammonServer again." -ForegroundColor Green
}

Write-Host "Restore finished." -ForegroundColor Green
