import { expect, test } from "bun:test";
import { runInNewContext } from "node:vm";

const source = await Bun.file("content/dota_addons/quest_range/panorama/scripts/custom_game/quest_range.js").text();
const COLORS = ["#000000", "#0000ff", "#00ff00", "#00ffff", "#ff0000", "#ff00ff", "#ffff00", "#ffffff"];
const W = 1200, H = 800, F = 0.484, REACH = 40;

function forward(yaw: number, pitch: number) {
    const a = yaw * Math.PI / 180, t = pitch * Math.PI / 180;
    return [-Math.sin(a) * Math.cos(t), Math.cos(a) * Math.cos(t), -Math.sin(t)];
}

// The pose stamp as the headset reads it: header 5 2, thirteen 3-bit digits, checksum.
function decode(cells: { style: Record<string, string> }[]) {
    const digits = cells.map(c => COLORS.indexOf(c.style.backgroundColor));
    expect(digits.slice(0, 2)).toEqual([5, 2]);
    const data = digits.slice(2, 15);
    expect(digits[15]).toBe(data.reduce((a, b) => a + b, 0) & 7);
    const bits = data.flatMap(d => [d & 1, (d >> 1) & 1, (d >> 2) & 1]);
    const take = (from: number, count: number) => bits.slice(from, from + count).reduce((v, b, i) => v | (b << i), 0);
    return { seq: take(0, 8), yaw: take(8, 12) * 360 / 4096, pitch: take(20, 9) / 4 - 40, focal: take(29, 10) / 1024 };
}

test("Panorama drives the first-person camera, stamps its pose and maps shots and clicks", () => {
    const events: Record<string, (data: object) => void> = {};
    const calls: unknown[] = [];
    const camera = { yaw: 0, pitch: 60, look: [0, 0], offset: 0, distance: 1200 };
    const tag = { visible: false };
    const cells: { style: Record<string, string> }[] = [];
    const bars: { style: Record<string, string>, visible: boolean, DeleteAsync(): void }[] = [];
    let removed = false;
    let origin: number[] | undefined = [10, 20, 100];
    let hud = true;
    let frame: (() => void) | undefined;
    let target = false;
    let picked: number[] = [];
    // A pinhole camera at the look-at point pulled back along the view, lifted by the height offset.
    function position() {
        const f = forward(camera.yaw, camera.pitch);
        return [camera.look[0] - f[0] * camera.distance, camera.look[1] - f[1] * camera.distance,
            100 + camera.offset - f[2] * camera.distance];
    }
    function project(x: number, y: number, z: number) {
        const c = position(), f = forward(camera.yaw, camera.pitch), a = camera.yaw * Math.PI / 180;
        const right = [Math.cos(a), Math.sin(a), 0];
        const up = [right[1] * f[2] - right[2] * f[1], right[2] * f[0] - right[0] * f[2], right[0] * f[1] - right[1] * f[0]];
        const d = [x - c[0], y - c[1], z - c[2]];
        const dot = (v: number[]) => d[0] * v[0] + d[1] * v[1] + d[2] * v[2];
        const depth = dot(f);
        return depth <= 0 ? [-1, -1] : [W / 2 + F * W * dot(right) / depth, H / 2 - F * W * dot(up) / depth];
    }
    runInNewContext(source, {
        $: { Msg() {}, GetContextPanel: () => ({ actualuiscale_x: .75, actualuiscale_y: .75, FindChildTraverse: () => tag }),
            CreatePanel(_: string, parent: object) {
                const panel = { style: {}, visible: false, DeleteAsync() { removed = true; } };
                if (parent === tag) cells.push(panel);
                else bars.push(panel);
                return panel;
            },
            Schedule(_: number, fn: () => void) { frame = fn; } },
        Players: { GetPlayerHeroEntityIndex: () => 52, GetLocalPlayer: () => 0 },
        GameEvents: {
            Subscribe(name: string, fn: (data: object) => void) { events[name] = fn; },
            SendCustomGameEventToServer(name: string, data: object) { calls.push([name, data]); },
        },
        Entities: { IsEnemy: () => true, IsAlive: () => true, IsValidEntity: () => true,
            GetAbsOrigin: (id: number) => id === 77 ? [10, 320, 100] : origin,
            GetHealthBarOffset: () => 100, GetHealthPercent: () => 42 },
        PlayerOrderIssuer_t: { DOTA_ORDER_ISSUER_PASSED_UNIT_ONLY: 2 },
        dotaunitorder_t: { DOTA_UNIT_ORDER_ATTACK_TARGET: 4, DOTA_UNIT_ORDER_MOVE_TO_POSITION: 1 },
        Game: { WorldToScreenX: (x: number, y: number, z: number) => project(x, y, z)[0],
            WorldToScreenY: (x: number, y: number, z: number) => project(x, y, z)[1],
            GetScreenWidth: () => W, GetScreenHeight: () => H, PrepareUnitOrders(order: object) { calls.push(order); } },
        DotaDefaultUIElement_t: { DOTA_DEFAULT_UI_ACTION_PANEL: 3, DOTA_DEFAULT_UI_ACTION_MINIMAP: 4,
            DOTA_DEFAULT_UI_INVENTORY_PANEL: 5, DOTA_DEFAULT_UI_INVENTORY_QUICKBUY: 8, DOTA_DEFAULT_UI_INVENTORY_GOLD: 11,
            DOTA_DEFAULT_UI_TOP_BAR: 29, DOTA_DEFAULT_UI_QUICK_STATS: 25, DOTA_DEFAULT_UI_INVENTORY_SHOP: 6,
            DOTA_DEFAULT_UI_INVENTORY_COURIER: 9, DOTA_DEFAULT_UI_TOP_MENU_BUTTONS: 18 },
        GameUI: {
            SetDefaultUIEnabled(part: number, on: boolean) { expect(Number.isInteger(part)).toBe(true); hud = on; },
            FindScreenEntities(pos: number[]) { picked = pos; return target ? [{ entityIndex: 42, accurateCollision: true }] : []; },
            GetScreenWorldPosition: ([x, y]: number[]) => [x, y, 0],
            SetCameraYaw(yaw: number) { camera.yaw = yaw; }, SetCameraTarget() {},
            SetCameraPitchMin(pitch: number) { camera.pitch = pitch; }, SetCameraPitchMax(pitch: number) { expect(pitch).toBe(camera.pitch); },
            SetCameraDistance(d: number) { camera.distance = d; }, SetCameraTerrainAdjustmentEnabled() {},
            SetCameraLookAtPositionHeightOffset(h: number) { camera.offset = h; },
            GetCameraPosition: position,
            SetCameraPositionFromLateralLookAtPosition(x: number, y: number) { camera.look = [x, y]; calls.push("camera"); },
            MoveCameraToEntity(id: number) { calls.push(id); },
        },
    });

    // Tactical: the panel point becomes a move or an attack order.
    const point = { x: .25, y: .75, shot: 0 };
    events.qr_point(point);
    expect(calls.pop()).toMatchObject({ Position: [300, 600, 0], OrderType: 1, UnitIndex: 52 });
    target = true;
    events.qr_point(point);
    expect(calls.pop()).toMatchObject({ TargetIndex: 42, OrderType: 4 });

    // First person: HUD off, camera at the hero's eye, looking where the headset says.
    events.qr_view({ eye: 1, yaw: 0, pitch: 8 });
    expect(hud).toBe(false);
    expect(camera.distance).toBe(REACH);
    expect(camera.pitch).toBe(8);
    expect(tag.visible).toBe(false);
    for (let i = 0; i < 3; i++) frame!();
    const c = position();
    expect(c[0]).toBeCloseTo(10);
    expect(c[1]).toBeCloseTo(20);
    expect(c[2]).toBeCloseTo(100 + 140);
    expect(tag.visible).toBe(true);
    let pose = decode(cells);
    expect(pose.yaw).toBe(0);
    expect(pose.pitch).toBe(8);
    expect(pose.focal).toBeCloseTo(F, 2);
    events.qr_bars({ ids: "77" });
    frame!();
    expect(bars[0].visible).toBe(true);
    expect(bars[0].style.width).toBe("64px");
    const [left, top] = bars[0].style.position.split(" ").map(parseFloat);
    expect((left + 32) * .75).toBeCloseTo(W / 2);
    expect((top + 8) * .75).toBeCloseTo(project(10, 320, 200)[1]);
    expect(bars[1].style.width).toBe("42%");
    pose = decode(cells);

    // Each frame stamps the pose set on the frame before: what the engine renders now.
    events.qr_view({ eye: 1, yaw: 90, pitch: 20 });
    const before = pose.seq;
    frame!();
    expect(position()[2]).toBeCloseTo(240, 3);
    pose = decode(cells);
    expect([pose.seq, pose.yaw, pose.pitch]).toEqual([(before + 1) & 255, 0, 8]);
    frame!();
    pose = decode(cells);
    expect([pose.seq, pose.yaw, pose.pitch]).toEqual([(before + 2) & 255, 90, 20]);
    expect(camera.yaw).toBe(90);
    events.qr_view({ eye: 1, yaw: 359.5, pitch: 0 });
    for (let i = 0; i < 12; i++) frame!();
    pose = decode(cells);
    expect(pose.yaw).toBeCloseTo(359.5, 0);
    expect(pose.pitch).toBe(0);
    expect(position()[2]).toBeCloseTo(240, 1);

    camera.pitch = 60;
    frame!();
    expect(tag.visible).toBe(false);
    expect(camera.pitch).toBe(0);
    frame!();
    expect(tag.visible).toBe(true);

    // qr_focus is ignored in first person, and centers camera on hero in map view.
    calls.length = 0;
    events.qr_focus({});
    expect(calls).toHaveLength(0);

    // No hero, no stamp: the headset keeps its last frames.
    origin = undefined;
    frame!();
    expect(tag.visible).toBe(false);
    origin = [10, 20, 100];
    frame!(); frame!();
    expect(tag.visible).toBe(true);

    // A shot along the view lands at the centre of the screen; one behind the camera finds nothing.
    calls.length = 0;
    events.qr_point({ yaw: 359.5, pitch: 0, shot: 1 });
    expect(picked[0]).toBeCloseTo(W / 2);
    expect(picked[1]).toBeCloseTo(H / 2);
    expect(calls.pop()).toEqual(["qr_shoot", { target: 42 }]);
    events.qr_point({ yaw: 10, pitch: 5, shot: 1 });
    expect(picked[0]).toBeLessThan(W / 2);
    expect(picked[1]).toBeGreaterThan(H / 2);
    events.qr_point({ yaw: 180, pitch: 0, shot: 1 });
    expect(calls.pop()).toEqual(["qr_shoot", { target: -1 }]);
    target = false;
    events.qr_point({ yaw: 359.5, pitch: 0, shot: 1 });
    expect(calls.pop()).toEqual(["qr_shoot", { target: -1 }]);

    // Back to the map.
    calls.length = 0;
    events.qr_view({ eye: 0, yaw: 0 });
    expect(removed).toBe(true);
    expect(calls.pop()).toEqual(52);
    expect(camera.pitch).toBe(60);
    expect(camera.distance).toBe(1200);
    expect(hud).toBe(true);
    expect(tag.visible).toBe(false);
    // A stale frame from the first-person loop does nothing after leaving it.
    frame!();
    expect(calls).toHaveLength(0);
    expect(tag.visible).toBe(false);
    events.qr_focus({});
    expect(calls.pop()).toEqual(52);
});
