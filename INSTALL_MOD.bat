@echo off
chcp 65001 >nul
title GTA V VR ModPack v4.0 Installer
if exist "%~dp0ModPack\install_modpack.ps1" (
    powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0ModPack\install_modpack.ps1"
) else (
    powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0install_modpack.ps1"
)
echo.
pause
