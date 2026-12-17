(function () {
    "use strict";
    function hero() { return Players.GetPlayerHeroEntityIndex(Players.GetLocalPlayer()); }

    let eye = false;
    let loop = 0;
    // Target angles from the headset and the smoothed angles of the camera.
    let yaw = 0, pitch = 8, viewYaw = 0, viewPitch = 8;
    function turn(from, to) { return ((to - from) % 360 + 540) % 360 - 180; }

    function follow(id) {
        if (!eye || id !== loop) return;
        // Lua forwards head angles at the server tick rate. Ease between them.
        viewYaw = (viewYaw + turn(viewYaw, yaw) * 0.6 + 360) % 360;
        viewPitch += (pitch - viewPitch) * 0.6;
        GameUI.SetCameraYaw(viewYaw);
        GameUI.SetCameraPitchMin(viewPitch);
        GameUI.SetCameraPitchMax(viewPitch);
        const p = Entities.GetAbsOrigin(hero());
        if (p) {
            // Put the look-at point ahead so that the camera clears the model.
            const a = viewYaw * Math.PI / 180;
            GameUI.SetCameraPositionFromLateralLookAtPosition(p[0] - Math.sin(a) * 145, p[1] + Math.cos(a) * 145);
            // Source smooths terrain height independently of hero elevation.
            const error = p[2] + 92 - GameUI.GetCameraPosition()[2];
            const offset = GameUI.GetCameraLookAtPositionHeightOffset();
            GameUI.SetCameraLookAtPositionHeightOffset(Math.max(-256, Math.min(256, offset + error * 0.35)));
        }
        $.Schedule(1 / 90, function () { follow(id); });
    }

    GameEvents.Subscribe("qr_view", function (e) {
        const wasEye = eye;
        eye = e.eye === 1;
        yaw = e.yaw;
        pitch = typeof e.pitch === "number" ? e.pitch : 8;
        if (eye === wasEye) return;
        viewYaw = yaw;
        viewPitch = pitch;
        GameUI.SetCameraYaw(yaw);
        GameUI.SetCameraTarget(-1);
        GameUI.SetCameraPitchMin(eye ? pitch : 60);
        GameUI.SetCameraPitchMax(eye ? pitch : 60);
        GameUI.SetCameraDistance(eye ? 110 : 1200);
        GameUI.SetCameraTerrainAdjustmentEnabled(!eye);
        GameUI.SetCameraLookAtPositionHeightOffset(0);
        if (eye) follow(++loop);
        else GameUI.MoveCameraToEntity(hero());
    });

    GameEvents.Subscribe("qr_point", function (e) {
        const pos = [e.x * Game.GetScreenWidth(), e.y * Game.GetScreenHeight()];
        const hit = GameUI.FindScreenEntities(pos).find(function (item) {
            return item.accurateCollision && Entities.IsEnemy(item.entityIndex) && Entities.IsAlive(item.entityIndex);
        });
        if (e.shot === 1) {
            if (hit) GameEvents.SendCustomGameEventToServer("qr_shoot", { target: hit.entityIndex });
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
