@echo off
title SCT Makro — Yerel Derleyici
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build.ps1"
if errorlevel 1 (
    echo.
    echo [HATA] Derleme basarisiz oldu.
    pause
    exit /b 1
)
echo.
echo [OK] SCTMakro.exe hazir!
pause
