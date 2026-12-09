@echo off
setlocal
title Sonora Installer

echo Starting Sonora installer...
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1" %*
set "EXIT_CODE=%ERRORLEVEL%"

echo.
if not "%EXIT_CODE%"=="0" (
    echo Installation failed. Exit code: %EXIT_CODE%
) else (
    echo Sonora installation completed.
)
if "%~1"=="" pause
exit /b %EXIT_CODE%
