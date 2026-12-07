@echo off
cd /d "%~dp0"
set "SRC=%~1"
if "%SRC:~-1%"=="\" set "SRC=%SRC:~0,-1%"
if "%SRC%"=="" (
  echo 把新版本文件夹拖到这个 bat 上。
  echo 例如桌面上的 ScoreCardUWB_v1.0.0_1_20261204_122009
  echo.
  pause
  exit /b 1
)
net session >nul 2>&1
if errorlevel 1 (
  powershell -NoProfile -Command "Start-Process -Verb RunAs -FilePath '%~f0' -ArgumentList '%SRC%'"
  exit /b
)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0update-scorecard.ps1" -SourcePath "%SRC%"
echo.
pause
