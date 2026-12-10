@echo off
chcp 65001 >nul
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build.ps1" %*
set EXITCODE=%ERRORLEVEL%
if %EXITCODE% neq 0 (
    echo.
    echo Build failed ^(exit code %EXITCODE%^).
)
if "%~1"=="" pause
exit /b %EXITCODE%
