@echo off
rem Сборка игры и запись сведений о сборке (commit, dirty, builtUtc) рядом с EXE.
rem Публикация потом берёт ревизию из этих сведений, а не из текущего HEAD.
setlocal
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build-test.ps1" %*
exit /b %ERRORLEVEL%
