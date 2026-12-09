# wrestling-launcher

Локальный Windows-лаунчер WWF с каналами Stable и Test. Первый цикл — P1 по плану:
две карточки, общие файлы игры и раздельные профили, установка Test в выбранную папку,
обновление Test №1 → №2, запуск игры без окна консоли.

План и требования: [docs/handoff/windows-launcher-plan.md](docs/handoff/windows-launcher-plan.md).

## Состав

| Путь | Что это |
| --- | --- |
| `src/WwfLauncher.Core` | Настройки, каталог локального источника, установка/обновление версий, профили, запуск игры и журналы |
| `src/WwfLauncher` | WPF-приложение: настройка папки, карточки Stable и Test, действие «Установить / Обновить / Играть» |
| `src/WwfLauncher.Publish` | Команда `publish-local-test`: собирает версию из готовой сборки игры в локальный источник |
| `src/WwfLauncher.Acceptance` | Неинтерактивная приёмка P1: установка, обновление, запуск, проверка профилей |
| `tools` | Обёртки команд для пользователя |

## Требования

Windows 11 x64, .NET SDK 9.0.307 (закреплён в `global.json`). Целевой рантайм —
`net9.0-windows` без установленного .NET 10; переход на .NET 10 LTS запланирован
до P2. Лаунчер публикуется self-contained `win-x64`, игроку ставить рантайм не нужно.

## Сборка и запуск

```powershell
dotnet build src/WwfLauncher -c Release
dotnet run --project src/WwfLauncher -c Release
```

Публикация лаунчера:

```powershell
dotnet publish src/WwfLauncher -c Release -r win-x64 --self-contained true -o dist/win-x64
```

## Публикация Test

```powershell
tools\publish-test.cmd "Краткое описание изменений"
```

Сборка игры должна уже быть в `..\arcade\build\game` (`tools\build_game.cmd` в игровом
репозитории). Команда кладёт неизменяемую версию в `%LOCALAPPDATA%\WWF\source\test\<N>\`
с манифестом: список файлов, SHA-256, build ID, коммит источника, заметки.

## Приёмка P1

```powershell
dotnet run --project src/WwfLauncher.Acceptance -c Release -- <папка-установки>
```

Проверка проходит установку Test №1, запуск игры, публикацию Test №2, обновление,
повторный запуск и контроль того, что Stable сохранил сборку и профиль.
