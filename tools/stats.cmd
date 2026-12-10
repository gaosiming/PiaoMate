@echo off
chcp 65001 >nul
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0stats.ps1" -Open %*
set EXITCODE=%ERRORLEVEL%
if %EXITCODE% neq 0 (
    echo.
    echo Stats failed ^(exit code %EXITCODE%^).
    pause
)
exit /b %EXITCODE%
