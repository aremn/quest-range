(function () {
    "use strict";
    function hero() { return Players.GetPlayerHeroEntityIndex(Players.GetLocalPlayer()); }

    // First-person eye above the hero origin and the distance to the camera's look-at point, in Dota units.
    // The headset uses the same eye height to place the hands in the scene.
    const EYE = 140, REACH = 40;
    let eye = false, loop = 0, yaw = 0, pitch = 8, offset = 0, seq = 0, focal = 0, applied = null;
    function clamp(v, lo, hi) { return Math.max(lo, Math.min(hi, v)); }

    // Each frame carries the camera it was rendered with: two header cells, 13 cells of three bits
    // (one per colour channel) and a checksum cell. Visible only in the captured game window.
    const tag = $.GetContextPanel().FindChildTraverse("PoseTag");
    const COUNT = 16, cells = [];
    const COLORS = ["#000000", "#0000ff", "#00ff00", "#00ffff", "#ff0000", "#ff00ff", "#ffff00", "#ffffff"];
    for (let i = 0; i < COUNT; ++i) {
        const cell = $.CreatePanel("Panel", tag, "");
        cell.style.width = (100 / COUNT) + "%";
        cell.style.height = "100%";
        cell.style.position = (i * 100 / COUNT) + "% 0px 0px";
        cells.push(cell);
    }
    function stamp(pose) {
        const bits = [];
        function put(value, count) { for (let i = 0; i < count; ++i) bits.push((value >> i) & 1); }
        put(pose.seq, 8);
        put(Math.round(pose.yaw / 360 * 4096) & 4095, 12);
        put(clamp(Math.round((pose.pitch + 40) * 4), 0, 511), 9);
        put(clamp(Math.round(pose.focal * 1024), 0, 1023), 10);
        const digits = [5, 2];
        let sum = 0;
        for (let i = 0; i < 39; i += 3) {
            const d = bits[i] | (bits[i + 1] << 1) | (bits[i + 2] << 2);
            sum += d;
            digits.push(d);
        }
        digits.push(sum & 7);
        for (let i = 0; i < COUNT; ++i) cells[i].style.backgroundColor = COLORS[digits[i]];
        tag.visible = true;
    }

    function forward(yawDeg, pitchDeg) {
        const a = yawDeg * Math.PI / 180, t = pitchDeg * Math.PI / 180;
        return [-Math.sin(a) * Math.cos(t), Math.cos(a) * Math.cos(t), -Math.sin(t)];
    }

    // Projection scale: screen widths per unit of lateral offset at unit depth.
    function measure(c, pose) {
        const f = forward(pose.yaw, pose.pitch), a = pose.yaw * Math.PI / 180;
        const right = [Math.cos(a), Math.sin(a)];
        function x(side) {
            return Game.WorldToScreenX(c[0] + 100 * f[0] + side * right[0], c[1] + 100 * f[1] + side * right[1], c[2] + 100 * f[2]);
        }
        // Reject a frame if the requested forward ray actually projects far above/below centre.
        const y = Game.WorldToScreenY(c[0] + 100*f[0], c[1] + 100*f[1], c[2] + 100*f[2]);
        if (Math.abs(y / Game.GetScreenHeight() - .5) > .08) return 0;
        const value = 2.5 * (x(20) - x(-20)) / Game.GetScreenWidth();
        return value > 0.05 && value < 0.95 ? value : 0;
    }

    const root = $.GetContextPanel(), BAR_WIDTH = 64, BAR_HEIGHT = 8;
    const bars = {};
    let lastAlive = null, dead = false;
    function setBars(ids) {
        for (const key in bars) {
            if (ids.indexOf(key) < 0) {
                bars[key].panel.DeleteAsync(0);
                delete bars[key];
            }
        }
        ids.forEach(function (key) {
            if (bars[key]) return;
            const panel = $.CreatePanel("Panel", $.GetContextPanel(), "");
            panel.visible = false;
            panel.style.width = BAR_WIDTH + "px";
            panel.style.height = BAR_HEIGHT + "px";
            panel.style.backgroundColor = "#16121eee";
            panel.style.border = "1px solid #16121e";
            const fill = $.CreatePanel("Panel", panel, "");
            fill.style.height = "100%";
            fill.style.backgroundColor = "#fa6152";
            bars[key] = { panel: panel, fill: fill };
        });
    }
    GameEvents.Subscribe("qr_bars", function (e) {
        if (eye) setBars(e.ids ? String(e.ids).split(",") : []);
    });
    function placeBars() {
        const w = Game.GetScreenWidth(), h = Game.GetScreenHeight();
        for (const key in bars) {
            const id = Number(key), bar = bars[key];
            const p = Entities.IsValidEntity(id) && Entities.IsAlive(id) && Entities.IsEnemy(id)
                && Entities.GetAbsOrigin(id);
            if (!p) { bar.panel.visible = false; continue; }
            // Overhead offsets include space for the top-down HUD. Keep the bar close to the model.
            const z = p[2] + Math.min(Entities.GetHealthBarOffset(id), Entities.IsHero(id) ? 155 : 110);
            const x = Game.WorldToScreenX(p[0], p[1], z), y = Game.WorldToScreenY(p[0], p[1], z);
            bar.panel.visible = x > 0 && y > h * .04 && x < w && y < h;
            if (!bar.panel.visible) continue;
            const left = x / root.actualuiscale_x - BAR_WIDTH / 2;
            const top = y / root.actualuiscale_y - BAR_HEIGHT;
            bar.panel.style.position = left + "px " + top + "px 0px";
            bar.fill.style.width = clamp(Entities.GetHealthPercent(id), 0, 100) + "%";
        }
    }

    // Every frame: stamp the pose the engine renders with now (set on the previous frame),
    // then aim the camera at the eye of the hidden hero for the next frame.
    function tick(id) {
        if (!eye || id !== loop) return;
        $.Schedule(0, function () { tick(id); });
        const unit = hero();
        const alive = Entities.IsValidEntity(unit) && Entities.IsAlive(unit);
        if (alive) {
            const origin = Entities.GetAbsOrigin(unit);
            lastAlive = origin && origin.slice();
            if (dead) applied = null; // Do not integrate the old elevation into the respawn.
        }
        dead = !alive;
        const p = lastAlive;
        if (!p) { tag.visible = false; applied = null; return; }
        const c = GameUI.GetCameraPosition();
        if (applied) {
            const value = measure(c, applied);
            if (value) focal = focal ? focal + (value - focal) * 0.1 : value;
            if (!value) tag.visible = false;
            else stamp({ seq: applied.seq, yaw: applied.yaw, pitch: applied.pitch, focal: focal });
        }
        placeBars();
        const f = forward(yaw, pitch);
        GameUI.SetCameraYaw(yaw);
        GameUI.SetCameraPitchMin(pitch);
        GameUI.SetCameraPitchMax(pitch);
        GameUI.SetCameraPositionFromLateralLookAtPosition(p[0] + f[0] * REACH, p[1] + f[1] * REACH);
        // Cancel the vertical component of the camera boom on the same frame as pitch.
        const previousZ = applied ? forward(applied.yaw, applied.pitch)[2] : f[2];
        const error = p[2] + EYE - c[2];
        // The first camera sample may still be from the tactical view (1200 units away).
        const correction = !applied ? 0 : Math.abs(error) < .15 ? 0 : clamp(error * .32, -12, 12);
        offset = applied ? clamp(offset + correction + REACH * (f[2] - previousZ), -512, 512)
            : EYE + REACH * f[2];
        GameUI.SetCameraLookAtPositionHeightOffset(offset);
        applied = { seq: seq, yaw: yaw, pitch: pitch };
        seq = (seq + 1) & 255;
    }

    GameEvents.Subscribe("qr_view", function (e) {
        const wasEye = eye;
        eye = e.eye === 1;
        yaw = e.yaw;
        pitch = typeof e.pitch === "number" ? e.pitch : 8;
        if (eye === wasEye) return;
        lastAlive = null;
        dead = false;
        const ui = DotaDefaultUIElement_t;
        [ui.DOTA_DEFAULT_UI_ACTION_PANEL, ui.DOTA_DEFAULT_UI_ACTION_MINIMAP, ui.DOTA_DEFAULT_UI_INVENTORY_PANEL,
            ui.DOTA_DEFAULT_UI_TOP_BAR, ui.DOTA_DEFAULT_UI_QUICK_STATS, ui.DOTA_DEFAULT_UI_INVENTORY_QUICKBUY,
            ui.DOTA_DEFAULT_UI_INVENTORY_GOLD, ui.DOTA_DEFAULT_UI_INVENTORY_SHOP, ui.DOTA_DEFAULT_UI_INVENTORY_COURIER,
            ui.DOTA_DEFAULT_UI_TOP_MENU_BUTTONS].forEach(function (part) {
            GameUI.SetDefaultUIEnabled(part, !eye);
        });
        GameUI.SetCameraYaw(yaw);
        GameUI.SetCameraTarget(-1);
        GameUI.SetCameraPitchMin(eye ? pitch : 60);
        GameUI.SetCameraPitchMax(eye ? pitch : 60);
        GameUI.SetCameraDistance(eye ? REACH : 1200);
        GameUI.SetCameraTerrainAdjustmentEnabled(!eye);
        GameUI.SetCameraLookAtPositionHeightOffset(0);
        offset = 0;
        applied = null;
        tag.visible = false;
        if (eye) tick(++loop);
        else { setBars([]); GameUI.MoveCameraToEntity(hero()); }
    });

    GameEvents.Subscribe("qr_focus", function () {
        if (!eye) GameUI.MoveCameraToEntity(hero());
    });

    GameEvents.Subscribe("qr_point", function (e) {
        const pos = [e.x * Game.GetScreenWidth(), e.y * Game.GetScreenHeight()];
        const onScreen = pos[0] >= 0 && pos[1] >= 0 && pos[0] < Game.GetScreenWidth() && pos[1] < Game.GetScreenHeight();
        const hit = onScreen ? GameUI.FindScreenEntities(pos).find(function (item) {
            return item.accurateCollision && Entities.IsEnemy(item.entityIndex) && Entities.IsAlive(item.entityIndex);
        }) : null;
        const orders = dotaunitorder_t;
        const point = GameUI.GetScreenWorldPosition(pos);
        if (!hit && !point) return;
        const order = {
            UnitIndex: hero(), OrderIssuer: PlayerOrderIssuer_t.DOTA_ORDER_ISSUER_PASSED_UNIT_ONLY,
            OrderType: hit ? orders.DOTA_UNIT_ORDER_ATTACK_TARGET : orders.DOTA_UNIT_ORDER_MOVE_TO_POSITION
        };
        if (hit) order.TargetIndex = hit.entityIndex;
        else order.Position = point;
        Game.PrepareUnitOrders(order);
    });
    $.Msg("QUEST_RANGE panorama ready");
})();
