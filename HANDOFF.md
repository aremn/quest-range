# Quest Range для Neon и Claude

Рабочая ветка — `codex/quest-range`. Вид от первого лица переделан: моно-захват с позой камеры в каждом кадре вместо последовательных стерео-пар. [Старый ZIP со стерео-парами](https://github.com/aremn/quest-range/releases/tag/quest-stereo-541f7fd) собран из `541f7fd`. Свежий ZIP собирай `.\Pack.ps1`. Нужен доступ к приватному репозиторию.

## Где работать

- На этом ПК открой `$HOME\.codex\worktrees\5c40\Dota VR`. Свежая сборка — `out\Quest.exe` и `out\Quest-Range-Windows-x64.zip`. Локальная `main` в другом worktree устарела.
- На другом ПК выполни `git clone -b codex/quest-range https://github.com/aremn/quest-range.git`. Из корня проекта запусти `.\Pack.ps1` в PowerShell с .NET 9 SDK. Результат — `out\Quest-Range-Windows-x64.zip`. Пересобирай после изменений Lua, JS или XML, они встроены в EXE.
- Windows 11 x64 22H2+, Steam, Dota 2 и Workshop Tools DLC. На этом ПК Quest 2 подключался через Steam Link, активный OpenXR — SteamVR. Установка описана в [agent.md](agent.md), управление в [START.txt](START.txt).

## Запуск по шагам

Распакуй ZIP вне Steam. При закрытой Доте и запущенном Steam выполни из папки EXE по одной команде. Продолжай после успешного завершения каждого шага.

```powershell
& '.\Quest Range.exe' --check
& '.\Quest Range.exe' --install
& '.\Quest Range.exe' --start
# Дождись карты: Juggernaut выйдет сам. Закрой VConsole2, если он занимает подключение.
& '.\Quest Range.exe' --probe
& '.\Quest Range.exe'
```

Достаточно одной команды `& '.\Quest Range.exe'`: клиент поставит аддон, запустит Доту, в шлеме покажет LOADING DOTA / WAITING FOR HERO, дождётся Juggernaut (его форсит Lua, `SetCustomGameForceHero`) и выведет окно Доты вперёд. Enter и Alt+Tab не нужны. Не сворачивай окно Доты: перекрытое или свёрнутое окно Дота не рисует, картинка в шлеме замрёт. B переключает вид. Лучник сейчас не выбирается.

## Где менять

- `Quest/Stage.cs`, `Look.cs`, `Bow.cs` — контроллеры, меч, лук, плоскости кадров и таймер. `Look.cs` переводит голову в углы камеры Доты и точки клинка в единицы Доты (140 единиц = 1,6 м, высота глаз). `Workshop.cs` — локальная связь через `127.0.0.1:29000`.
- `content/dota_addons/quest_range/panorama/scripts/custom_game/quest_range.js` — камера в глазах героя и метка позы кадра. `Quest/Pose.cs` читает метку, `Quest/Capture.cs` захватывает окно и держит 4 последних кадра.
- `game/dota_addons/quest_range/scripts/vscripts/addon_game_mode.lua` — атаки, откаты, команды, скрытие модели героя и попадание клинка (`covers`: луч из глаза через точку клинка пересекает цилиндр модели). `Quest/Setup.cs` находит Steam. В установке Доты меняем только эти две папки `quest_range`. Основные файлы, параметры Steam и брандмауэр не трогаем.

## Что проверить дальше

Без шлема проверены поза кадра против реального поворота камеры (`--pose`), рендер плоскостей и меча (`--view`) и удар мечом по крипу в живой Доте. В шлеме нужно проверить плавность при поворотах головы, удобство дистанции 3 м до картинки, хват меча и попадание взмахом. Если клинок кажется короче или длиннее — `Blade.Length` в `Look.cs`. `--check` проверяет наличие runtime, `--probe` — связь с картой.

Идея на потом: глубина из геометрии карты (высоты земли из Lua, юниты и деревья как цилиндры) вместо плоской картинки.

Тесты — [README](README.md#проверки). Для JS нужен Bun, для Lua — uv с Python 3.13 и lupa.
