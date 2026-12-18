<#
.SYNOPSIS
	Publishes Backgammon.Server and deploys it to the live Windows Server.

.DESCRIPTION
	Wraps the manual procedure from docs/RUNBOOK.md section 13.4 so a deploy is one
	command. The database files (*.db, *.db-wal, *.db-shm) are never overwritten.

	RAM-safe by design. The live host has only 4 GB of RAM. A single Copy-Item of
	the ~22 MB package (or of a large DLL) over WinRM has been observed to exhaust
	the host: wsmprovhost grew to ~2 GB, WinRM stopped spawning hosts and the game
	server started throwing OutOfMemoryException. This script therefore:

	  1. builds a delta package: only files whose hash differs from the remote copy
	     are sent, so a normal deploy is a handful of small DLLs;
	  2. uploads in bounded chunks (default 2 MB) instead of one big transfer;
	  3. never loads the whole package into memory on either side;
	  4. closes the WinRM session as soon as the copy is done and runs the
	     stop/copy/start step from a .bat file, so no long-lived remote PowerShell
	     host is kept alive.

	Use -AllFiles to upload every published file (first install, or after changing a
	model). Even then the upload is chunked.

.PARAMETER ServerAddress
	Live host name or IP. Defaults to 192.227.177.143.

.PARAMETER Credential
	Administrator credential for the live host. Prompted when omitted.

.PARAMETER SkipPublish
	Reuse the existing artifacts\publish folder instead of rebuilding it.

.PARAMETER SkipVerify
	Do not read the remote log / health endpoint after the restart.

.PARAMETER AllFiles
	Upload every published file instead of only the changed ones.

.PARAMETER ChunkBytes
	Upload chunk size in bytes. Defaults to 2 MB; keep it small on low-RAM hosts.

.EXAMPLE
	.\Deploy-Live.ps1 -Credential (Get-Credential Administrator)

.EXAMPLE
	.\Deploy-Live.ps1 -Credential (Get-Credential Administrator) -AllFiles
#>
[CmdletBinding()]
param(
	[string] $ServerAddress = '192.227.177.143',
	[System.Management.Automation.PSCredential] $Credential,
	[string] $RemotePath = 'C:\BackgammonServer',
	[string] $ServiceName = 'BackgammonServer',
	[switch] $SkipPublish,
	[switch] $SkipVerify,
	[switch] $AllFiles,
	[int] $ChunkBytes = 2MB
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$publishDir = Join-Path $repoRoot 'artifacts\publish'
$stageDir = Join-Path $repoRoot 'artifacts\deploy-stage'
$chunkDir = Join-Path $repoRoot 'artifacts\deploy-chunks'
$stageZip = Join-Path $repoRoot 'artifacts\deploy-stage.zip'

$remoteTemp = 'C:\Temp\bgdeploy'
$remoteZip = 'C:\Temp\bgdeploy.zip'

if (-not $Credential) {
	$Credential = Get-Credential -UserName 'Administrator' -Message "Administrator password for $ServerAddress"
}

# ---------------------------------------------------------------------------
# 1. Publish
# ---------------------------------------------------------------------------
if (-not $SkipPublish) {
	Write-Host "==> Publishing to $publishDir" -ForegroundColor Cyan
	if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }
	& dotnet publish (Join-Path $repoRoot 'src\Backgammon.Server\Backgammon.Server.csproj') `
		-c Release -r win-x64 --self-contained false -o $publishDir
	if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE." }
}

# The bot silently degrades without these files, so refuse a package that cannot
# run the neural network.
foreach ($required in @('models\model.onnx', 'models\cube.onnx', 'models\bearoff1_v1.bin', 'onnxruntime.dll')) {
	$full = Join-Path $publishDir $required
	if (-not (Test-Path $full)) { throw "Publish output is missing '$required'. The server would fall back to the heuristic bot." }
}

$changed = New-Object System.Collections.Generic.List[object]

Write-Host "==> Connecting to $ServerAddress" -ForegroundColor Cyan
$session = New-PSSession -ComputerName $ServerAddress -Credential $Credential -Authentication Negotiate
try {
	# -----------------------------------------------------------------------
	# 2. Delta: which files actually differ from the host?
	# -----------------------------------------------------------------------
	$localFiles = Get-ChildItem $publishDir -Recurse -File
	$localRelative = foreach ($f in $localFiles) {
		$relative = $f.FullName.Substring($publishDir.Length + 1)

		# The host owns the database, its journals and its log files.
		if ($relative.EndsWith('.db') -or $relative.EndsWith('.db-wal') -or $relative.EndsWith('.db-shm')) { continue }
		if ($relative.EndsWith('.pdb') -or $relative.EndsWith('.xml')) { continue }

		[pscustomobject]@{
			Relative = $relative
			Hash     = (Get-FileHash $f.FullName -Algorithm SHA256).Hash
			Length   = $f.Length
		}
	}

	$remoteHashes = Invoke-Command -Session $session -ScriptBlock {
		param($RemotePath)
		$result = @{}
		Get-ChildItem $RemotePath -Recurse -File -ErrorAction SilentlyContinue |
			Where-Object { $_.Extension -notin '.db', '.db-wal', '.db-shm', '.log', '.pdb', '.xml' } |
			ForEach-Object {
				$rel = $_.FullName.Substring($RemotePath.Length + 1)
				$result[$rel] = (Get-FileHash $_.FullName -Algorithm SHA256).Hash
			}
		$result
	} -ArgumentList $RemotePath

	foreach ($entry in $localRelative) {
		$remoteHash = $null
		if ($remoteHashes.ContainsKey($entry.Relative)) { $remoteHash = $remoteHashes[$entry.Relative] }

		if ($AllFiles -or $remoteHash -ne $entry.Hash) {
			$changed.Add($entry)
		}
	}

	$changedBytes = 0
	foreach ($entry in $changed) { $changedBytes += $entry.Length }
	Write-Host ("    {0} file(s) to send, {1:N1} MB total" -f $changed.Count, ($changedBytes / 1MB))

	if ($changed.Count -eq 0) {
		Write-Host "==> Nothing to deploy; the host is already up to date." -ForegroundColor Green
		return
	}

	foreach ($entry in $changed) {
		Write-Host ("      {0} ({1:N0} KB)" -f $entry.Relative, ($entry.Length / 1KB))
	}

	# -----------------------------------------------------------------------
	# 3. Stage, chunk and upload (bounded memory on both sides)
	# -----------------------------------------------------------------------
	foreach ($dir in @($stageDir, $chunkDir)) {
		if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }
		New-Item -ItemType Directory $dir -Force | Out-Null
	}

	foreach ($entry in $changed) {
		$source = Join-Path $publishDir $entry.Relative
		$target = Join-Path $stageDir $entry.Relative
		$targetDir = Split-Path $target -Parent
		if (-not (Test-Path $targetDir)) { New-Item -ItemType Directory $targetDir -Force | Out-Null }
		Copy-Item $source $target -Force
	}

	if (Test-Path $stageZip) { Remove-Item $stageZip -Force }
	Compress-Archive -Path (Join-Path $stageDir '*') -DestinationPath $stageZip -Force
	Write-Host ("    staged zip {0:N1} MB" -f ((Get-Item $stageZip).Length / 1MB))

	$partNames = New-Object System.Collections.Generic.List[string]
	$buffer = New-Object byte[] $ChunkBytes
	$input = [System.IO.File]::OpenRead($stageZip)
	try {
		$index = 0
		while (($read = $input.Read($buffer, 0, $buffer.Length)) -gt 0) {
			$partPath = Join-Path $chunkDir ('part{0:D3}' -f $index)
			$out = [System.IO.File]::Create($partPath)
			try { $out.Write($buffer, 0, $read) } finally { $out.Dispose() }
			$partNames.Add([System.IO.Path]::GetFileName($partPath))
			$index++
		}
	}
	finally {
		$input.Dispose()
	}

	Write-Host ("    uploading {0} part(s)" -f $partNames.Count) -ForegroundColor Cyan

	Invoke-Command -Session $session -ScriptBlock {
		param($RemoteTemp)
		Remove-Item $RemoteTemp -Recurse -Force -ErrorAction SilentlyContinue
		New-Item -ItemType Directory $RemoteTemp -Force | Out-Null
	} -ArgumentList $remoteTemp

	foreach ($part in $partNames) {
		Copy-Item (Join-Path $chunkDir $part) -Destination (Join-Path $remoteTemp $part) -ToSession $session -Force
	}

	Invoke-Command -Session $session -ScriptBlock {
		param($RemoteTemp, $RemoteZip)
		$parts = Get-ChildItem $RemoteTemp -File | Sort-Object Name
		$dest = [System.IO.File]::Create($RemoteZip)
		try {
			$copyBuffer = New-Object byte[] (1MB)
			foreach ($part in $parts) {
				$source = [System.IO.File]::OpenRead($part.FullName)
				try {
					while (($read = $source.Read($copyBuffer, 0, $copyBuffer.Length)) -gt 0) {
						$dest.Write($copyBuffer, 0, $read)
					}
				}
				finally { $source.Dispose() }
			}
		}
		finally { $dest.Dispose() }

		Remove-Item $RemoteTemp -Recurse -Force -ErrorAction SilentlyContinue
		"reassembled $($parts.Count) part(s): $((Get-Item $RemoteZip).Length) bytes"
	} -ArgumentList $remoteTemp, $remoteZip

	# -----------------------------------------------------------------------
	# 4. Stop / apply / start from a short-lived batch file
	# -----------------------------------------------------------------------
	Write-Host "==> Deploying" -ForegroundColor Cyan

	$bat = @"
@echo off
set LOG=C:\Temp\bgdeploy.log
echo === start %DATE% %TIME% > "%LOG%"
sc stop $ServiceName >> "%LOG%" 2>&1
timeout /t 5 /nobreak > nul
rmdir /S /Q C:\Temp\bgstage >nul 2>&1
mkdir C:\Temp\bgstage >> "%LOG%" 2>&1
powershell -NoProfile -Command "Expand-Archive -Path '$remoteZip' -DestinationPath 'C:\Temp\bgstage' -Force" >> "%LOG%" 2>&1
robocopy C:\Temp\bgstage $RemotePath /E /NFL /NDL /NJH /NJS /R:1 /W:1 /XF *.db *.db-wal *.db-shm >> "%LOG%" 2>&1
echo robocopy_exit=%ERRORLEVEL% >> "%LOG%"
sc start $ServiceName >> "%LOG%" 2>&1
timeout /t 15 /nobreak > nul
sc query $ServiceName >> "%LOG%" 2>&1
powershell -NoProfile -Command "try { (Invoke-RestMethod 'http://localhost:5003/health' -TimeoutSec 10).status } catch { 'health_failed' }" >> "%LOG%" 2>&1
rmdir /S /Q C:\Temp\bgstage >nul 2>&1
del /F /Q $remoteZip >nul 2>&1
echo === done >> "%LOG%"
"@

	$batLocal = Join-Path $chunkDir 'apply.bat'
	Set-Content -Path $batLocal -Value $bat -Encoding ASCII
	Copy-Item $batLocal -Destination 'C:\Temp\bgapply.bat' -ToSession $session -Force

	# Win32_Process keeps the apply step alive after the WinRM session closes.
	$startedPid = Invoke-Command -Session $session -ScriptBlock {
		$proc = Invoke-CimMethod -ClassName Win32_Process -MethodName Create `
			-Arguments @{ CommandLine = 'cmd /c C:\Temp\bgapply.bat' }
		if ($proc.ReturnValue -ne 0) { throw "Could not start the deploy batch (rc=$($proc.ReturnValue))." }
		$proc.ProcessId
	}
	Write-Host "    apply started (pid $startedPid)"
}
finally {
	Remove-PSSession $session -ErrorAction SilentlyContinue
}

# ---------------------------------------------------------------------------
# 5. Wait for the batch, then verify
# ---------------------------------------------------------------------------
Start-Sleep -Seconds 40

if (-not $SkipVerify) {
	Write-Host "==> Verifying" -ForegroundColor Cyan
	$session = New-PSSession -ComputerName $ServerAddress -Credential $Credential -Authentication Negotiate
	try {
		$verify = Invoke-Command -Session $session -ScriptBlock {
			param($RemotePath)
			$health = try { Invoke-RestMethod 'http://localhost:5003/health' -TimeoutSec 10 } catch { $null }
			$log = Get-ChildItem (Join-Path $RemotePath 'logs') -Filter '*.log' -ErrorAction SilentlyContinue |
				Sort-Object LastWriteTime -Descending | Select-Object -First 1
			[pscustomobject]@{
				Health = if ($health) { $health.status } else { 'unreachable' }
				Brain  = if ($log) { (Get-Content $log.FullName | Select-String -Pattern 'Bot brain' | Select-Object -Last 1).Line } else { $null }
				Rules  = if ($log) { (Get-Content $log.FullName | Select-String -Pattern 'Game rules' | Select-Object -Last 1).Line } else { $null }
				Cube   = if ($log) { (Get-Content $log.FullName | Select-String -Pattern 'Cube adviser' | Select-Object -Last 1).Line } else { $null }
				FreeMB = [math]::Round((Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory / 1024)
			}
		} -ArgumentList $RemotePath

		Write-Host "    health=$($verify.Health) freeRAM=$($verify.FreeMB) MB"
		Write-Host "    $($verify.Rules)"
		Write-Host "    $($verify.Brain)"
		Write-Host "    $($verify.Cube)"

		if ($verify.Health -ne 'ok') { throw "Health endpoint did not report ok after the restart." }
		if ($verify.Brain -and $verify.Brain -match 'NOT in use') {
			throw "The server started but the neural network is NOT in use. Check $RemotePath\models."
		}
	}
	finally {
		Remove-PSSession $session -ErrorAction SilentlyContinue
	}
}

foreach ($dir in @($stageDir, $chunkDir)) {
	if (Test-Path $dir) { Remove-Item $dir -Recurse -Force -ErrorAction SilentlyContinue }
}
if (Test-Path $stageZip) { Remove-Item $stageZip -Force -ErrorAction SilentlyContinue }

Write-Host "==> Done" -ForegroundColor Green
