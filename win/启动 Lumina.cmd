@echo off
set "EXE=%~dp0Lumina\bin\x64\Release\net8.0-windows10.0.19041.0\win-x64\Lumina.exe"
if not exist "%EXE%" (
    echo Building Lumina Release x64...
    powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build.ps1" -SkipTests
)
start "" /D "%~dp0Lumina\bin\x64\Release\net8.0-windows10.0.19041.0\win-x64" "%EXE%"
