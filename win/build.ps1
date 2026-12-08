param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [switch]$SkipTests
)

$ErrorActionPreference = 'Stop'
$winDir = Split-Path -Parent $MyInvocation.MyCommand.Path

# Prefer user-local .NET 8 SDK when global dotnet has no SDKs
$localDotnet = Join-Path $env:LOCALAPPDATA "Microsoft\dotnet"
if (Test-Path (Join-Path $localDotnet "dotnet.exe")) {
    $env:PATH = "$localDotnet;$env:PATH"
}

Write-Host "=========================================="
Write-Host "Generating Windows icons..."
Write-Host "=========================================="
powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $winDir "generate_icons.ps1")
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "=========================================="
Write-Host "Building Lumina (Windows / WinUI 3) [$Configuration|x64]..."
Write-Host "=========================================="
dotnet build (Join-Path $winDir "Lumina.sln") -c $Configuration -p:Platform=x64
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

if (-not $SkipTests) {
    Write-Host "=========================================="
    Write-Host "Running unit tests..."
    Write-Host "=========================================="
    dotnet test (Join-Path $winDir "Lumina.Tests\Lumina.Tests.csproj") -c $Configuration -p:Platform=x64 --no-build
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

$exe = Join-Path $winDir "Lumina\bin\x64\$Configuration\net8.0-windows10.0.19041.0\win-x64\Lumina.exe"
Write-Host "Build completed: $exe"
