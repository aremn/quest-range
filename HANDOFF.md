# Quest Range для Neon и Claude

Рабочая ветка — `codex/quest-range`. Проверенный код — `541f7fd`. [ZIP для Windows x64](https://github.com/aremn/quest-range/releases/tag/quest-stereo-541f7fd) уже содержит .NET, StereoKit и аддон. Нужен доступ к приватному репозиторию.

## Где работать

- На этом ПК открой `$HOME\.codex\worktrees\5c40\Dota VR`. Последний запуск — `out\check-818A43FF\Quest Range.exe`. Локальная `main` в другом worktree устарела.
- На другом ПК выполни `git clone -b codex/quest-range https://github.com/aremn/quest-range.git`. Из корня проекта запусти `.\Pack.ps1` в PowerShell с .NET 9 SDK. Результат — `out\Quest-Range-Windows-x64.zip`. Пересобирай после изменений Lua, JS или XML, они встроены в EXE.
- Windows 11 x64 22H2+, Steam, Dota 2 и Workshop Tools DLC. На этом ПК Quest 2 подключался через Steam Link, активный OpenXR — SteamVR. Установка описана в [agent.md](agent.md), управление в [START.txt](START.txt).

## Повторить запуск без Enter

Распакуй ZIP вне Steam. При закрытой Доте и запущенном Steam выполни из папки EXE по одной команде. Продолжай после успешного завершения каждого шага.

```powershell
& '.\Quest Range.exe' --check
& '.\Quest Range.exe' --install
& '.\Quest Range.exe' --start
# Дождись выбора героя в Доте. Закрой VConsole2, если он занимает подключение.
& '.\Quest Range.exe' --probe
& '.\Quest Range.exe'
```

Выбери Juggernaut для взмахов или Drow Ranger / Windranger для лука. Верни фокус окну Доты и не сворачивай его. B переключает вид. При запуске EXE с нуля без флагов после выбора героя нужен Enter.

## Где менять

- `Quest/Stage.cs`, `Look.cs`, `Bow.cs` — контроллеры, жесты и таймер. `Workshop.cs` — локальная связь через `127.0.0.1:29000`.
- `content/dota_addons/quest_range/panorama/scripts/custom_game/quest_range.js` — камера и метки глаз. `Quest/Capture.cs`, `Stereo.cs`, `Stereo.hlsl` — захват окна, проверка пар и вывод OpenXR.
- `game/dota_addons/quest_range/scripts/vscripts/addon_game_mode.lua` — атаки, откаты и команды. `Quest/Setup.cs` находит Steam. В установке Доты меняем только эти две папки `quest_range`. Основные файлы, параметры Steam и брандмауэр не трогаем.

## Что проверить дальше

На ПК получили 116 и 126 пар за 8 секунд. При потере пар оставляй `WAITING FOR STEREO`. Руки видны по анимации самой игры, прямой привязки к контроллерам нет. В шлеме ещё нужно проверить плавность при поворотах, видимость рук и откат после взмаха. `--check` проверяет наличие runtime, `--probe` — связь с картой.

Тесты — [README](README.md#проверки). Для замера с карты закрой VR-клиент, оставь локальную кастомку с выбранным героем и выполни из корня `dotnet run --project Checks -c Release -- --stereo`. Для JS нужен Bun, для Lua — uv с Python 3.13 и lupa.
