param(
    [switch]$SkipBuild,
    [switch]$NoLaunch,
    [switch]$Uninstall
)

$ErrorActionPreference = 'Stop'
$winDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$installDir = Join-Path $env:LOCALAPPDATA "Programs\Lumina"
$targetExe = Join-Path $installDir "Lumina.exe"
$startMenuDir = [Environment]::GetFolderPath('Programs')
$shortcutPath = Join-Path $startMenuDir "Lumina.lnk"
$runRegPath = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"

if ($Uninstall) {
    Write-Host "Stopping Lumina..."
    Stop-Process -Name Lumina -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 300

    if (Test-Path $runRegPath) {
        Remove-ItemProperty -Path $runRegPath -Name "Lumina" -ErrorAction SilentlyContinue
    }
    if (Test-Path $shortcutPath) {
        Remove-Item $shortcutPath -Force -ErrorAction SilentlyContinue
    }
    if (Test-Path $installDir) {
        Remove-Item $installDir -Recurse -Force
    }
    Write-Host "Lumina uninstalled from $installDir"
    exit 0
}

$buildOutDir = Join-Path $winDir "Lumina\bin\x64\Release\net8.0-windows10.0.19041.0\win-x64"
$builtExe = Join-Path $buildOutDir "Lumina.exe"

if ((-not $SkipBuild) -or (-not (Test-Path $builtExe))) {
    powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $winDir "build.ps1") -Configuration Release -SkipTests
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

if (-not (Test-Path $builtExe)) {
    throw "Build output not found: $builtExe"
}

Write-Host "Stopping running Lumina instance (if any)..."
Stop-Process -Name Lumina -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 400

Write-Host "Installing Lumina to $installDir ..."
if (Test-Path $installDir) {
    Remove-Item $installDir -Recurse -Force
}
New-Item -ItemType Directory -Path $installDir -Force | Out-Null
Copy-Item -Path (Join-Path $buildOutDir "*") -Destination $installDir -Recurse -Force

Write-Host "Creating Start Menu shortcut: $shortcutPath"
$wsh = New-Object -ComObject WScript.Shell
$sc = $wsh.CreateShortcut($shortcutPath)
$sc.TargetPath = $targetExe
$sc.WorkingDirectory = $installDir
$iconPath = Join-Path $installDir "Assets\app.ico"
if (Test-Path $iconPath) {
    $sc.IconLocation = "$iconPath,0"
}
$sc.Description = "Lumina Display & Audio Control Center"
$sc.Save()

Write-Host "Registering Windows login auto-start..."
if (-not (Test-Path $runRegPath)) {
    New-Item -Path $runRegPath -Force | Out-Null
}
Set-ItemProperty -Path $runRegPath -Name "Lumina" -Value "`"$targetExe`" --autostart"

$settingsDir = Join-Path $env:LOCALAPPDATA "Lumina"
$settingsPath = Join-Path $settingsDir "settings.json"
if (Test-Path $settingsPath) {
    try {
        $cfg = Get-Content $settingsPath -Raw -Encoding UTF8 | ConvertFrom-Json
        $cfg.LaunchAtLogin = $true
        $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
        [System.IO.File]::WriteAllText($settingsPath, ($cfg | ConvertTo-Json -Depth 10), $utf8NoBom)
    } catch {
        Write-Host "Note: Could not update existing settings.json LaunchAtLogin flag."
    }
} else {
    New-Item -ItemType Directory -Path $settingsDir -Force | Out-Null
    $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
    [System.IO.File]::WriteAllText($settingsPath, "{`n  `"LaunchAtLogin`": true`n}", $utf8NoBom)
}

if (-not $NoLaunch) {
    Write-Host "Launching installed Lumina..."
    Start-Process -FilePath $targetExe -WorkingDirectory $installDir
}

Write-Host "=========================================="
Write-Host "Installation Complete!"
Write-Host "  App Path   : $targetExe"
Write-Host "  Start Menu : $shortcutPath"
Write-Host "  Auto-Start : Enabled (--autostart)"
Write-Host "=========================================="
