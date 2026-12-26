﻿@echo off
chcp 65001 >nul
cd /d "%~dp0"
echo ==== MeritMod multi-version pack ====
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build_pack.ps1"
echo.
pause