import { expect, test } from "bun:test";
import { runInNewContext } from "node:vm";

const source = await Bun.file("content/dota_addons/quest_range/panorama/scripts/custom_game/quest_range.js").text();
test("Panorama maps normalized coordinates to orders, shots and camera updates", () => {
    const events: Record<string, (data: object) => void> = {};
    const calls: unknown[] = [];
    const camera = { yaw: 0, pitch: 0 };
    const tag = { visible: false };
    const cells: {style: Record<string,string>}[] = [];
    let position = [10, 56, 92];
    let hud = true;
    let frame: (() => void) | undefined;
    let target = false;
    runInNewContext(source, {
        $: { Msg() {}, GetContextPanel: () => ({ FindChildTraverse: () => tag }),
            CreatePanel() { const cell = {style:{}}; cells.push(cell); return cell; }, Schedule(_: number, fn: () => void) { frame = fn; } },
        Players: { GetPlayerHeroEntityIndex: () => 52, GetLocalPlayer: () => 0 },
        GameEvents: {
            Subscribe(name: string, fn: (data: object) => void) { events[name] = fn; },
            SendCustomGameEventToServer(name: string, data: object) { calls.push([name, data]); },
        },
        Entities: { IsEnemy: () => true, IsAlive: () => true, GetAbsOrigin: () => [10,20,0] },
        PlayerOrderIssuer_t: { DOTA_ORDER_ISSUER_PASSED_UNIT_ONLY: 2 },
        dotaunitorder_t: { DOTA_UNIT_ORDER_ATTACK_TARGET: 4, DOTA_UNIT_ORDER_MOVE_TO_POSITION: 1 },
        Game: { WorldToScreenX: (x:number, y:number) => {
                const a = camera.yaw*Math.PI/180;
                return 600 + 10*((x-position[0])*Math.cos(a)+(y-position[1])*Math.sin(a));
            }, GetScreenWidth: () => 1200, GetScreenHeight: () => 800, PrepareUnitOrders(order: object) { calls.push(order); } },
        DotaDefaultUIElement_t: { DOTA_DEFAULT_UI_ACTION_PANEL: 3, DOTA_DEFAULT_UI_ACTION_MINIMAP: 4,
            DOTA_DEFAULT_UI_INVENTORY_PANEL: 5, DOTA_DEFAULT_UI_INVENTORY_QUICKBUY: 8, DOTA_DEFAULT_UI_INVENTORY_GOLD: 11,
            DOTA_DEFAULT_UI_TOP_BAR: 29, DOTA_DEFAULT_UI_QUICK_STATS: 25 },
        GameUI: {
            SetDefaultUIEnabled(part:number, on:boolean) { expect(Number.isInteger(part)).toBe(true); hud = on; },
            FindScreenEntities: () => target ? [{entityIndex: 42, accurateCollision: true}] : [],
            GetScreenWorldPosition: ([x,y]: number[]) => [x,y,0],
            SetCameraYaw(yaw: number) { camera.yaw = yaw; }, SetCameraTarget() {},
            SetCameraPitchMin(pitch: number) { camera.pitch = pitch; }, SetCameraPitchMax() {},
            SetCameraDistance() {}, SetCameraTerrainAdjustmentEnabled() {}, SetCameraLookAtPositionHeightOffset() {},
            GetCameraPosition: () => position, GetCameraLookAtPositionHeightOffset: () => 0,
            SetCameraPositionFromLateralLookAtPosition(x: number,y: number) { position = [x,y,92]; calls.push([x,y]); },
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
    expect(position[0]).toBeCloseTo(8.2);
    expect(camera.pitch).toBe(8);
    expect(hud).toBe(false);
    expect(tag.visible).toBe(true);
    expect(cells[0].style.backgroundColor).toBe("#00ffff");
    const left = cells.slice(1).map(c => c.style.backgroundColor);
    events.qr_view({eye:1, yaw:90, pitch:20});
    frame!();
    expect(camera.yaw).toBe(0);
    expect(position[0]).toBeCloseTo(11.8);
    expect(tag.visible).toBe(true);
    expect(cells[0].style.backgroundColor).toBe("#ff00ff");
    expect(cells.slice(1).map(c => c.style.backgroundColor)).toEqual(left);
    frame!();
    expect(camera.yaw).toBeCloseTo(54);
    expect(camera.pitch).toBeCloseTo(15.2);
    expect(tag.visible).toBe(false);
    frame!();
    expect(tag.visible).toBe(true);
    position[2] += 1;
    frame!();
    expect(tag.visible).toBe(false);
    function pairs(n:number) {
        for (let i = 0; i < n; i++) {
            frame!();
            if (!tag.visible) frame!();
            expect(tag.visible && cells[0].style.backgroundColor === "#00ffff").toBe(true);
            frame!();
            expect(tag.visible && cells[0].style.backgroundColor === "#ff00ff").toBe(true);
        }
    }
    pairs(20);
    expect(camera.yaw).toBeCloseTo(90);
    expect(camera.pitch).toBeCloseTo(20);
    expect(position[0]).toBeCloseTo(-36-110*Math.cos(20*Math.PI/180));
    expect(position[1]).toBeCloseTo(21.8);
    events.qr_view({eye:1, yaw:350, pitch:20});
    pairs(20);
    events.qr_view({eye:1, yaw:10, pitch:20});
    frame!();
    expect(camera.yaw).toBeCloseTo(2);
    calls.length = 0;

    events.qr_point({...point,shot:1});
    expect(calls.pop()).toEqual(["qr_shoot",{target:42}]);
    target = false;
    events.qr_point({...point,shot:1});
    expect(calls.pop()).toEqual(["qr_shoot",{target:-1}]);
    events.qr_view({eye:0, yaw:0});
    expect(calls.pop()).toEqual(52);
    expect(camera.pitch).toBe(60);
    expect(hud).toBe(true);
    // A stale frame from the first-person loop does nothing after leaving it.
    frame!();
    expect(calls).toHaveLength(0);
});
