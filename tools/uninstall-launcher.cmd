@echo off
rem Removes the per-user launcher install. Game files and profiles stay unless -PurgeGameData.
setlocal
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0uninstall-launcher.ps1" %*
exit /b %ERRORLEVEL%
