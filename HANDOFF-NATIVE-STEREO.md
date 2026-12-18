# Вариант 2 · нативное стерео Source 2 · план для агента

Дата: 18 декабря 2026. Продолжение `HANDOFF-CLAUDE.md` и `SOURCE2-VR.md` (build 27492200).
Общайся кратко по-русски. Все правила из `AGENTS.md` и `HANDOFF-CLAUDE.md` продолжают действовать.

## Решение владельца

- Выбран **вариант 2**: нативный C++ хук поверх Source 2 в изолированной офлайн-копии Dota, рендер двух глаз средствами движка на одном тике, поза головы из OpenXR подаётся напрямую, без VConsole → Lua → Panorama.
- Это **личный исследовательский проект, а не продукт**. Ничего не раздавать и не публиковать: DLL, копию игры, сигнатуры, ZIP.
- Варианты 1, 3 и гибрид с репроекцией WGC на геометрию карты отложены. Готовый WGC-путь и 3D-руки не ломать: это фолбэк.

## Жёсткие правила безопасности (не обсуждаются)

Контекст: хуки рендер-функций — ровно то, что ловит VAC. В CS2 банили за AMD Anti-Lag+, который встраивался в функции игры (позже баны сняли). В Dota есть детект и помимо VAC: в 2023 году Valve забанила 40 000+ аккаунтов через данные-«приманку» внутри клиента. Работает ли `-insecure` против детектов Dota помимо VAC, неизвестно.

1. Хук загружается **только** в изолированную копию, вне `steamapps`. Оригинальную установку, Steam, firewall и launch options не трогать.
2. При инициализации DLL проверяет, что путь образа процесса лежит внутри каталога копии **и** в командной строке есть `-insecure`. Если хотя бы одно условие не выполнено, DLL ничего не хукает, пишет в лог и остаётся пассивной.
3. Никакой автоподцепки к любому `dota2.exe`, никакого инжектора, который ищет процессы. Предпочтительный способ загрузки — proxy-DLL (например, `dxgi.dll` или `version.dll`), которая лежит только в `bin` копии.
4. Только **отдельный Steam-аккаунт**, не основной. Это решение и действие владельца, агент аккаунтами не управляет.
5. Только локальные игры: кастомная игра с аддоном Quest Range или боты. Никогда матчмейкинг или публичные лобби.
6. Запускать игру и создавать копию — только по явному запросу владельца в чате (`AGENTS.md`).
7. Если при загрузке не найдена хотя бы одна сигнатура, хуки не ставятся вообще. Частичный хук запрещён.
8. Не читать и не отдавать наружу игровое состояние (позиции юнитов, туман войны и т. п.) через хук. Хук отвечает только за камеру и рендер.

## Целевая архитектура

```
Quest.exe (StereoKit, ЕДИНСТВЕННЫЙ владелец XR-сессии и frame loop)
  │  xrLocateViews → поза + асимметричный FOV обоих глаз на predictedDisplayTime
  ▼
shared memory: кольцо поз { frameId, predictedDisplayTime, eye[2]{pose, fov}, ipd }
  ▼
dota2.exe (копия, -insecure, -dx11) + qr_stereo.dll (MinHook)
  • при сборке вида берёт самую свежую позу из кольца
  • строит 2 вида на ОДНОМ тике симуляции
  • рендерит в свои D3D11-текстуры (общие NT handles) + глубина
  • пишет метаданные пары { frameId, simTick, использованные позы, gpuDone fence }
  ▼
Quest.exe: OpenSharedResource1 → копия в свой XrSwapchain →
  XrCompositionLayerProjection с ТЕМИ позами, с которыми рендерили
  (runtime сам репроецирует в текущую позу); руки StereoKit — отдельным слоем поверх
```

Ограничения из `HANDOFF-CLAUDE.md` остаются в силе: два одинаковых изображения или искусственная глубина — не успех. Нужны две проекции одного состояния, одно `predictedDisplayTime`, без второго `xrWaitFrame`-цикла. Чередование глаз из 541f7fd не возвращать.

Стек: C++20, MSVC x64, MinHook, отдельная папка `Native/` в worktree, артефакты сборки в `out/`. Dota и Quest.exe обязаны работать на одном адаптере. Vulkan не трогать, всегда `-dx11`.

## Этапы и критерии выхода

### Этап 0 · запускаемая копия (первым делом, до любого RE)
- Собрать изолированную копию (hardlinks на VPK + свои копии exe/dll). Скрипт копии — только в `out/`.
- **Главный открытый вопрос:** не перенаправит ли Steam запуск в оригинальную установку. Проверить по пути образа процесса и путям загруженных модулей (Process Explorer или `Get-Process … | Select -Expand Modules`).
- Проверить, что `-insecure` реально действует (вывод консоли), что кастомная игра с аддоном запускается из копии, и как ведёт себя Game Coordinator.
- Выход: документ «как запускается копия», лог модулей, подтверждение, что оригинал не задействован.

### Этап 1 · только наблюдение, без изменения рендера
- Proxy-DLL + MinHook: хук `IDXGISwapChain::Present` (тайминги) и **только логирующие** хуки на `client!loopmodegame.cpp::AddViewsToSceneSystem` (`0x181c81e40` в 27492200) и `engine2!CRenderingWorldSession::AddViewsToSceneSystemForSplitScreenSlot`.
- Дампить байты `CViewSetup` каждый кадр и сопоставлять с известными значениями камеры из Panorama (`GameUI`): origin, angles, fov, aspect, near/far, размеры, viewport. **Отдельно поискать off-center поля** (в Source 1 `CViewSetup` были `m_bOffCenter` / `m_flOffCenterTop…`, их использовал старый VR-режим).
- Снять кадр в **RenderDoc** (на копии с `-insecure`): список проходов, какие RT общие по имени, где глубина, GBuffer (DotaDeferred/DotaForward), SSAO, bloom, FoW, Panorama-композит, `output_color_back_buffer` / `output_depth_back_buffer`. Это эмпирически закрывает вопрос «общих буферов».
- Выход: раскладка `CViewSetup` (смещения + проверка на 2–3 известных позах), граф проходов RenderDoc с пометкой per-view и global ресурсов.

### Этап 2 · моно-камера напрямую из OpenXR
- Подменять позу в `CViewSetup` из кольца в shared memory (центральный глаз). VConsole/Lua/Panorama для камеры отключить.
- Камера в Dota — чисто клиентская, геймплей не затрагивается. Проверить это: приказы и выделение не должны ломаться.
- Выход: замер «поза → Present» p50/p95/p99 против текущей цепочки. Уже этот этап даёт главный выигрыш по задержке, даже без стерео.

### Этап 3 · второй вид на том же тике
Гипотезы в порядке проверки:
1. **Split-screen по горизонтали.** Engine-сервис split-screen поддерживает 1–4 пользователей (Tools принудительно ставит 1), и движок рассчитан на несколько видов с viewport-прямоугольниками в одном backbuffer. Двойная ширина backbuffer, два слота с viewport'ами левый/правый, оба от локального игрока со смещённой камерой. Самый «родной» для движка путь — пробовать первым.
2. **Двойной вызов сборки вида** с перенаправлением выходов: хук разрешения имён `output_color_back_buffer` / `output_depth_back_buffer` на свои per-eye RT.
3. **Двойной вызов + копия backbuffer** между завершениями видов на render thread (нужен точный маркер конца вида в `scenesystem!Thread_RenderView` или в `rendersystemdx11`).
- Проверить по RenderDoc, что промежуточные ресурсы второго вида не затирают первый.
- Выход (критерий из `SOURCE2-VR.md`): две разные проекции одного simulation tick, разное перекрытие ближним объектом, одинаковое состояние движущегося объекта. Тестовая сцена с маркерами на 1/3/10 м в аддоне.

### Этап 4 · правильная проекция
- Асимметричный FOV каждого глаза из `xrLocateViews`. Если off-center поля нашлись — использовать их. Если нет — патчить матрицу проекции там, где она строится, и **проверять, что тот же фрустум используется для куллинга, теней и частиц**.
- IPD и позы брать из рантайма, а не константой (на текущем масштабе 64 мм ≈ 5,6 игровой единицы).
- Выход: проверка геометрии на стенде, как в `StereoProbe` (ожидаемый параллакс `f × IPD / Z`), но с реальными матрицами шлема.

### Этап 5 · передача и подача кадра
- Общие текстуры D3D11 (NT handles) + синхронизация через keyed mutex или `ID3D11Fence`. Quest.exe берёт только завершённые пары, устаревшие пропускает целиком.
- Подача: свой `XrSwapchain` + `XrCompositionLayerProjection` с позами, использованными при рендере, через `Backend.OpenXR.AddEndFrameLayer` StereoKit. **Проверить в исходниках StereoKit 0.3.11**, в каком порядке идут добавленные слои относительно основного и можно ли сделать основной слой StereoKit с альфой (`XR_COMPOSITION_LAYER_BLEND_TEXTURE_SOURCE_ALPHA_BIT`, прозрачный clear), чтобы руки рисовались поверх мира.
- Позже, опционально: композит рук и мира с общей глубиной (глубину игры тоже отдавать) для корректного перекрытия.
- Нельзя рисовать картинку игры на квадрате или плоскости — это снова плоский мир.
- Выход: стабильная пара в шлеме, правильный слой, отсутствие второго frame loop.

### Этап 6 · экранные вещи
- Panorama HUD: убрать из видов глаз, HUD показывать отдельной панелью в мире (у вас уже есть WGC — можно использовать его только для HUD).
- Проверить по глазам постэффекты (bloom, SSAO, DOF), спрайтовые частицы, повёрнутые к основной камере, миникарту, overlay.
- Выход: список эффектов «ок / сломано / отключено» с ConVar для отключения.

### Этап 7 · производительность и замеры
- Цель — 90 Гц (бюджет 11,11 мс), запасной режим — 72 Гц (13,89 мс). Удвоенный обход сцены на CPU — отдельно мерить main thread и render thread.
- Метрики из `SOURCE2-VR.md`: поза → готовность пары, GPU-время, возраст отданной пары, пропуски, репроекция, p50/p95/p99. Отдельно стриминг (Link / Steam Link).

### Этап 8 · устойчивость к патчам (для себя)
- Пакет сигнатур на билд: `build id → { RTTI-якоря, AOB, смещения полей }` в JSON. Сначала RTTI и строки, AOB — только как запасной путь.
- Самопроверка при загрузке: всё найдено → хуки, иначе пассивный режим + лог (правило 7).
- Копию можно замораживать на рабочем билде, пока владелец не попросит обновить.

## Текущий прогресс (обновлено 18 декабря 2026)

- **Этап 0 · ЗАКРЫТ** (`out/dota-copy/STAGE0.md`, `Build-Copy.ps1`, `Launch-Copy.ps1`):
  - Изолированная копия в `out/dota-copy/dota` (1,18 ГБ на диске, 77,18 ГБ сэкономлено hardlink'ами, `.qr_isolated_copy` маркер, SHA-256 бинарников сверен).
  - Steam НЕ перенаправляет в оригинал (`fromSteamDota = 0`, 84 модуля из копии). `-insecure` активен (`SV: VAC secure mode disabled.`), DX11 на RTX 4060, `quest_range` грузится.
  - Замечание по GC: даже с `-insecure -tools` клиент коннектится к GC под текущим Steam-акком — всегда проверять, что активен новый отдельный аккаунт.
- **Этап 1 · ЗАКРЫТ** (`Native/`, `qr_resolver_test.exe`, `amd_ags_x64.dll` proxy):
  - `version.dll` оказался перехвачен `System32\VERSION.dll` до загрузки `SDL3.dll`; перешли на **PE-форвардер `amd_ags_x64.dll` → `amd_ags_x64_orig.dll`** (38 экспортов через `#pragma comment(linker, "/export:...")`, грузится напрямую `rendersystemdx11.dll` из копии, не конфликтует с System32).
  - Динамический PE64-резолвер (0 хардкодных RVA: RTTI + строки + `.pdata` с `UNW_FLAG_CHAININFO` + leaf callees) на 100% совпал с Ghidra: `client!AddViewsToSceneSystem` = `0x1c81e40`, `engine2!AddViewsToSceneSystemForSplitScreenSlot` = `0x24cb10`, `engine2!CRenderCameraBuilder` = `0x251730`. Офлайн-тест `qr_resolver_test.exe` — 18/18 PASS.
  - **Живая раскладка `CViewSetup` (проверено на 3 известных позах Panorama `look 90/15`, `180/25`, `270/5`):**
    - `+0x498` `fov` (`98.23`), `+0x49c` `viewmodel_fov` (`80.09`)
    - `+0x4a0..+0x4a8` `origin (x,y,z)`, `+0x4b8..+0x4c0` `angles (pitch, yaw, roll)` — **точная формула: `source2Yaw = (90 + qrYaw) % 360`** (`180 → 270`, `270 → 360`)
    - `+0x4c4` `zNear` (`7.0`), `+0x4c8` `zFar` (`2500.0`), `+0x4d4` `aspect` (`1.7778`)
    - `+0x554..+0x55c` cull `origin`, `+0x560..+0x568` cull `angles`
    - `CRenderCameraBuilder` (`0x251730`): подтверждены живые **off-center subrect bounds `(-1.0, -1.0, 1.0, 1.0)`** (`+0x170..+0x17c`)!
  - **Живой DX11 Render Graph (`qr_rendergraph.log`, 170 `OMSetRenderTargets` за кадр, 35 именованных RT, все на одном immediate context):**
    - RenderDoc 1.47 конфликтует с динамическими VB Dota (`Failed to Allocate a Dynamic Vertex Buffer`), поэтому сняли живой граф прямо через перехват `OMSetRenderTargets` + `WKPDID_D3DDebugObjectName` внутри копии.
    - **Ключевое открытие для Этапа 3:** весь 3D-мир (строки 14–50: GBuffer MRT `scratch_*_1280x720_{1,2,3}_2`, FoW/SSAO `{4,5}_2`, HDR lighting `0_2`, Bloom `320x180`, tonemap → `output_color_back_buffer` + `output_depth_back_buffer`) идёт **одним цельным блоком ДО Panorama UI** (строки 51–169)! Sun shadow map `dotasunlightshadowdepthtexture2048x2048.vtex` и портреты `_rt_capture*` строятся до основного вида.
- **Этап 2 · ЗАКРЫТ** (`Native/src/pose_ring.hpp`, `pose_consumer.cpp`, `Quest/NativePoseBridge.cs`, `Quest/Stage.cs`, `Checks --stage2-live`):
  - Lock-free shared-memory кольцо `Local\QuestRangePoseRing_v1` (1280 байт, одинаковый ABI в C++20 и C#, staleness guard 500 мс, фолбэк на штатную камеру при закрытии `Quest.exe`).
  - В живом тесте (`+engine_no_focus_sleep 0`, 90 Гц продюсер, 600 кадров): Dota работала ~170 FPS (`dt_ms p50 = 5,85 мс, p95 = 9,09 мс`), **`pose → Present` p50 = 8,74–9,58 мс, p95 = 15,5–16,6 мс** (включая ~5,5 мс шаг `Thread.Sleep(11)` тестового продюсера; чистое время внутри движка ~3,5–5,8 мс), без сбоев и с чистым возвратом на штатную камеру.
  - Все тесты зелёные: C++ `qr_resolver_test` (18/18), C# `Checks` (67/67), Panorama `bun test` (95 assertions).

- **Этап 3 · ЗАКРЫТ И ПОДТВЕРЖДЁН ВЖИВУЮ** (`Native/src/hooks_observe.cpp`, `Quest/NativePoseBridge.cs`, `Checks --stage3-live`, `out/stage3-stereo/`):
  - **Механика:** в `HookEngineAddViewsSplit` при `pose.eyeMode == 2` вызываем `g_origEngineAddViews(worldSession, splitParams)` **дважды на одном simulation tick** (`t` идентичен до мс): View 1 = Left Eye (`-IPD/2 * right`), View 2 = Right Eye (`+IPD/2 * right`), затем восстанавливаем центральную позу.
  - **Живой DX11 Render Graph (`out/stage3-stereo/rendergraph_stereo.log`, 145 вызовов):** подтверждены **2 полных независимых 3D-прохода** (GBuffer MRT `n=3` → FoW/SSAO → Deferred HDR → Bloom → Translucent → `output_color_back_buffer`) последовательно ДО Panorama UI (Panorama рендерится 1 раз в конце).
  - **Захват per-eye без HUD:** `HookOMSetRenderTargets` (после `g_origOMSetRT`!) ловит выход из `output_color_back_buffer` (без DSV) для View 1 и View 2 и делает GPU `CopyResource` в отдельные `DXGI_FORMAT_R8G8B8A8_UNORM` текстуры (`g_eyeColorTex[0..1]`) + `g_eyeDepthTex[0..1]`.
  - **Количественная верификация на живом кадре (`out/stage3-stereo/left.bmp`, `right.bmp`, `anaglyph_red_cyan.png`, реальный IPD 64 мм = 5,6 Dota units):**
    - Near FG (флаг/флагшток, ~2,4 м): `dx = -15 px, dy = 0 px` (теория `f*IPD/Z ≈ 14,8 px`!)
    - Near-Mid (ступени/куст, ~2,8 м): `dx = -13 px, dy = 0 px`
    - Midground (фонтан Radiant, ~18 м): `dx = -2 px, dy = 0 px`
    - Far BG (горизонт/вода): `dx = -1 px, dy = 0 px`
    - Явное различие окклюзии (синий факел за флагом перекрыт в левом глазу и открыт в правом), `dy = 0 px` на всех слоях, **0 HUD**, **170 FPS (`dt_ms p50 = 5,89 мс, p95 = 8,58 мс`)** на RTX 4060, 0 крашей.

## Следующий шаг — Этап 4 (асимметричный OpenXR FOV) и Этап 5 (Zero-Copy Shared D3D11 + OpenXR Layer)

- **Этап 4:** пробросить реальные OpenXR тангенсы (`tanLeft/Right/Up/Down`) и позы обоих глаз из `Quest.exe` (`xrLocateViews`) через `EyeSlot` в `HookRenderCameraBuilder` (`0x251730`), сконвертировать в `subrectLeft/Bottom/Right/Top` (off-center NDC frustum `+0x170..+0x17c`) и проверить, что culling/тени/частицы совпадают.
- **Этап 5:** создать `g_eyeColorTex[0..1]` с `D3D11_RESOURCE_MISC_SHARED_NTHANDLE | D3D11_RESOURCE_MISC_SHARED_KEYEDMUTEX` (или `ID3D11Fence`), передать в `Quest.exe`, открыть через `ID3D11Device1::OpenSharedResource1`, скопировать в собственный `XrSwapchain` и подать `XrCompositionLayerProjection` через `Backend.OpenXR.AddCompositionLayer(..., sortOrder: -1)` под 3D-руками StereoKit (с alpha clear).

---

## Что уже известно (build 27492200)

- `client!loopmodegame.cpp::AddViewsToSceneSystem` (`0x181c81e40`) — один `CViewSetup` основной камеры + опционально 3D skybox.
- `engine2!FUN_180249890` / `local_8d8` (флаг `param_5 + 0x551 & 1`) — 3D skybox, не второй глаз. `FUN_18024b1f0` — см. `engine-deep.txt`.
- Сборка вида формирует `Player %d`, запрашивает `output_color_back_buffer` и `output_depth_back_buffer`; рядом GameOverlay и DebugUI.
- Split-screen сервис: 1–4 пользователя, Tools → 1.
- В DX11, Vulkan и scenesystem путей OpenXR / OpenVR / multiview нет. В materialsystem2 есть имена `g_matWorldToProjectionMultiview` и т. п. — рабочим путём это не подтверждено.
- `m_pVrQueryGpuTime` в DX11 — замер времени GPU, не стерео.

## Риски и открытые вопросы (закрывать по порядку)

1. Перенаправит ли Steam запуск копии в оригинал (этап 0) — блокер всего плана.
2. Какие RT пайплайна глобальны по имени (RenderDoc, этап 1).
3. Есть ли off-center поля в `CViewSetup` Source 2.
4. Поддерживает ли engine путь split-screen с двумя viewport'ами без второго игрока на клиенте.
5. Как выстроен порядок видов на render thread (где ставить маркеры «вид готов»).
6. Порядок и альфа слоёв в StereoKit 0.3.11.
7. Укладывается ли Dota с двумя видами в 90 Гц на машине владельца.

## Оценка сроков (один человек)

- Этапы 0–2 (копия, наблюдение, моно-камера из OpenXR): 2–4 недели.
- Этап 3 (два вида одного тика): 2–6 недель — главное препятствие.
- Этапы 4–6 (проекция, подача, HUD/эффекты): 1–3 месяца.
- После каждого патча Dota: от дня до недели, если обновлять копию.

## Источники по рискам

- Valve Developer Wiki, VAC (инжект в CS2 только в insecure-режиме, история с Anti-Lag+): https://developer.valvesoftware.com/wiki/Valve_Anti-Cheat
- Valve Developer Wiki, параметры командной строки Source 2 (`-insecure`): https://developer.valvesoftware.com/wiki/Command_line_options_(Source_2)
- Honeypot-баны в Dota 2 (февраль 2023): https://gamedeveloper.com/business/valve-uses-honeypot-to-catch-and-permanently-ban-40-000-cheaters-in-dota
