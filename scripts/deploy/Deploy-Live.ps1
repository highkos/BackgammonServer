<#
.SYNOPSIS
	Publishes Backgammon.Server and deploys it to the live Windows Server over WinRM.

.DESCRIPTION
	Wraps the manual procedure from docs/RUNBOOK.md section 13.4 so a deploy is one
	command. The database files (*.db, *.db-wal, *.db-shm) are never overwritten.

	WinRM on the live host is restricted to a single admin IP
	(firewall rule BG-WinRM-5985-AdminOnly). If the connection fails with
	"WinRM cannot complete the operation", the rule no longer matches your
	current public IP - see docs/RUNBOOK.md section 13.7.

.PARAMETER ServerAddress
	Live host name or IP. Defaults to 192.227.177.143.

.PARAMETER Credential
	Administrator credential for the live host. Prompted when omitted.

.PARAMETER SkipPublish
	Reuse the existing artifacts\publish folder instead of rebuilding it.

.PARAMETER SkipVerify
	Do not read the remote log / health endpoint after the restart.

.EXAMPLE
	.\Deploy-Live.ps1 -Credential (Get-Credential Administrator)
#>
[CmdletBinding()]
param(
	[string] $ServerAddress = '192.227.177.143',
	[System.Management.Automation.PSCredential] $Credential,
	[string] $RemotePath = 'C:\BackgammonServer',
	[string] $ServiceName = 'BackgammonServer',
	[switch] $SkipPublish,
	[switch] $SkipVerify
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$publishDir = Join-Path $repoRoot 'artifacts\publish'
$zipPath = Join-Path $repoRoot 'artifacts\bg-publish.zip'

if (-not $Credential) {
	$Credential = Get-Credential -UserName 'Administrator' -Message "Administrator password for $ServerAddress"
}

if (-not $SkipPublish) {
	Write-Host "==> Publishing to $publishDir" -ForegroundColor Cyan
	if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }
	& dotnet publish (Join-Path $repoRoot 'src\Backgammon.Server\Backgammon.Server.csproj') `
		-c Release -r win-x64 --self-contained false -o $publishDir
	if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE." }
}

# The bot brain silently degrades to the heuristic scorer without these files,
# so refuse to ship a package that cannot run the neural network.
foreach ($required in @('models\model.onnx', 'models\bearoff1_v1.bin', 'onnxruntime.dll')) {
	$full = Join-Path $publishDir $required
	if (-not (Test-Path $full)) { throw "Publish output is missing '$required'. The server would fall back to the heuristic bot." }
}

Write-Host "==> Packaging" -ForegroundColor Cyan
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
Compress-Archive -Path (Join-Path $publishDir '*') -DestinationPath $zipPath -Force
Write-Host ("    {0:N1} MB" -f ((Get-Item $zipPath).Length / 1MB))

Write-Host "==> Connecting to $ServerAddress" -ForegroundColor Cyan
$session = New-PSSession -ComputerName $ServerAddress -Credential $Credential -Authentication Negotiate
try {
	Copy-Item $zipPath -Destination 'C:\Temp\bg-publish.zip' -ToSession $session -Force

	Write-Host "==> Deploying" -ForegroundColor Cyan
	$result = Invoke-Command -Session $session -ScriptBlock {
		param($RemotePath, $ServiceName)

		Stop-Service $ServiceName -Force
		Start-Sleep -Seconds 3

		Remove-Item -Recurse -Force 'C:\Temp\bg-deploy' -ErrorAction SilentlyContinue
		Expand-Archive 'C:\Temp\bg-publish.zip' 'C:\Temp\bg-deploy' -Force

		# data/ and logs/ live outside the package; the database is never touched.
		robocopy 'C:\Temp\bg-deploy' $RemotePath /E /NFL /NDL /NJH /NJS /R:1 /W:1 `
			/XF '*.db' '*.db-wal' '*.db-shm' | Out-Null
		$roboExit = $LASTEXITCODE

		Start-Service $ServiceName
		Start-Sleep -Seconds 10

		[pscustomobject]@{
			RobocopyExit = $roboExit
			Status       = (Get-Service $ServiceName).Status
			Models       = @(Get-ChildItem (Join-Path $RemotePath 'models') -File -ErrorAction SilentlyContinue).Count
		}
	} -ArgumentList $RemotePath, $ServiceName

	# robocopy exit codes 0-7 are success; 8+ is a real failure.
	if ($result.RobocopyExit -ge 8) { throw "robocopy failed with exit code $($result.RobocopyExit)." }
	Write-Host "    service=$($result.Status) models=$($result.Models) robocopy=$($result.RobocopyExit)"

	if (-not $SkipVerify) {
		Write-Host "==> Verifying" -ForegroundColor Cyan
		$verify = Invoke-Command -Session $session -ScriptBlock {
			param($RemotePath)
			$health = try { Invoke-RestMethod 'http://localhost:5003/health' -TimeoutSec 10 } catch { $null }
			$log = Get-ChildItem (Join-Path $RemotePath 'logs') -Filter '*.log' -ErrorAction SilentlyContinue |
				Sort-Object LastWriteTime -Descending | Select-Object -First 1
			[pscustomobject]@{
				Health = if ($health) { $health.status } else { 'unreachable' }
				Brain  = if ($log) { (Get-Content $log.FullName | Select-String -Pattern "Bot brain" | Select-Object -Last 1).Line } else { $null }
				Rules  = if ($log) { (Get-Content $log.FullName | Select-String -Pattern "Game rules" | Select-Object -Last 1).Line } else { $null }
			}
		} -ArgumentList $RemotePath

		Write-Host "    health=$($verify.Health)"
		Write-Host "    $($verify.Rules)"
		Write-Host "    $($verify.Brain)"

		if ($verify.Health -ne 'ok') { throw "Health endpoint did not report ok after the restart." }
		if ($verify.Brain -and $verify.Brain -match 'NOT in use') {
			throw "The server started but the neural network is NOT in use. Check $RemotePath\models."
		}
	}
}
finally {
	Remove-PSSession $session -ErrorAction SilentlyContinue
}

Write-Host "==> Done" -ForegroundColor Green
