#!/usr/bin/env pwsh
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
Push-Location $repoRoot

try {
    Write-Host "==> [1/4] Checking architecture isolation rules..." -ForegroundColor Cyan
    $pureProjects = @(
        'src/ScreenshotApp.Core/ScreenshotApp.Core.csproj',
        'src/ScreenshotApp.Platform.Abstractions/ScreenshotApp.Platform.Abstractions.csproj'
    )
    foreach ($proj in $pureProjects) {
        $content = Get-Content -Raw $proj
        if ($content -match 'net8\.0-windows|UseWPF|UseWindowsForms|ScreenshotApp\.Platform\.Windows') {
            throw "Architecture boundary violated in $proj : pure core/abstractions must not depend on Windows/WPF."
        }
    }

    $mcpProject = 'src/ScreenshotApp.Mcp/ScreenshotApp.Mcp.csproj'
    $mcpContent = Get-Content -Raw $mcpProject
    $mcpCheckContent = [regex]::Replace($mcpContent, '<InternalsVisibleTo\s+Include="[^"]*\.Tests"\s*/>', '')
    if ($mcpCheckContent -match 'net8\.0-windows|UseWPF|UseWindowsForms|ScreenshotApp\.Core|ScreenshotApp\.Platform\.Windows|SkiaSharp|RapidOcr|OnnxRuntime|ModelContextProtocol|Sqlite|SQLitePCLRaw') {
        throw "Architecture boundary violated in $mcpProject : SnapLoom.Mcp must stay pure net8.0 with zero Windows/WPF/Core/History/SkiaSharp/OCR/SQLite/MCP-SDK dependencies."
    }

    $srcProjects = Get-ChildItem -Path 'src' -Recurse -Filter '*.csproj'
    foreach ($srcProj in $srcProjects) {
        $srcContent = Get-Content -Raw $srcProj.FullName
        if ($srcContent -match 'Microsoft\.Data\.Sqlite|SQLitePCLRaw|System\.Data\.SQLite|e_sqlite3') {
            throw "Zero-SQLite architecture guard violated in $($srcProj.FullName) : SnapLoom must stay zero-SQLite."
        }
        if ($srcContent -match 'FFMpegCore|FFmpeg\.AutoGen|Xabe\.FFmpeg|MediaToolkit|ScreenRecorderLib|SharpAvi|Accord\.Video|OpenCvSharp|NAudio') {
            throw "Zero-FFmpeg architecture guard violated in $($srcProj.FullName) : SnapLoom must stay zero-FFmpeg and free of heavy A/V wrapper dependencies."
        }
    }
    Write-Host "    Architecture isolation OK." -ForegroundColor Green

    Write-Host "==> [2/4] Building solution (dotnet build)..." -ForegroundColor Cyan
    dotnet build ScreenshotApp.sln --nologo
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet build failed with exit code $LASTEXITCODE."
    }

    Write-Host "==> [3/4] Running unit tests (dotnet test)..." -ForegroundColor Cyan
    dotnet test ScreenshotApp.sln --no-build --nologo -m:1 --verbosity normal
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet test failed with exit code $LASTEXITCODE."
    }

    Write-Host "==> [4/4] Verifying code formatting (dotnet format --verify-no-changes)..." -ForegroundColor Cyan
    dotnet format ScreenshotApp.sln --verify-no-changes --no-restore --verbosity minimal
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet format check failed. Run 'dotnet format ScreenshotApp.sln' to fix formatting issues."
    }

    Write-Host "`nALL CHECKS PASSED." -ForegroundColor Green
}
finally {
    Pop-Location
}
