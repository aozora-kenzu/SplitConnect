@echo off
setlocal

REM Build and publish portable SplitConnect (ASCII-only + CRLF)
set "NO_PAUSE=0"
if /I "%~1"=="--no-pause" set "NO_PAUSE=1"

powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\publish.ps1"
if errorlevel 1 (
    echo.
    echo [ERROR] Build or publish failed. Review the messages above.
    if "%NO_PAUSE%"=="0" pause
    exit /b 1
)

echo.
echo [OK] SplitConnect portable build completed successfully.
if "%NO_PAUSE%"=="0" pause
exit /b 0
