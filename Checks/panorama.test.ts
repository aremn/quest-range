import { expect, test } from "bun:test";
import { runInNewContext } from "node:vm";

const source = await Bun.file("content/dota_addons/quest_range/panorama/scripts/custom_game/quest_range.js").text();
test("Panorama maps normalized coordinates to orders, shots and camera updates", () => {
    const events: Record<string, (data: object) => void> = {};
    const calls: unknown[] = [];
    const camera = { yaw: 0, pitch: 0 };
    let frame: (() => void) | undefined;
    let target = false;
    runInNewContext(source, {
        $: { Msg() {}, Schedule(_: number, fn: () => void) { frame = fn; } },
        Players: { GetPlayerHeroEntityIndex: () => 52, GetLocalPlayer: () => 0 },
        GameEvents: {
            Subscribe(name: string, fn: (data: object) => void) { events[name] = fn; },
            SendCustomGameEventToServer(name: string, data: object) { calls.push([name, data]); },
        },
        Entities: { IsEnemy: () => true, IsAlive: () => true, GetAbsOrigin: () => [10,20,0] },
        PlayerOrderIssuer_t: { DOTA_ORDER_ISSUER_PASSED_UNIT_ONLY: 2 },
        dotaunitorder_t: { DOTA_UNIT_ORDER_ATTACK_TARGET: 4, DOTA_UNIT_ORDER_MOVE_TO_POSITION: 1 },
        Game: { GetScreenWidth: () => 1200, GetScreenHeight: () => 800, PrepareUnitOrders(order: object) { calls.push(order); } },
        GameUI: {
            FindScreenEntities: () => target ? [{entityIndex: 42, accurateCollision: true}] : [],
            GetScreenWorldPosition: ([x,y]: number[]) => [x,y,0],
            SetCameraYaw(yaw: number) { camera.yaw = yaw; }, SetCameraTarget() {},
            SetCameraPitchMin(pitch: number) { camera.pitch = pitch; }, SetCameraPitchMax() {},
            SetCameraDistance() {}, SetCameraTerrainAdjustmentEnabled() {}, SetCameraLookAtPositionHeightOffset() {},
            GetCameraPosition: () => [10, 56, 92], GetCameraLookAtPositionHeightOffset: () => 0,
            SetCameraPositionFromLateralLookAtPosition(x: number,y: number) { calls.push([x,y]); },
            MoveCameraToEntity(id: number) { calls.push(id); },
        },
    });
    const point = {x: .25, y: .75, shot: 0};
    events.qr_point(point);
    expect(calls.pop()).toMatchObject({Position:[300,600,0], OrderType:1, UnitIndex:52});
    target = true;
    events.qr_point(point);
    expect(calls.pop()).toMatchObject({TargetIndex:42, OrderType:4});
    events.qr_view({eye:1, yaw:0});
    expect(calls.pop()).toEqual([10,165]);
    expect(camera.pitch).toBe(8);

    // Head angles arrive at the server tick. The camera eases toward them.
    events.qr_view({eye:1, yaw:90, pitch:20});
    frame!();
    expect(camera.yaw).toBeCloseTo(54);
    expect(camera.pitch).toBeCloseTo(15.2);
    for (let i = 0; i < 20; i++) frame!();
    expect(camera.yaw).toBeCloseTo(90);
    expect(camera.pitch).toBeCloseTo(20);
    const [x, y] = calls.pop() as number[];
    expect(x).toBeCloseTo(-135);
    expect(y).toBeCloseTo(20);
    // Across north the camera takes the short way round.
    events.qr_view({eye:1, yaw:350, pitch:20});
    for (let i = 0; i < 20; i++) frame!();
    events.qr_view({eye:1, yaw:10, pitch:20});
    frame!();
    expect(camera.yaw).toBeCloseTo(2);
    calls.length = 0;

    events.qr_point({...point,shot:1});
    expect(calls.pop()).toEqual(["qr_shoot",{target:42}]);
    target = false;
    events.qr_point({...point,shot:1});
    expect(calls).toHaveLength(0);
    events.qr_view({eye:0, yaw:0});
    expect(calls.pop()).toEqual(52);
    expect(camera.pitch).toBe(60);
    // A stale frame from the first-person loop does nothing after leaving it.
    frame!();
    expect(calls).toHaveLength(0);
});
