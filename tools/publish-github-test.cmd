@echo off
setlocal
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0publish-github-test.ps1" %*
exit /b %ERRORLEVEL%
