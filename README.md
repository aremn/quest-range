# Quest Range

**Installing from GitHub** — Open the cloned repository in Codex and ask it to “Build, install and verify Quest Range using AGENTS.md.” For a manual build, install the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0), run `.\Pack.ps1` in PowerShell, and extract `out\Quest-Range-Windows-x64.zip`. Run `Quest Range.exe` with Steam running and the headset connected through Quest Link or Steam Link. The game appears on a flat screen in VR. In first-person view the head turns the Dota camera. Drow Ranger and Windranger shoot a bow; Juggernaut and other melee heroes strike by swinging. Head look and melee have not been tried in a headset yet.

Локальная кастомка Dota 2 на карте `dota` и отдельный клиент Windows OpenXR для Quest Link или Steam Link. Игровой мир виден на одном плоском экране в VR. Руки, указка, лук и меч рисуются в 3D. В тактическом виде экран стоит на месте. В виде от первого лица поворот и наклон головы поворачивают камеру Доты, а экран следует за кадром с задержкой около 0,1 с. Камерой внутри игры управляет Panorama.

## Запуск из ZIP

1. Распакуй `Quest-Range-Windows-x64.zip` на ПК с Windows 11 x64 22H2 или новее. Клиент включает .NET, StereoKit и файлы аддона.
2. Запусти Steam, закрой обычную Доту. Нужны Dota 2, [Workshop Tools DLC](https://help.steampowered.com/en/faqs/view/0CCF-571A-4430-0130) и [Meta Horizon Link](https://www.meta.com/quest/setup/) с [активным OpenXR](https://developers.meta.com/vr/documentation/unity/unity-link/) либо SteamVR со Steam Link в шлеме. Для Steam Link активным OpenXR должен быть SteamVR.
3. Подключи Quest Link или Steam Link. Открой `Quest Range.exe`. Программа проверит зависимости, найдёт Dota 2 в библиотеках Steam, установит аддон и запустит Workshop Tools.
4. Выбери мышью Drow Ranger или Windranger для лука либо Juggernaut или другого героя ближнего боя для меча. Когда герой появится на карте, нажми Enter в окне Quest Range. Окно игры не сворачивай. Закрой VConsole2, если он подключён к порту 29000. После изменения размера окна перезапусти клиент.

Инструкция для друга лежит в [START.txt](START.txt). Для установки через Codex открой распакованную папку и попроси выполнить [agent.md](agent.md). Для диагностики зависимостей без установки аддона запусти в PowerShell `& '.\Quest Range.exe' --check`.

## Quest Touch

| Ввод | Действие |
| --- | --- |
| Правый луч + RT сверху | Идти в точку или атаковать врага |
| Левый стик | Двигаться |
| B | Сменить вид |
| Голова | В виде от первого лица поворачивает и наклоняет камеру |
| Правый стик вбок вблизи | Повернуть камеру на 30° |
| Y | Вернуть экран перед собой |
| RT у правого плеча | Взять стрелу и удерживать |
| Поднести правую руку к левой, развести, отпустить RT | Выстрел по врагу под прицелом в радиусе атаки |
| A вблизи | Быстрый натяг на 6 с, откат 30 с. Брать следующую стрелу можно сразу у левой руки. У героя ближнего боя — 6 с ударов каждые 0,25 с |
| Взмах мечом в правой руке или левым кулаком | Удар героя ближнего боя по врагу ближе всего к центру взгляда в радиусе атаки |

Быстрый натяг — отдельная механика кастомки. Штатные способности, закупка и выбор героя остаются на клавиатуре и мыши. Выстрел и удар мечом используют атаку героя по цели. У стрелы нет отдельной баллистики.

## Сборка и изоляция

Для сборки нужен .NET 9 SDK. Команда `.\Pack.ps1` создаёт переносимый архив `out\Quest-Range-Windows-x64.zip`. Архив содержит EXE, инструкции для человека и Codex и лицензии.

Для локальной разработки пересобирай клиент после правок аддона. Чтобы проверить карту без шлема, выполни в PowerShell из корня проекта

```powershell
dotnet publish Quest -c Release -o out
.\Install.ps1
.\Start-Range.ps1
# После загрузки карты
.\out\Quest.exe --probe
```

Install.ps1 копирует исходники только в `game\dota_addons\quest_range` и `content\dota_addons\quest_range`. Для удаления достаточно убрать эти два каталога при закрытой игре. Обычный запуск через Steam не требует клиента. Параметры запуска Steam и игровые DLL скрипты не меняют.

Клиент посылает команды с префиксом `quest_range` на 127.0.0.1:29000. В проверенной сборке Workshop Tools слушает 0.0.0.0:29000. Не открывай этот порт для внешних подключений. Захват окна через Windows Graphics Capture начинается после ответа Lua на запрос с номером сеанса. Код Lua регистрирует команды только в Workshop Tools. Мод рассчитан на одного локального игрока с PlayerID 0.

## Проверки

```powershell
dotnet run --project Checks -c Release -- --capture
bun test Checks/panorama.test.ts
@'
# /// script
# requires-python = ">=3.13,<3.14"
# dependencies = ["lupa"]
# ///
from lupa.lua51 import LuaRuntime
LuaRuntime().execute('dofile("Checks/addon.lua")')
'@ | uv run -
```

Тест захвата создаёт своё цветное окно и проверяет пиксель на GPU. При запущенной кастомке `dotnet run --project Checks -c Release -- --game` проверяет ответ Lua и кадр самой Доты без шлема. JS и Lua отдельно проверяются с имитацией API движка. Эти проверки не измеряют задержку или комфорт в шлеме.

[Локальный запуск карты](https://moddota.com/scripting-introduction) · [Протокол VConsole2](https://github.com/Reino-Doce/dota-workshop-mcp/blob/main/src/dota/vconsole-protocol.ts) · [StereoKit](https://stereokit.net/Pages/StereoKit/SKSettings.html)
