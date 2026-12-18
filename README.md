# Quest Range

[Быстрый старт для Neon и Claude](HANDOFF.md) · [Старая сборка с последовательным стерео](https://github.com/aremn/quest-range/releases/tag/quest-stereo-541f7fd)

**Installing from GitHub** — Open the cloned repository in Codex and ask it to “Build, install and verify Quest Range using AGENTS.md.” For a manual build, install the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0), prepare the three local Workshop archives with `uv run BuildHands.py "$HOME/Downloads"`, run `.\Pack.ps1` in PowerShell, and extract `out\Quest-Range-Local.zip`. Run `Quest Range.exe` with Steam running and the headset connected through Quest Link or Steam Link. Tactical view uses a fixed screen. Press B for the first-person view: every game frame carries the camera pose it was rendered with, and the client pins it in the world along that view, so head turns never wait for the game. Melee heroes hold a sword on the right controller; a swing strikes the enemy the blade sweeps across. Headset comfort is unverified.

Локальная кастомка Dota 2 на карте `dota` и клиент OpenXR для Quest Link или Steam Link. В тактическом виде игра на экране. По B камера встаёт в глаза героя, модель героя скрывается. Panorama каждый кадр ставит камеру по направлению головы и кодирует в метке сверху позу, с которой этот кадр нарисован: номер, рыскание, тангаж и масштаб проекции. Клиент захватывает окно на полной частоте и вешает каждый кадр в мире по его позе, в 3 м перед глазами. Поворот головы перерисовывается шлемом без ожидания игры: свежий кадр догоняет взгляд, по краям при быстром повороте видны затухающие прошлые кадры. Ожидания пар и WAITING FOR STEREO больше нет.

Картинка плоская, стерео-глубины нет. Поле зрения ограничено камерой игры, примерно 92° по горизонтали. Наклоны корпуса и межзрачковое расстояние не учитываются. Juggernaut, Drow Ranger и Windranger используют руки, предплечья и оружие из локальных Workshop FBX. Позиции локтей приблизительные. Остальные герои используют руки StereoKit. У героя ближнего боя в правой руке меч, у лучника — лук и стрела.

## Запуск из ZIP

1. Распакуй `Quest-Range-Local.zip` на ПК с Windows 11 x64 22H2 или новее. Клиент включает .NET, StereoKit и файлы аддона.
2. Запусти Steam, закрой обычную Доту. Нужны Dota 2, [Workshop Tools DLC](https://help.steampowered.com/en/faqs/view/0CCF-571A-4430-0130) и [Meta Horizon Link](https://www.meta.com/quest/setup/) с [активным OpenXR](https://developers.meta.com/vr/documentation/unity/unity-link/) либо SteamVR со Steam Link в шлеме. Для Steam Link активным OpenXR должен быть SteamVR.
3. Подключи Quest Link или Steam Link. Открой `Quest Range.exe`. Программа проверит зависимости, найдёт Dota 2 в библиотеках Steam, установит аддон и запустит Workshop Tools.
4. Надевай шлем. Пока Дота грузится, клиент пишет в шлеме LOADING DOTA и WAITING FOR HERO. Кастомка сама даёт Juggernaut, мышь не нужна. Когда герой выйдет на карту, клиент включит картинку и выведет окно Доты на передний план, при старте и по каждому B. Не сворачивай окно Доты: перекрытое или свёрнутое окно Дота не рисует, и картинка в шлеме замрёт. Другого героя выбирай в шлеме: в виде сверху под картой ряд героев. Закрой VConsole2, если он подключён к порту 29000. После изменения размера окна перезапусти клиент.

Инструкция для друга лежит в [START.txt](START.txt). Для установки через Codex открой распакованную папку и попроси выполнить [agent.md](agent.md). Для диагностики зависимостей без установки аддона запусти в PowerShell `& '.\Quest Range.exe' --check`.

## Quest Touch

| Ввод | Действие |
| --- | --- |
| Правый луч + RT сверху | Идти в точку или атаковать врага |
| Правый луч + RT на ряд героев под картой | Сменить героя на месте, с золотом и опытом: Juggernaut, Sven, Phantom Assassin, Legion Commander, Drow Ranger, Windranger |
| Левый стик | Двигаться |
| B | Сменить вид |
| Голова | В виде от первого лица поворачивает и наклоняет камеру |
| Правый стик вбок | В виде от первого лица повернуться на 30° |
| Y | Сверху — вернуть экран перед собой. От первого лица — принять текущее направление головы за «прямо» |
| RT у середины тетивы или у правого плеча | Взять стрелу и удерживать |
| Поднести правую руку к левой, развести, отпустить RT | Выстрел по врагу под прицелом в радиусе атаки |
| A | Быстрый натяг на 6 с (22 см вместо 40 см), откат 30 с. У героя ближнего боя — 6 с с минимальным интервалом между ударами 110 мс |
| Взмах мечом в правой руке | Удар по врагу, через которого прошёл клинок, если он в радиусе атаки |

Удар мечом засчитывается, когда на быстром взмахе клинок на картинке проходит через модель врага: от глаза через точки клинка проводится луч, и он должен пересечь цилиндр модели. Один взмах — один удар. Обратный взмах тоже считается. Между попаданиями минимум 160 мс. Враг дальше радиуса атаки даёт OUT OF RANGE.

У лука полоса показывает время до следующего выстрела. READY — можно стрелять, EARLY — выстрел раньше срока, NO TARGET — нет цели, OUT OF RANGE — вне дальности атаки. При оглушении или разоружении появится причина блокировки.

Быстрый натяг — отдельная механика кастомки. Штатные способности, закупка и выбор героя остаются на клавиатуре и мыши. Выстрел и удар мечом используют атаку героя по цели. У стрелы нет отдельной баллистики.

## Сборка и изоляция

Для сборки нужны .NET 9 SDK и uv. Положи Workshop-архивы `juggernaut.zip`, `drow_ranger.zip`, `windrunner.zip` в Downloads. Выполни `uv run BuildHands.py "$HOME/Downloads"` перед первой сборкой. Модели находятся в `out/Heroes` и не попадают в Git. Папка Heroes должна лежать рядом с EXE. Сборка только для локального использования. Команда `.\Pack.ps1` создаёт переносимый архив `out\Quest-Range-Local.zip`. Архив содержит EXE, инструкции для человека и Codex и лицензии.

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
dotnet run --project Checks -c Release -- --hands out/Heroes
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

Тест захвата создаёт своё окно с меткой позы и проверяет чтение метки и историю кадров на GPU. С запущенной кастомкой и выбранным героем ближнего боя, при закрытом VR-клиенте:

- `--game` — ответ Lua и кадр самой Доты.
- `--pose` — включает вид от первого лица, крутит камеру шагами и сверяет позу из метки со сдвигом картинки. На RTX 4060 с окном 1900 × 1200: 345 кадров с позой за 6 с (тест ограничен чтением кадра в CPU), средняя ошибка совпавших шагов 0,7 px.
- `--view <папка>` — рендер того, что увидит шлем, без шлема: кадр на своей плоскости и меч в синтетической руке, затем поворот камеры на 30°.
- `--shot <png>` — сохранить последний захваченный кадр.
- `--join` — запуск без шлема: дождаться Доты и Juggernaut и вывести окно игры вперёд.

Удар мечом проверен в живой Доте командами аддона: взмах через крипа перед героем даёт Attack и урон, взмах над ним — ничего, крип в 600 единицах — OUT OF RANGE. JS и Lua отдельно проверяются с имитацией API движка. Задержку и комфорт в шлеме эти проверки не измеряют.

[Локальный запуск карты](https://moddota.com/scripting-introduction) · [Протокол VConsole2](https://github.com/Reino-Doce/dota-workshop-mcp/blob/main/src/dota/vconsole-protocol.ts) · [StereoKit](https://stereokit.net/Pages/StereoKit/SKSettings.html)
