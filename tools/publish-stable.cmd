@echo off
rem Импорт Stable из проверенной сборки игры. Каталог сборки — WWF_GAME_BUILD.
setlocal
set "ROOT=%~dp0.."
if not defined WWF_GAME_BUILD set "WWF_GAME_BUILD=%ROOT%\..\arcade\build\game"
dotnet run --project "%ROOT%\src\WwfLauncher.Publish" -c Release -- --channel stable --game-build "%WWF_GAME_BUILD%" %*
exit /b %ERRORLEVEL%
