@echo off
chcp 65001 >nul
setlocal
title Sonora - 朗声 一键安装

echo 正在启动免管理员安装脚本...
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1" %*
set "EXIT_CODE=%ERRORLEVEL%"

echo.
if not "%EXIT_CODE%"=="0" (
    echo 安装过程中出现错误，退出码：%EXIT_CODE%
) else (
    echo 已完成 Sonora • 朗声 部署。
)
pause
exit /b %EXIT_CODE%
