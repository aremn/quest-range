# Claude · Quest Range · 18 декабря 2026

> История. Всё отсюда закоммичено, нативное стерео ушло дальше. Актуальное — в `AGENTS.md`, `HANDOFF.md` и `HANDOFF-NATIVE-STEREO.md`.

Работай в `C:\Users\ncpaa\.codex\worktrees\6913\Dota VR`, ветка `codex/vr-hands` от ece7e04. Изменения НЕ закоммичены. В старом HANDOFF.md путь 5c40 и описание оружия устарели. Не сбрасывай worktree. Общайся кратко по-русски. Пользователь просит настоящее стерео Dota с минимальной задержкой на копии и handoff для Claude до исчерпания лимитов.

## Состояние

- Сборка `out/single/Quest.exe`, рядом обязательная папка Heroes. Локальный `out/Quest-Range-Local.zip`, не распространять. Старый ярлык ведёт в другую копию. Не трогай базовые файлы Steam, firewall и launch options. В AGENTS.md запрещены установка и запуск игры без запроса установки, если пользователь отдельно не переопределил это. Пользователь делегировал выбор лучшего варианта, выбран офлайн-стенд.
- Пользователь прикрепил Workshop-архивы juggernaut.zip, drow_ranger.zip и windrunner.zip из Downloads. BuildHands.py экспортирует FBX + TGA в GLB. В Quest/HeroRig.cs руки/оружие в пространстве контроллеров, локти оценочные, пальцы статичны, кончик меча задаёт sweep, у лучниц гнутся плечи и тянется тетива. Модели локальные в out, в Git не добавлять. Убрана автоатака VR, компактные enemy bars, компенсация высоты при pitch. Проверены тесты C#, Lua, Panorama, офлайн рендер рук, EXE --check. Не проверены после этих изменений в матче и шлеме.
- Главное ограничение в Quest/Stage.cs DrawFrames. Мир — одна WGC-текстура на плоскости 3 м. Руки уже стерео средствами StereoKit. Камера через Look.Step (цель 60 Гц), VConsole, Lua, Panorama, метка позы предыдущего кадра. Capture.Update берёт самый свежий кадр. В Capture.ReadFrame синхронный Map ожидает строку позы GPU. 8 кадров — история периферии. Старый коммит 541f7fd чередовал глаза, у них разные времена симуляции. Не возвращай это как нативное стерео.
- Прочти SOURCE2-VR.md. Копия билда 27492200 в out/source2-study/dota изначально содержит 131 PE, индексы VPK и пакеты шейдеров, без полного игрового контента. Ghidra 12.1.4 подключена к REA CLI через out/source2-study/Rea-Ghidra.ps1, JDK 21. Проверка `& .\out\source2-study\Rea-Ghidra.ps1 doctor --provider ghidra --json`. Данные и скрипты только в out/source2-study, не переносятся с Git. Локальные проекты Ghidra под %LOCALAPPDATA%\QuestRangeResearch\projects. Не изменять клиент игры.
- engine-views.txt строки 118–246 — один вызов сборки вида на слот игрока, строки 736–740 — выходы цвета и глубины, не два глаза. Tools ограничивает число игроков одним. Наличие второго слоя или двух проекций внутри графа пока не подтверждено. Полный анализ engine2 достиг таймаута 150 с, конкретные функции декомпилированы. DX11 VR query оказался измерением времени GPU. Поля Multiview в материалах не подтверждают работающий VR.
- Не считать успехом два одинаковых изображения или искусственную глубину. Требуются две проекции одного состояния, корректная разница перекрытий и параллакс, одно predictedDisplayTime, без второго XR frame loop поверх StereoKit. Отдельно измерять возраст игровой пары, GPU и задержку стриминга.

## Сборка и проверки

PowerShell из корня, .NET 9. Если модели уже есть, пропусти генерацию. При проблемах sandbox с uv и D3D11 используй штатное повышение разрешений.

```powershell
uv run BuildHands.py "$HOME/Downloads"
dotnet run --project Checks -c Release
dotnet run --project Checks -c Release -- --hands out/Heroes
bun test Checks/panorama.test.ts
.\Pack.ps1 -Source "$HOME/.codex/worktrees/5c40/Dota VR/.packages"
& .\out\single\Quest.exe --check
```

Lua — команда uv + lupa.lua51 в README.md. Не публиковать ZIP или бинарники Dota.

## Последний проход · стерео

Пользователь делегировал выбор режима проверки. Выбран офлайн без запуска Dota и без ещё 99 ГБ копирования. Нет подтверждения, что Steam не переадресует запуск в оригинал. В копиях client.dll и server.dll есть point_camera, отсутствуют буквальные func_monitor и info_camera_link. only_render_to_texture относится к UI-панели. Клиент содержит _rt_capture_depth и DOTAScenePanel, доступ к глубине мира матча через Workshop не подтверждён. Не приравнивай эти названия к работающему API.

Добавлен Checks/StereoProbe.cs. Команда `dotnet run --project Checks -c Release -- --stereo out/stereo`. Один RenderList с руками и мечом из Workshop, маркерами 1/3/10 м и перекрытием. Две камеры одного SK.Step, затем контроль той же сцены на Stage.Plane через Look.Place. Стерео W=1440/глаз, HFOV 90°, IPD 64 мм. В RenderList.DrawNow текущей версии 0.3.11 D3D11 понадобилась обратная матрица позы. Реальный измеренный параллакс 46/15/4,5 px, плоскость 15/15/15. Бирюзовая метка видна 0/864 пикселей в 3D и 360/360 через плоскость. Изображения out/stereo/world.png и plane.png. Стенд работает, живого стерео мира Dota пока нет. Не встраивай тестовые readback или повторный render рук в XR.

В рабочем клиенте Stage.Draw теперь вызывает capture.Update САМ, после отправки look. Не дублируй в Program.cs. Частота Look.Step теперь 60 Гц с сохранением фазы между кадрами. На синтетическом движении 72/90/120 Гц — 60 отправок/с. Это не замер motion-to-photon. Прошло 64 проверки C#, отдельные --stereo и --capture. Нагрузка VConsole/Lua на живой игре не измерена. Проверка экрана в --view теперь сообщает время Stage.Draw, со старым Capture.Update напрямую не сравнивать.

## Последняя проверка · доступ к живому миру (завершено)

Декомпиляция `engine2.dll` (`out/source2-study/engine-deep.txt`) и `client.dll` (`out/source2-study/client-views.txt`, `out/source2-study/client-viewrender.txt`) закрыла вопрос о штатном/Workshop втором виде:
- `engine2!FUN_180249890` (`local_8d8`) — это 3D skybox, не второй глаз; в ConVar пайплайна нет флагов stereo/multiview.
- `client!loopmodegame.cpp::AddViewsToSceneSystem` (`0x181c81e40`) подаёт один `CViewSetup` в `engine2!AddViewsToSceneSystemForSplitScreenSlot`.
- `client!C_DOTACaptureSystem` (`_rt_capture*`, `killcam`, `courier`, `multiunit`, `hero_recorder`) создаёт отдельный `CSceneWorld` `"__DOTACaptureWorld"` для портретов, не основной мир матча.
- `DOTAScenePanel` (`dota_portrait_world_renderer.cpp`) рендерит отдельный UI-мир; `C_PointCamera` лишь переключает `m_bActive`; `only_render_to_texture` относится к `C_PointClientUIWorldPanel`.
- В `scenesystem.dll`, `rendersystemdx11.dll`, `rendersystemvulkan.dll` и `gameinfo.gi` путей OpenXR/OpenVR/multiview/stereo нет.

Вывод: доступного интерфейса двух видов живого мира в Dota 2 (build 27492200) нет. Ожидается решение владельца по архитектуре (самостоятельный 3D-рендер мира в Quest.exe из состояния аддона vs нативный C++ хук в изолированной офлайн-копии vs остаться на WGC-плоскости + 3D-руки). Артефакты исследования и handoff пока локальные.
