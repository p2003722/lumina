@echo off
chcp 65001 >nul
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0install_app.ps1"
if %ERRORLEVEL% NEQ 0 (
    echo 安装失败，错误码: %ERRORLEVEL%
    pause
    exit /b %ERRORLEVEL%
)
