(function () {
    "use strict";
    function hero() { return Players.GetPlayerHeroEntityIndex(Players.GetLocalPlayer()); }

    let eye = false;
    let loop = 0;
    // Target angles from the headset and the smoothed angles of the camera.
    let yaw = 0, pitch = 8, viewYaw = 0, viewPitch = 8;
    function turn(from, to) { return ((to - from) % 360 + 540) % 360 - 180; }

    // Visible only in the captured game window. Both ends use viewport fractions.
    const tag = $.GetContextPanel().FindChildTraverse("StereoTag");
    const cells = [];
    for (let i = 0; i < 18; ++i) {
        const cell = $.CreatePanel("Panel", tag, "");
        cell.style.width = "5.556%";
        cell.style.height = "100%";
        cell.style.position = (i * 100 / 18) + "% 0px 0px";
        cells.push(cell);
    }
    function stamp(right, value) {
        cells[0].style.backgroundColor = right ? "#ff00ff" : "#00ffff";
        for (let i = 0; i < 16; ++i)
            cells[i + 1].style.backgroundColor = value & (1 << i) ? "#ffff00" : "#0000ff";
        cells[17].style.backgroundColor = "#00ff00";
        tag.visible = true;
    }

    let seq = 0, pair = null;
    function follow(id) {
        if (!eye || id !== loop) return;
        tag.visible = false;
        // Freeze the entire pose for two exposures, including terrain compensation.
        if (!pair) {
            const p = Entities.GetAbsOrigin(hero());
            if (!p) { $.Schedule(1 / 72, function () { follow(id); }); return; }
            // Measure projection before the camera setters reset terrain height.
            const prev = GameUI.GetCameraPosition();
            const v = viewYaw * Math.PI / 180, tilt = viewPitch * Math.PI / 180;
            function screenX(side) {
                return Game.WorldToScreenX(prev[0] - 100 * Math.cos(tilt) * Math.sin(v) + side * Math.cos(v),
                    prev[1] + 100 * Math.cos(tilt) * Math.cos(v) + side * Math.sin(v), prev[2] - 100 * Math.sin(tilt));
            }
            const focal = Math.round(320 * (screenX(20) - screenX(-20)) / Game.GetScreenWidth());
            const changed = Math.abs(turn(viewYaw, yaw)) > 0.05 || Math.abs(pitch - viewPitch) > 0.05;
            viewYaw = (viewYaw + turn(viewYaw, yaw) * 0.6 + 360) % 360;
            viewPitch += (pitch - viewPitch) * 0.6;
            GameUI.SetCameraYaw(viewYaw);
            GameUI.SetCameraPitchMin(viewPitch);
            GameUI.SetCameraPitchMax(viewPitch);
            const a = viewYaw * Math.PI / 180, t = viewPitch * Math.PI / 180;
            const dx = Math.cos(a), dy = Math.sin(a);
            const ahead = 110 * Math.cos(t) + 46;
            const error = p[2] + 120 - prev[2];
            const offset = GameUI.GetCameraLookAtPositionHeightOffset();
            GameUI.SetCameraLookAtPositionHeightOffset(Math.max(-256, Math.min(256, offset + error * 0.35)));
            pair = { dx: dx, dy: dy, x: p[0] - dy * ahead, y: p[1] + dx * ahead, right: false };
            seq = (seq + 1) & 255;
            pair.value = focal > 0 && focal < 256 ? seq | (focal << 8) : 0;
            // Source calculates the camera origin using the previous frame's angles.
            if (changed) { $.Schedule(0, function () { follow(id); }); return; }
        }
        $.Schedule(1 / 72, function () { follow(id); });
        const q = pair;
        const shift = q.right ? 1.8 : -1.8;
        GameUI.SetCameraPositionFromLateralLookAtPosition(q.x + shift * q.dx, q.y + shift * q.dy);
        const c = GameUI.GetCameraPosition();
        if (!q.right) {
            q.left = c;
            if (q.value) stamp(false, q.value);
            q.right = true;
        } else {
            if (q.value && Math.abs(c[0] - q.left[0] - 3.6 * q.dx) < 0.3 &&
                Math.abs(c[1] - q.left[1] - 3.6 * q.dy) < 0.3 &&
                Math.abs(c[2] - q.left[2]) < 0.3) stamp(true, q.value);
            pair = null;
        }
    }

    GameEvents.Subscribe("qr_view", function (e) {
        const wasEye = eye;
        eye = e.eye === 1;
        yaw = e.yaw;
        pitch = typeof e.pitch === "number" ? e.pitch : 8;
        if (eye === wasEye) return;
        const ui = DotaDefaultUIElement_t;
        [ui.DOTA_DEFAULT_UI_ACTION_PANEL, ui.DOTA_DEFAULT_UI_ACTION_MINIMAP, ui.DOTA_DEFAULT_UI_INVENTORY_PANEL,
            ui.DOTA_DEFAULT_UI_TOP_BAR, ui.DOTA_DEFAULT_UI_QUICK_STATS, ui.DOTA_DEFAULT_UI_INVENTORY_QUICKBUY,
            ui.DOTA_DEFAULT_UI_INVENTORY_GOLD].forEach(function (part) {
            GameUI.SetDefaultUIEnabled(part, !eye);
        });
        viewYaw = yaw;
        viewPitch = pitch;
        GameUI.SetCameraYaw(yaw);
        GameUI.SetCameraTarget(-1);
        GameUI.SetCameraPitchMin(eye ? pitch : 60);
        GameUI.SetCameraPitchMax(eye ? pitch : 60);
        GameUI.SetCameraDistance(eye ? 110 : 1200);
        GameUI.SetCameraTerrainAdjustmentEnabled(!eye);
        GameUI.SetCameraLookAtPositionHeightOffset(0);
        pair = null;
        tag.visible = false;
        if (eye) follow(++loop);
        else GameUI.MoveCameraToEntity(hero());
    });

    GameEvents.Subscribe("qr_point", function (e) {
        const pos = [e.x * Game.GetScreenWidth(), e.y * Game.GetScreenHeight()];
        const hit = GameUI.FindScreenEntities(pos).find(function (item) {
            return item.accurateCollision && Entities.IsEnemy(item.entityIndex) && Entities.IsAlive(item.entityIndex);
        });
        if (e.shot === 1) {
            GameEvents.SendCustomGameEventToServer("qr_shoot", { target: hit ? hit.entityIndex : -1 });
            return;
        }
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
