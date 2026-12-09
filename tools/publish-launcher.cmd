@echo off
rem Publishes a launcher build into the local update channel (default %LOCALAPPDATA%\WWF\launcher-updates).
setlocal
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0publish-launcher.ps1" %*
exit /b %ERRORLEVEL%
