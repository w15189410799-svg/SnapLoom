#!/usr/bin/env pwsh
param(
    [int]$WarmupIterations = 5,
    [int]$Iterations = 40
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$projectPath = Join-Path $repoRoot 'tools/CaptureBltBenchmark/CaptureBltBenchmark.csproj'

dotnet run --project $projectPath -c Release -- $WarmupIterations $Iterations
exit $LASTEXITCODE
