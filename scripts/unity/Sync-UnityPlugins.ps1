<#
.SYNOPSIS
    Copies the shared Backgammon assemblies into the Unity project.

.DESCRIPTION
    The Unity client consumes the *same* compiled assemblies the server uses
    (ADR-004, ADR-038). This script is the only supported way to get them into
    Assets/Plugins/Managed; copying by hand drifts.

    Copied:
        Backgammon.Contracts.dll        -> Assets/Plugins/Managed/
        Backgammon.Rules.dll            -> Assets/Plugins/Managed/
        Backgammon.Rules.TavlaAI.dll    -> Assets/Plugins/Managed/
        Backgammon.Client.dll           -> Assets/Plugins/Managed/

    The engine assemblies (Backgammon.Core / .Inference / .UI) and the ONNX
    Runtime native plugin are owned by the engine repository; run its
    tools/sync-unity-plugins.ps1 for those (this script does it for you unless
    -SkipEngine is given).

    The script is idempotent: a file is only copied when the source is newer or
    a different size.

.PARAMETER UnityProject
    Unity project root. Default: F:\Projects\Unity\Tavla3D

.PARAMETER Configuration
    Build configuration. Default: Release

.PARAMETER SkipBuild
    Do not run dotnet build; copy the existing output.

.PARAMETER SkipEngine
    Do not invoke the engine repository's plugin sync script.

.EXAMPLE
    pwsh -File scripts/unity/Sync-UnityPlugins.ps1
#>
[CmdletBinding()]
param(
    [string] $UnityProject = "F:\Projects\Unity\Tavla3D",
    [string] $Configuration = "Release",
    [switch] $SkipBuild,
    [switch] $SkipEngine
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Write-Host "repo root     : $repo"
Write-Host "unity project : $UnityProject"

if (-not (Test-Path (Join-Path $UnityProject "ProjectSettings\ProjectVersion.txt"))) {
    throw "Unity project not found: $UnityProject"
}

if (-not $SkipBuild) {
    Write-Host "`n[1/4] dotnet build ($Configuration) ..."
    & dotnet build (Join-Path $repo "Backgammon.slnx") -c $Configuration --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "dotnet build failed (exit $LASTEXITCODE)" }
}
else {
    Write-Host "`n[1/4] dotnet build skipped (-SkipBuild)"
}

if (-not $SkipEngine) {
    $engineScript = Join-Path (Split-Path -Parent $repo) "TavlaAI_Project\tools\sync-unity-plugins.ps1"
    if (Test-Path $engineScript) {
        Write-Host "`n[2/4] engine plugin sync ..."
        & powershell -NoProfile -ExecutionPolicy Bypass -File $engineScript -UnityProject $UnityProject -Configuration $Configuration -SkipBuild
        if ($LASTEXITCODE -ne 0) { throw "engine plugin sync failed (exit $LASTEXITCODE)" }
    }
    else {
        Write-Host "`n[2/4] engine plugin sync skipped (script not found: $engineScript)"
    }
}
else {
    Write-Host "`n[2/4] engine plugin sync skipped (-SkipEngine)"
}

$managedDir = Join-Path $UnityProject "Assets\Plugins\Managed"
New-Item -ItemType Directory -Force -Path $managedDir | Out-Null

$plan = @(
    @{ Src = Join-Path $repo "src\Backgammon.Contracts\bin\$Configuration\netstandard2.1\Backgammon.Contracts.dll"; Dst = Join-Path $managedDir "Backgammon.Contracts.dll" }
    @{ Src = Join-Path $repo "src\Backgammon.Rules\bin\$Configuration\netstandard2.1\Backgammon.Rules.dll"; Dst = Join-Path $managedDir "Backgammon.Rules.dll" }
    @{ Src = Join-Path $repo "src\Backgammon.Rules.TavlaAI\bin\$Configuration\netstandard2.1\Backgammon.Rules.TavlaAI.dll"; Dst = Join-Path $managedDir "Backgammon.Rules.TavlaAI.dll" }
    @{ Src = Join-Path $repo "src\Backgammon.Client\bin\$Configuration\netstandard2.1\Backgammon.Client.dll"; Dst = Join-Path $managedDir "Backgammon.Client.dll" }
)

Write-Host "`n[3/4] copying shared assemblies ..."
$copied = 0
$skipped = 0
foreach ($item in $plan) {
    if (-not (Test-Path $item.Src)) {
        throw "source missing: $($item.Src)"
    }

    $needsCopy = $true
    if (Test-Path $item.Dst) {
        $srcTime = (Get-Item $item.Src).LastWriteTimeUtc
        $dstTime = (Get-Item $item.Dst).LastWriteTimeUtc
        $srcLen = (Get-Item $item.Src).Length
        $dstLen = (Get-Item $item.Dst).Length
        if ($srcTime -le $dstTime -and $srcLen -eq $dstLen) { $needsCopy = $false }
    }

    if ($needsCopy) {
        Copy-Item -LiteralPath $item.Src -Destination $item.Dst -Force
        Write-Host ("  copied  : {0}" -f (Split-Path -Leaf $item.Dst))
        $copied++
    }
    else {
        Write-Host ("  current : {0}" -f (Split-Path -Leaf $item.Dst))
        $skipped++
    }
}

Write-Host "`n[4/4] summary"
Write-Host "  copied  : $copied"
Write-Host "  current : $skipped"
Write-Host "  total   : $($plan.Count)"
Write-Host "`nNext: open the Unity project and run NuGet > Restore Packages if Assets/packages.config changed."
