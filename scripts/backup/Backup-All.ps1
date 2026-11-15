<#
.SYNOPSIS
	Creates a full, verified backup of everything this host needs to be rebuilt:
	SQL Server user databases, MailEnable mailboxes and configuration, IIS
	configuration and site content, DNS zones and the backgammon game database.

.DESCRIPTION
	Design notes
	------------
	* Exactly ONE backup set is kept on disk: <Root>\Current. Disk space on this
	  host is tight, so every run replaces the previous set.
	* The new set is built in <Root>\Staging first and only swapped into
	  <Root>\Current after every component succeeded. A failed run therefore
	  leaves the previous good set untouched instead of destroying it. Peak
	  disk usage is 2x the set size (~320 MB) for the duration of the run.
	* Every artefact is hashed (SHA256) into manifest.json. Restore-All.ps1
	  verifies the manifest before it touches anything.
	* A free-space guard runs before and after the backup. If free space drops
	  below -MinFreeGb the run aborts before touching the current set.
	* A component failure does not abort the run; it is recorded in the log and
	  in manifest.json, and the script exits with code 1 so the scheduled task
	  shows a failure. The staging folder is discarded and the previous set is
	  kept.

.PARAMETER Root
	Backup root. Default C:\Backups.

.PARAMETER MinFreeGb
	Free-space floor in GB. Default 5.

.EXAMPLE
	powershell -NoProfile -ExecutionPolicy Bypass -File C:\Services\Backup\Backup-All.ps1
#>
[CmdletBinding()]
param(
	[string]$Root = 'C:\Backups',
	[int]$MinFreeGb = 5,
	[string]$SqlInstance = '.',
	[string]$GameDataDir = 'C:\Services\BackgammonServer\Data',
	[string]$SqliteExe = 'C:\Tools\sqlite3.exe',
	[switch]$SkipSql,
	[switch]$SkipMail,
	[switch]$SkipIis,
	[switch]$SkipDns
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$currentRoot = Join-Path $Root 'Current'
$stagingRoot = Join-Path $Root 'Staging'
$logRoot = Join-Path $Root 'logs'
$target = Join-Path $stagingRoot $stamp
$logFile = Join-Path $logRoot ("backup-$stamp.log")

$script:problems = New-Object System.Collections.Generic.List[string]
$script:artefacts = New-Object System.Collections.Generic.List[object]

function Write-Log {
	param([string]$Message, [string]$Level = 'INFO')
	$line = '{0} [{1}] {2}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $Level, $Message
	Write-Host $line
	if (Test-Path -LiteralPath $logRoot) {
		Add-Content -LiteralPath $logFile -Value $line -Encoding UTF8
	}
}

function Add-Problem {
	param([string]$Message)
	$script:problems.Add($Message)
	Write-Log $Message 'ERROR'
}

function Get-FreeGb {
	$drive = (Get-Item -LiteralPath $Root).PSDrive
	$info = Get-CimInstance Win32_LogicalDisk -Filter ("DeviceID='{0}:'" -f $drive.Name)
	return [math]::Round($info.FreeSpace / 1GB, 2)
}

function Compress-Directory {
	param([string]$Source, [string]$Destination)
	Add-Type -AssemblyName System.IO.Compression.FileSystem
	[System.IO.Compression.ZipFile]::CreateFromDirectory(
		$Source,
		$Destination,
		[System.IO.Compression.CompressionLevel]::Optimal,
		$false)
}

function Register-Artefact {
	param([string]$Path, [string]$Kind)
	if (-not (Test-Path -LiteralPath $Path)) { return }
	$item = Get-Item -LiteralPath $Path
	$hash = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
	$script:artefacts.Add([pscustomobject]@{
		Kind   = $Kind
		File   = $item.FullName.Substring($target.Length).TrimStart('\')
		Bytes  = $item.Length
		Sha256 = $hash
	})
}

# ---------------------------------------------------------------------------
# Preflight
# ---------------------------------------------------------------------------
foreach ($dir in @($Root, $stagingRoot, $logRoot)) {
	if (-not (Test-Path -LiteralPath $dir)) {
		New-Item -ItemType Directory -Path $dir -Force | Out-Null
	}
}

# A previous run that crashed may have left a staging folder behind.
Get-ChildItem -LiteralPath $stagingRoot -Directory -ErrorAction SilentlyContinue | ForEach-Object {
	Remove-Item -LiteralPath $_.FullName -Recurse -Force -ErrorAction SilentlyContinue
}

$freeBefore = Get-FreeGb
Write-Log "Backup $stamp starting. Free space: $freeBefore GB."
if ($freeBefore -lt $MinFreeGb) {
	Write-Log "Free space $freeBefore GB is below the $MinFreeGb GB floor. Aborting without touching the current set." 'ERROR'
	exit 1
}

New-Item -ItemType Directory -Path $target -Force | Out-Null

# ---------------------------------------------------------------------------
# 1. SQL Server user databases (native compressed backup)
# ---------------------------------------------------------------------------
if (-not $SkipSql) {
	$sqlDir = Join-Path $target 'sql'
	New-Item -ItemType Directory -Path $sqlDir -Force | Out-Null
	try {
		$connection = New-Object System.Data.SqlClient.SqlConnection(
			"Server=$SqlInstance;Integrated Security=SSPI;TrustServerCertificate=True;Connect Timeout=15")
		$connection.Open()

		$listCommand = $connection.CreateCommand()
		$listCommand.CommandText = @'
SELECT d.name
FROM sys.databases d
WHERE d.database_id > 4
  AND d.state_desc = 'ONLINE'
  AND d.is_read_only = 0
  AND HAS_DBACCESS(d.name) = 1
ORDER BY d.name
'@
		$databases = @()
		$reader = $listCommand.ExecuteReader()
		while ($reader.Read()) { $databases += $reader.GetString(0) }
		$reader.Close()

		foreach ($db in $databases) {
			$file = Join-Path $sqlDir ("{0}.bak" -f $db)
			try {
				$backupCommand = $connection.CreateCommand()
				$backupCommand.CommandTimeout = 1800
				$backupCommand.CommandText = "BACKUP DATABASE [{0}] TO DISK = N'{1}' WITH COMPRESSION, CHECKSUM, INIT, STATS = 25" -f $db, $file
				$backupCommand.ExecuteNonQuery() | Out-Null
				$sizeMb = [math]::Round((Get-Item -LiteralPath $file).Length / 1MB, 1)
				Write-Log "SQL $db -> $sizeMb MB"
				Register-Artefact -Path $file -Kind 'sql'
			}
			catch {
				Add-Problem "SQL backup of '$db' failed: $($_.Exception.Message)"
			}
		}

		$connection.Close()
		Write-Log ("SQL: {0} database(s) backed up." -f $databases.Count)
	}
	catch {
		Add-Problem "SQL backup could not run: $($_.Exception.Message)"
	}
}

# ---------------------------------------------------------------------------
# 2. MailEnable (mailboxes + configuration)
# ---------------------------------------------------------------------------
if (-not $SkipMail) {
	$mailDir = Join-Path $target 'mail'
	New-Item -ItemType Directory -Path $mailDir -Force | Out-Null
	$mailRoot = 'C:\Program Files (x86)\Mail Enable'
	$staging = Join-Path $env:TEMP ("bg-mail-$stamp")

	try {
		foreach ($pair in @(
			@{ Source = Join-Path $mailRoot 'Postoffices'; Name = 'postoffices' },
			@{ Source = Join-Path $mailRoot 'Config'; Name = 'config' }
		)) {
			if (-not (Test-Path -LiteralPath $pair.Source)) {
				Write-Log "MailEnable $($pair.Name) not present; skipped."
				continue
			}

			# robocopy tolerates files the mail service holds open; it skips them
			# instead of aborting the whole backup.
			$stage = Join-Path $staging $pair.Name
			New-Item -ItemType Directory -Path $stage -Force | Out-Null
			$rc = Start-Process -FilePath 'robocopy.exe' -Wait -PassThru -NoNewWindow -ArgumentList @(
				'"' + $pair.Source + '"', '"' + $stage + '"', '/E', '/R:0', '/W:0', '/NFL', '/NDL', '/NJH', '/NJS', '/NP'
			)
			if ($rc.ExitCode -ge 8) {
				Add-Problem "robocopy for MailEnable $($pair.Name) returned $($rc.ExitCode); some files may be missing."
			}

			$zip = Join-Path $mailDir ("{0}.zip" -f $pair.Name)
			Compress-Directory -Source $stage -Destination $zip
			$sizeMb = [math]::Round((Get-Item -LiteralPath $zip).Length / 1MB, 1)
			Write-Log "MailEnable $($pair.Name) -> $sizeMb MB"
			Register-Artefact -Path $zip -Kind 'mail'
		}
	}
	catch {
		Add-Problem "MailEnable backup failed: $($_.Exception.Message)"
	}
	finally {
		if (Test-Path -LiteralPath $staging) {
			Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction SilentlyContinue
		}
	}
}

# ---------------------------------------------------------------------------
# 3. IIS (configuration + site content)
# ---------------------------------------------------------------------------
if (-not $SkipIis) {
	$iisDir = Join-Path $target 'iis'
	New-Item -ItemType Directory -Path $iisDir -Force | Out-Null
	try {
		# Copy the live configuration file directly. `appcmd list config /xml`
		# returns exit code 87 (ERROR_INVALID_PARAMETER) on this host, and the
		# file on disk is the authoritative source anyway.
		$appHost = Join-Path $iisDir 'applicationHost.config'
		$liveConfig = Join-Path $env:SystemRoot 'System32\inetsrv\config\applicationHost.config'
		if (Test-Path -LiteralPath $liveConfig) {
			Copy-Item -LiteralPath $liveConfig -Destination $appHost -Force
			Register-Artefact -Path $appHost -Kind 'iis-config'
		}
		else {
			Add-Problem "IIS configuration not found at $liveConfig."
		}

		$sites = @()
		try {
			$sites = @(Get-Website | Where-Object { $_.State -eq 'Started' } | ForEach-Object {
				$_.PhysicalPath
			} | Where-Object { $_ -and (Test-Path -LiteralPath $_) } | Sort-Object -Unique)
		}
		catch {
			Add-Problem "Could not enumerate IIS sites: $($_.Exception.Message)"
		}

		$index = 0
		foreach ($sitePath in $sites) {
			$index++
			$zip = Join-Path $iisDir ("site-{0:D2}.zip" -f $index)
			try {
				Compress-Directory -Source $sitePath -Destination $zip
				$sizeMb = [math]::Round((Get-Item -LiteralPath $zip).Length / 1MB, 1)
				Write-Log "IIS content $sitePath -> $sizeMb MB"
				Register-Artefact -Path $zip -Kind 'iis-content'
			}
			catch {
				Add-Problem "IIS content backup of '$sitePath' failed: $($_.Exception.Message)"
			}
		}

		# Map the numbered archives back to their source paths.
		$map = @()
		$index = 0
		foreach ($sitePath in $sites) {
			$index++
			$map += [pscustomobject]@{ Archive = ("site-{0:D2}.zip" -f $index); Source = $sitePath }
		}
		$map | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath (Join-Path $iisDir 'sites.json') -Encoding UTF8
		Register-Artefact -Path (Join-Path $iisDir 'sites.json') -Kind 'iis-map'
	}
	catch {
		Add-Problem "IIS backup failed: $($_.Exception.Message)"
	}
}

# ---------------------------------------------------------------------------
# 4. DNS zones
# ---------------------------------------------------------------------------
if (-not $SkipDns) {
	$dnsDir = Join-Path $target 'dns'
	New-Item -ItemType Directory -Path $dnsDir -Force | Out-Null
	try {
		$zoneStaging = Join-Path $env:TEMP ("bg-dns-$stamp")
		New-Item -ItemType Directory -Path $zoneStaging -Force | Out-Null
		$zones = @(Get-DnsServerZone | Where-Object { -not $_.IsAutoCreated -and $_.ZoneType -eq 'Primary' })
		foreach ($zone in $zones) {
			$exportName = "bgbackup-$stamp-$($zone.ZoneName)"
			& dnscmd.exe 127.0.0.1 /zoneexport $zone.ZoneName $exportName | Out-Null
			$produced = Join-Path "$env:SystemRoot\System32\dns" $exportName
			if (Test-Path -LiteralPath $produced) {
				Move-Item -LiteralPath $produced -Destination (Join-Path $dnsDir ("{0}.dns" -f $zone.ZoneName)) -Force
			}
			else {
				Add-Problem "DNS zone export for '$($zone.ZoneName)' produced no file."
			}
		}
		Remove-Item -LiteralPath $zoneStaging -Recurse -Force -ErrorAction SilentlyContinue
		Get-ChildItem -LiteralPath $dnsDir -File | ForEach-Object { Register-Artefact -Path $_.FullName -Kind 'dns' }
		Write-Log ("DNS: {0} zone(s) exported." -f $zones.Count)
	}
	catch {
		Add-Problem "DNS backup failed: $($_.Exception.Message)"
	}
}

# ---------------------------------------------------------------------------
# 5. Backgammon game database (SQLite, WAL-safe)
# ---------------------------------------------------------------------------
$gameDb = Join-Path $GameDataDir 'backgammon.db'
if (Test-Path -LiteralPath $gameDb) {
	$gameDir = Join-Path $target 'game'
	New-Item -ItemType Directory -Path $gameDir -Force | Out-Null
	$copy = Join-Path $gameDir 'backgammon.db'
	try {
		if (Test-Path -LiteralPath $SqliteExe) {
			# VACUUM INTO produces a consistent single-file copy even while the
			# server is running in WAL mode.
			& $SqliteExe $gameDb ("VACUUM INTO '{0}';" -f $copy) | Out-Null
			if ($LASTEXITCODE -ne 0) { throw "sqlite3 exited with $LASTEXITCODE" }
		}
		else {
			# Fallback: stop-free copy of all three WAL files. Consistent only if
			# no write happens in between, so it is recorded as a warning.
			Add-Problem "sqlite3.exe not found at $SqliteExe; falling back to a raw file copy of the game database."
			Copy-Item -LiteralPath $gameDb -Destination $copy -Force
			foreach ($suffix in @('-wal', '-shm')) {
				$side = $gameDb + $suffix
				if (Test-Path -LiteralPath $side) {
					Copy-Item -LiteralPath $side -Destination ($copy + $suffix) -Force
				}
			}
		}
		$sizeMb = [math]::Round((Get-Item -LiteralPath $copy).Length / 1MB, 2)
		Write-Log "Game database -> $sizeMb MB"
		Register-Artefact -Path $copy -Kind 'game-db'
	}
	catch {
		Add-Problem "Game database backup failed: $($_.Exception.Message)"
	}
}
else {
	Write-Log "Game database not deployed yet ($gameDb); skipped."
}

# ---------------------------------------------------------------------------
# 6. Manifest
# ---------------------------------------------------------------------------
$totalBytes = ($script:artefacts | Measure-Object -Property Bytes -Sum).Sum
$manifest = [pscustomobject]@{
	Stamp        = $stamp
	CreatedUtc   = (Get-Date).ToUniversalTime().ToString('o')
	HostName     = $env:COMPUTERNAME
	OsVersion    = (Get-CimInstance Win32_OperatingSystem).Caption
	TotalBytes   = [int64]$totalBytes
	Artefacts    = $script:artefacts
	Problems     = $script:problems
}
$manifest | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $target 'manifest.json') -Encoding UTF8

Write-Log ("Backup payload: {0} MB in {1} artefact(s)." -f [math]::Round($totalBytes / 1MB, 1), $script:artefacts.Count)

# ---------------------------------------------------------------------------
# 7. Swap the new set into place (only when the run was clean)
# ---------------------------------------------------------------------------
if ($script:problems.Count -gt 0) {
	Write-Log "Run had problems; discarding the staging set and keeping the previous backup." 'ERROR'
	Remove-Item -LiteralPath $target -Recurse -Force -ErrorAction SilentlyContinue
}
else {
	try {
		if (Test-Path -LiteralPath $currentRoot) {
			Remove-Item -LiteralPath $currentRoot -Recurse -Force
			Write-Log "Removed the previous backup set."
		}

		Move-Item -LiteralPath $target -Destination $currentRoot
		Write-Log "Current backup set is now $currentRoot (taken $stamp)."
	}
	catch {
		Add-Problem "Could not swap the new set into place: $($_.Exception.Message)"
	}
}

# Trim logs older than 60 days.
Get-ChildItem -LiteralPath $logRoot -Filter 'backup-*.log' -ErrorAction SilentlyContinue |
	Where-Object { $_.LastWriteTime -lt (Get-Date).AddDays(-60) } |
	Remove-Item -Force -ErrorAction SilentlyContinue

$freeAfter = Get-FreeGb
Write-Log "Free space after backup: $freeAfter GB."

if ($freeAfter -lt $MinFreeGb) {
	# The set itself is valid; this is an operational warning, not a backup failure.
	Write-Log "Free space $freeAfter GB is below the $MinFreeGb GB floor. Free up space on C:." 'WARN'
}

# ---------------------------------------------------------------------------
# 8. Result
# ---------------------------------------------------------------------------
if ($script:problems.Count -gt 0) {
	Write-Log ("Backup finished with {0} problem(s)." -f $script:problems.Count) 'ERROR'
	exit 1
}

Write-Log "Backup finished successfully."
exit 0
