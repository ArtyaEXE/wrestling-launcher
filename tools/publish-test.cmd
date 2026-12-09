@echo off
rem Публикация локального Test из готовой сборки игры: tools\build_game.cmd в arcade.
rem Каталог сборки можно переопределить переменной WWF_GAME_BUILD.
setlocal
set "ROOT=%~dp0.."
if not defined WWF_GAME_BUILD set "WWF_GAME_BUILD=%ROOT%\..\arcade\build\game"
dotnet run --project "%ROOT%\src\WwfLauncher.Publish" -c Release -- --channel test --game-build "%WWF_GAME_BUILD%" %*
exit /b %ERRORLEVEL%
