# Source 2 и VR в Dota 2

Steam build 27492200, клиент 7041. Исследована копия в `out/source2-study/dota`. Для анализа скопированы 131 PE, 5 индексов VPK, 3 пакета шейдеров и служебные файлы. SHA-256 всех 131 PE совпали с установленными. Копия непригодна для запуска, в ней нет основных пакетов контента. Игра не запускалась.

## Вывод

В поставке есть отдельные компоненты для нескольких видов и VR, но **доступного из Workshop, Panorama, Lua или ConVar способа получить две проекции живого мира матча на одном тике до финального композита нет**. Декомпиляция `engine2.dll` и `client.dll` показала, что основной рендер строит один `ISceneView` (`Player %d`) на слот игрока (дополнительный проход — только 3D skybox), а все вторичные рендер-таргеты (`C_DOTACapture*`, `DOTAScenePanel`, portrait renderer) работают в изолированных вторичных `CSceneWorld`. Руки и оружие Quest Range уже рисуются в 3D; мир Dota по-прежнему приходит как одно плоское изображение.

## Доказательства

- REA CLI `inspect-artifact` идентифицировал восемь модулей. Полные Evidence ID и SHA-256 в [evidence.txt](out/source2-study/evidence.txt), отчёты в `out/source2-study/*.rea.json`. После установки Ghidra 12.1.4 оба запуска REA trace указывают её в upstream_analysis_profile. Для повторного запуска на этом ПК используй [профиль CLI](out/source2-study/Rea-Ghidra.ps1) с аргументами `doctor --provider ghidra --json`. Профиль задаёт JDK 21 и каталог Ghidra на время команды.
- [Импорты и строки](out/source2-study/pe.json) проверены через pefile, включая delay imports. Нет прямого импорта openxr_loader или openvr_api. SDL3 экспортирует семь функций XR. Из всей копии только panorama.dll напрямую импортирует SDL3, среди 31 импорта нет XR. Имена SDL_OpenXR_* и SDL_*GPUXR* найдены только в самой SDL3. Это не исключает динамического разрешения функций. В EXE/DLL нет найденных ASCII-имён xrLocateViews, xrWaitFrame, xrBeginFrame, xrEndFrame или VR_GetGenericInterface.
- В materialsystem2 есть g_matWorldToProjectionMultiview, g_vCameraPositionWsMultiview, g_vWorldToCameraOffsetMultiview. [engine2](out/source2-study/engine2.txt) содержит имена AddViewsToSceneSystemForSplitScreenSlot и ISceneView, [scenesystem](out/source2-study/scenesystem.txt) содержит Thread_RenderView. Это признаки поддержки нескольких видов на уровне движка. Они не доказывают, что игровой клиент отправляет стереопару. В engine2 также есть сообщение об ограничении split-screen одним пользователем в режиме Tools. r_stereo_mode_parallel найден только в vconsole2.exe.
- В [индексе Dota](out/source2-study/dota-pak01_dir.vpk.txt) есть 143 ресурса под vr_env, включая аватары и эффекты. Поиск по названиям ресурсов не устанавливает работоспособность старого режима.
- В client.dll видны имена SetCameraYaw, SetCameraPitchMin/Max, SetCameraTargetPosition и DOTAScenePanel. В [типах Panorama](https://unpkg.com/@moddota/panorama-types@latest/types/api.d.ts) нет найденного управления парой проекций и выдачи двух render targets живого матча. Независимость панели от основного вида не означает доступ к миру матча.

## Что показала декомпиляция

[REA trace для engine2](out/source2-study/engine.trace.json) указал на функцию настройки split-screen. В [локальном выводе Ghidra](out/source2-study/engine-views.txt) проверены три участка.

| Строки | Наблюдение | Значение для VR |
|---|---|---|
| 11–116 | Сервис ограничивает число пользователей диапазоном 1–4. В ветке Tools пишет 1. | Вторая локальная учётная запись не даёт второй глаз. Ограничение относится к игрокам. |
| 118–246 | В ветке игрового мира один вызов сборки вида на элемент итератора слотов. В отдельной ветке создаётся MainView с ClearLayer. | Второй вызов на правый глаз в этом цикле не найден. |
| 247–конец | Три таблицы обратных вызовов из RTTI AddViewsToSceneSystemForSplitScreenSlot сходятся на одной функции. Она формирует Player %d, запрашивает output_color_back_buffer и output_depth_back_buffer. Видны также GameOverlay и DebugUI. | Цвет и глубина описывают один вид. Наличие двух имён ресурсов не показывает число слоёв текстуры и не даёт аддону доступа к глубине. |

Прямой анализ всего engine2 в Headless достиг лимита 150 с. Повторное чтение сохранённого проекта дало псевдокод этих трёх функций. Вывод ограничен проверенной веткой, динамические вызовы и внутреннее разворачивание одного вида в несколько проекций не исключены. В REA для двух трасс использована Ghidra 12.1.4. Для анализа обратных вызовов использован [локальный скрипт Ghidra](out/source2-study/scripts/ViewEvidence.java).

- [REA trace для материалов](out/source2-study/materials.trace.json) нашёл имя матрицы, прямых ссылок на строку не нашёл. [Отдельная проверка Ghidra](out/source2-study/material-views.txt) дала такой же результат для g_bStereoEnabled, g_flStereoCameraIndex и трёх полей Multiview. Чтение по смещению внутри структуры или через таблицу остаётся возможным. Считать имя поля консольной командой оснований нет.
- В [DX11](out/source2-study/dx11-views.txt) функция с диагностикой m_pVrQueryGpuTime создаёт два disjoint-запроса и шесть timestamp-запросов. Соседняя функция читает результаты. Это соответствует [механизму измерения времени GPU в D3D11](https://learn.microsoft.com/en-us/windows/win32/api/d3d11/ne-d3d11-d3d11_query). В исследованной функции нет признаков выбора глаза или передачи стереопары.
- [Разбор VPK](out/source2-study/decode.ts) охватил 531 VCS из пакетов shaders_pc, включая 182 из dota и 349 из core. В первом распакованном буфере KV3 v5 у 244 есть PerViewConstantBuffer_t. Ни у одного не нашлось явных строк stereo, multiview, viewindex, viewportarrayindex, rendertargetarrayindex или middleeye. Не нашлось и обычного g_matWorldToProjection. Имена полей могут отсутствовать при наличии самого буфера. Это не тест исполняемых инструкций шейдеров. [Результат](out/source2-study/shaders.json) и [формат буферов](https://github.com/ValveResourceFormat/ValveResourceFormat/blob/master/ValveResourceFormat/Resource/ResourceTypes/BinaryKV3.cs).

## Откуда берётся задержка

В [Look.Step](Quest/Look.cs) при непрерывном повороте целевая частота команд теперь 60 Гц вместо 40 Гц. Идеализированное среднее ожидание очередного интервала падает с 12,5 до 8,33 мс без учёта дискретности кадров и порога 0,35°. Команда уходит до синхронного Map. Тесты на 72/90/120 Гц подтвердили 60 отправок в секунду при равномерном движении. Это расчёт для обновления содержимого Dota, а не замер задержки головы. Уже захваченную плоскость OpenXR показывает с текущим поворотом головы.

Команда проходит VConsole, Lua и Panorama. Кадр маркируется по предыдущей применённой позе. [Capture](Quest/Capture.cs) забирает наиболее свежий WGC-кадр, читает метку через синхронный D3D11 Map и копирует изображение на GPU. Восемь текстур хранят историю для периферии, а не очередь на восемь кадров. В [Stage](Quest/Stage.cs) мир проецируется на плоскость в 3 м. Глубины объектов она не содержит.

В коммите 541f7fd глаза чередовались. При 60 кадрах/с это максимум 30 непересекающихся пар/с и разница минимум 16,7 мс между глазами без пропусков. При 90°/с это 1,5° движения за интервал. Фиксация угла пары не останавливает крипа.

## Как проверить нативный путь

1. Проверить один кадр игрового мира в Tools на запускаемой копии. По событиям рендера сцены отличить две независимые проекции от теней, миникарты и оверлея. Для массива текстур проверить оба слоя, для отдельных проходов сравнить матрицы камеры и объекты в обоих выводах. Один проход допустим при наличии двух отдельных результатов. Для первого прототипа проще два прохода одного состояния мира. Оптимизацию Multiview подключать после проверки корректности. Критерий успеха — две разные проекции одного simulation tick, разные перекрытия ближним объектом, одинаковое состояние движущегося объекта.
2. Если доступ подтверждён, один владелец XR-сессии получает позы и асимметричные FOV обоих глаз на одно predictedDisplayTime. Брать позы максимально поздно перед подготовкой видов. Сохранять 6DoF. В масштабе Quest Range 64 мм IPD дают 5,6 игровых единицы между глазами, фактическое расстояние берётся из поз рантайма. Использовать единый кадр и обе проекции. См. [OpenXR](https://registry.khronos.org/OpenXR/specs/1.1-khr/html/xrspec.html).
3. Предпочтительно рендерить в XR swapchain. Если остаётся внешний клиент, потребуется поддержка со стороны производителя изображений. Для D3D11 на том же адаптере возможны [общие GPU-текстуры](https://learn.microsoft.com/en-us/windows/win32/api/d3d11_1/nf-d3d11_1-id3d11device1-opensharedresource1) с явной синхронизацией. Передавать метаданные пары вместе с изображениями, пропускать устаревшие пары целиком. Не запускать второй цикл xrWaitFrame параллельно StereoKit. WGC в таком пути не нужен.
4. Проверка геометрии на стенде с параллельными симметричными камерами. При ширине 1440 px на глаз, горизонтальном FOV 90° и IPD 64 мм фокус равен 720 px. Ожидаемая разность горизонтальных координат равна 720 × 0,064 / Z. Для 1 м это 46,08 px, для 3 м — 15,36 px, для 10 м — 4,61 px. Плоскость текущего клиента на 3 м даёт одинаковую глубину всем точкам одного кадра. Для реального шлема использовать его матрицы и учесть асимметрию FOV.
5. Измерять p50/p95/p99 времени от позы до готовности пары, GPU-время, возраст отданной пары, пропуски и репроекцию. Бюджет при 72 Гц составляет 13,89 мс, при 90 Гц — 11,11 мс. Отдельно измерять кодирование, сеть и декодирование Steam Link. Реальную motion-to-photon задержку подтвердить на шлеме. В этом проходе живых замеров нет.

Если второй вид недоступен, для стерео остаётся самостоятельный рендерер сцены по данным аддона. Это отдельная архитектура с затратами на карту, видимость, эффекты и анимации. Решение о ней стоит принимать после проверки второго вида.

## Стенд одного кадра

`dotnet run --project Checks -c Release -- --stereo out/stereo` строит один список геометрии с мечом и руками из пользовательского FBX. Внутри одного SK.Step обе камеры видят один список без изменения сцены. Контроль — снимок центральной камеры на той же плоскости Stage.Plane и Look.Place, что использует клиент. Считывание пикселей применяется только в тесте. Стенд не запускает Dota.

| Вход | 1 м | 3 м | 10 м | Дальний объект за преградой, пиксели слева / справа |
|---|---:|---:|---:|---:|
| [Геометрия](out/stereo/world.png) | 46 px | 15 px | 4,5 px | 0 / 864 |
| [Плоскость](out/stereo/plane.png) | 15 px | 15 px | 15 px | 360 / 360 |

Стереопара на D3D11 прошла проверку знака, величины параллакса и видимости. Для живой игры нужен доступ к сцене до сведения в экранное изображение.

### Дополнительная декомпиляция `engine2.dll` и `client.dll` (подтверждение отсутствия второго живого вида)

- **`engine2.dll` ([engine-deep.txt](out/source2-study/engine-deep.txt))**: декомпиляция `FUN_180249890`, `FUN_18024b1f0` и XREF всех ConVar (`DAT_18091ca60..DAT_18091cce8`) внутри `CRenderingWorldSession::AddViewsToSceneSystemForSplitScreenSlot` подтвердила: дополнительная структура вида (`local_8d8`, флаг `param_5 + 0x551 & 1`) — это **3D skybox** (`param_5 + 0x598` scale, `+0x5a8` skybox world), а не второй глаз. Среди ConVar пайплайна (`r_indirectlighting`, `r_rendersun`, `r_drawdecals`, `r_drawviewmodel`, `r_directlighting`, `r_ssao`, `r_translucent`, `r_drawskybox`, `fog_enable`, `mat_wireframe`, `mat_fullbright`, `r_dof_override`, `mat_overdraw`) нет ни одного флага stereo/multiview.
- **`client.dll` — основной вид ([client-views.txt](out/source2-study/client-views.txt))**: `loopmodegame.cpp::AddViewsToSceneSystem` (`0x181c81e40`) собирает один `CViewSetup` для единственной основной камеры, при наличии добавляет 3D skybox и передаёт его в `engine2!CRenderingWorldSession::AddViewsToSceneSystem`.
- **`client.dll` — `C_DOTACapture*` и `_rt_capture_*` ([client-views.txt](out/source2-study/client-views.txt))**: `FUN_181f05f80` вызывает `ISceneSystem::CreateSceneWorld` и создаёт отдельный вторичный мир `"__DOTACaptureWorld"` (`"capture dynamic entities"`, `"dota_portrait_entity"`). Все цели `_rt_capture.vtex`, `_rt_capture_killcam.vtex`, `_rt_capture_courier.vtex`, `_rt_capture_multiunit.vtex`, `_rt_capture_hero_recorder.vtex` рендерят изолированный портретный/превью-мир, а не основной `CSceneWorld` матча.
- **`client.dll` — `DOTAScenePanel` и `point_camera` ([client-views.txt](out/source2-study/client-views.txt), [client-viewrender.txt](out/source2-study/client-viewrender.txt))**: `dota_portrait_world_renderer.cpp` (`0x18316edeb`) рендерит отдельный UI-мир панели, а не камеру живого матча. `CPointCamera_API::SetOnAndTurnOthersOff` (`0x18072b8c0`) лишь переключает флаг `m_bActive` на сущностях `point_camera` (отдельного render-to-texture пайплайна живого матча для `point_camera` нет). `m_bOnlyRenderToTexture` / `only_render_to_texture` относится к `C_PointClientUIWorldPanel`.
- **`scenesystem.dll`, `rendersystemdx11.dll`, `rendersystemvulkan.dll`, `gameinfo.gi`**: в DX11/Vulkan рендерерах и `scenesystem.dll` нет строк/путей `OpenXR`, `OpenVR`, `VK_KHR_multiview`, `stereo`, `eye_index` или `hmd`. В `dota/gameinfo.gi` объявлены только обычные режимы (`DotaDeferred`, `DotaForward`, `Depth`, `Tools*`).

### Итог по архитектуре

Доступного из Workshop/Panorama/Lua интерфейса второго вида живого матча нет. Для настоящего стерео мира требуется выбор архитектуры с владельцем: либо **самостоятельный 3D-рендер мира в `Quest.exe` (StereoKit/OpenXR) по состоянию из Lua-аддона**, либо **нативный C++ хук в изолированной офлайн-копии Dota (`-insecure`)** поверх `ISceneSystem`/D3D11.
