@echo off
setlocal
title DeltaForceServer - M1 API
powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0Server\Start-Server.ps1" -Background %*
set "serverExitCode=%ERRORLEVEL%"
echo.
pause
exit /b %serverExitCode%
