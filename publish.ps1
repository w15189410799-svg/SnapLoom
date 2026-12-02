#!/usr/bin/env pwsh
[CmdletBinding()]
param(
    [ValidateSet('win-x64', 'win-arm64')]
    [string]$Runtime = 'win-x64',

    [ValidateSet('Release', 'Debug')]
    [string]$Configuration = 'Release',

    [string]$Version = '1.6.1',

    [switch]$SelfContained,

    [switch]$SingleFile,

    [switch]$ReadyToRun,

    [switch]$IncludeSymbols,

    [switch]$SkipChecks,

    [switch]$NoZip,

    [string]$OutputRoot = ''
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$projectPath = Join-Path $repoRoot 'src/ScreenshotApp.App.Windows/ScreenshotApp.App.Windows.csproj'
$workerProjectPath = Join-Path $repoRoot 'src/ScreenshotApp.OcrWorker/ScreenshotApp.OcrWorker.csproj'
$publishRoot = if ([string]::IsNullOrWhiteSpace($OutputRoot)) {
    Join-Path $repoRoot 'publish'
}
else {
    [System.IO.Path]::GetFullPath($OutputRoot)
}

$isSelfContained = $SelfContained.IsPresent
$modeTag = if ($isSelfContained) { 'sc' } else { 'fd' }
$bundleTag = if ($SingleFile) { '-singlefile' } else { '' }
$artifactName = "SnapLoom-v$Version-$Runtime-$modeTag$bundleTag"
$publishDir = Join-Path $publishRoot $artifactName
$zipPath = Join-Path $publishRoot "$artifactName.zip"

Push-Location $repoRoot
try {
    if (-not $SkipChecks) {
        Write-Host '==> [1/3] Running quality gate (./check.ps1)...' -ForegroundColor Cyan
        & (Join-Path $repoRoot 'check.ps1')
        if ($LASTEXITCODE -ne 0) {
            throw "check.ps1 failed with exit code $LASTEXITCODE."
        }
    }
    else {
        Write-Host '==> [1/3] Skipping check.ps1 (-SkipChecks specified).' -ForegroundColor Yellow
    }

    if (Test-Path $publishDir) {
        Remove-Item -Path $publishDir -Recurse -Force
    }
    New-Item -ItemType Directory -Path $publishDir -Force | Out-Null

    Write-Host "==> [2/3] Publishing $artifactName..." -ForegroundColor Cyan
    $dotnetArgs = @(
        'publish', $projectPath,
        '-c', $Configuration,
        '-r', $Runtime,
        '-o', $publishDir,
        '--nologo',
        "-p:Version=$Version",
        "-p:SelfContained=$($isSelfContained.ToString().ToLowerInvariant())"
    )

    if (-not $IncludeSymbols) {
        $dotnetArgs += '-p:DebugType=none'
        $dotnetArgs += '-p:DebugSymbols=false'
    }

    if ($SingleFile) {
        $dotnetArgs += '-p:PublishSingleFile=true'
        if ($isSelfContained) {
            $dotnetArgs += '-p:EnableCompressionInSingleFile=true'
        }
        $dotnetArgs += '-p:IncludeNativeLibrariesForSelfExtract=true'
    }

    if ($ReadyToRun) {
        $dotnetArgs += '-p:PublishReadyToRun=true'
    }

    & dotnet @dotnetArgs
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed with exit code $LASTEXITCODE."
    }

    $entryExe = Join-Path $publishDir 'ScreenshotApp.App.Windows.exe'
    if (-not (Test-Path $entryExe)) {
        throw "Expected published executable not found: $entryExe"
    }

    $workerPublishDir = Join-Path $publishDir 'ocr-worker'
    Write-Host "==> [2b/3] Publishing isolated OcrWorker into $workerPublishDir..." -ForegroundColor Cyan
    $workerDotnetArgs = @(
        'publish', $workerProjectPath,
        '-c', $Configuration,
        '-r', $Runtime,
        '-o', $workerPublishDir,
        '--nologo',
        "-p:Version=$Version",
        '-p:SelfContained=false'
    )

    if (-not $IncludeSymbols) {
        $workerDotnetArgs += '-p:DebugType=none'
        $workerDotnetArgs += '-p:DebugSymbols=false'
    }

    & dotnet @workerDotnetArgs
    if ($LASTEXITCODE -ne 0) {
        throw "OcrWorker dotnet publish failed with exit code $LASTEXITCODE."
    }

    $workerEntryExe = Join-Path $workerPublishDir 'ScreenshotApp.OcrWorker.exe'
    if (-not (Test-Path $workerEntryExe)) {
        throw "Expected published OcrWorker executable not found: $workerEntryExe"
    }

    $files = @(Get-ChildItem -Path $publishDir -Recurse -File)

    # 发版零主包膨胀与物理隔离硬门禁：严禁发布包混入 onnxruntime 原生库、Linux .so、任何 .onnx 模型，
    # 且 OcrWorker 托管依赖不得泄漏到主程序根目录。
    $forbiddenBloat = @(
        $files | Where-Object {
            $_.Name -ieq 'onnxruntime.dll' -or
            $_.Name -ilike 'onnxruntime_providers_*.dll' -or
            $_.Name -ilike 'libonnxruntime*' -or
            $_.Extension -ieq '.onnx' -or
            $_.Extension -ieq '.so' -or
            $_.Name -ilike '*.so.*'
        }
    )
    if ($forbiddenBloat.Count -gt 0) {
        $bloatList = ($forbiddenBloat | ForEach-Object { $_.FullName }) -join '; '
        throw "Publish bloat gate violated! Forbidden native/model files found: $bloatList"
    }

    $rootFiles = @(Get-ChildItem -Path $publishDir -File)
    $leakedWorkerDeps = @(
        $rootFiles | Where-Object {
            $_.Name -ieq 'RapidOcrNet.dll' -or
            $_.Name -ieq 'Microsoft.ML.OnnxRuntime.dll' -or
            $_.Name -ieq 'ScreenshotApp.OcrWorker.exe'
        }
    )
    if ($leakedWorkerDeps.Count -gt 0) {
        $leakedList = ($leakedWorkerDeps | ForEach-Object { $_.Name }) -join ', '
        throw "Publish isolation gate violated! OcrWorker assemblies leaked into main app directory: $leakedList"
    }

    $totalBytes = ($files | Measure-Object -Property Length -Sum).Sum
    $totalMb = [Math]::Round($totalBytes / 1MB, 2)

    Write-Host "    Published $($files.Count) file(s), total $totalMb MB (0 onnxruntime.dll / 0 .onnx / 0 .so verified)." -ForegroundColor Green
    Write-Host "    Executable: $entryExe" -ForegroundColor Green
    Write-Host "    OcrWorker:  $workerEntryExe" -ForegroundColor Green

    if (-not $NoZip) {
        Write-Host "==> [3/3] Creating portable archive ($zipPath)..." -ForegroundColor Cyan
        if (Test-Path $zipPath) {
            Remove-Item -Path $zipPath -Force
        }

        Compress-Archive -Path (Join-Path $publishDir '*') -DestinationPath $zipPath -CompressionLevel Optimal
        $zipMb = [Math]::Round((Get-Item $zipPath).Length / 1MB, 2)
        Write-Host "    Archive ready: $zipPath ($zipMb MB)" -ForegroundColor Green
    }
    else {
        Write-Host '==> [3/3] Skipping zip archive (-NoZip specified).' -ForegroundColor Yellow
    }

    Write-Host "`nPUBLISH SUCCEEDED." -ForegroundColor Green
}
finally {
    Pop-Location
}
