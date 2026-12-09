@echo off
rem Per-user install of the launcher: copies dist\win-x64, creates shortcuts and an uninstall entry.
setlocal
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0install-launcher.ps1" %*
exit /b %ERRORLEVEL%
