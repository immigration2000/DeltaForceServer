@echo off
setlocal
powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0Server\Stop-Server.ps1"
set "serverExitCode=%ERRORLEVEL%"
pause
exit /b %serverExitCode%
