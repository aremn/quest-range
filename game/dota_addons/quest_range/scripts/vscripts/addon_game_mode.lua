-- Local Workshop Tools only. No callbacks or commands in a public lobby.
local playerID = 0
local LEVEL = 8 -- camera pitch of the first-person view with the head held level
local EYE = 140 -- first-person camera height above the hero's origin, held by Panorama
local view, yaw, pitch, rapidUntil, readyAt, nextShot = false, 0, LEVEL, 0, 0, 0
local session, period, feedback, feedbackUntil = nil, 0, "Idle", 0
local swing, swingDone, swingRange, switching = -1, true, false, false
local archers = { [6] = true, [21] = true }
local atan2 = math.atan2 or math.atan

-- 1: bow in VR (Drow Ranger, Windranger). 2: blade in VR (any melee hero). 0: tactical only.
local function kind(hero)
    if not hero then return 0 end
    if not hero:IsRangedAttacker() then return 2 end
    return archers[hero:GetHeroID()] and 1 or 0
end

local function send(name, data)
    local player = PlayerResource:GetPlayer(playerID)
    if player then CustomGameEventManager:Send_ServerToPlayer(player, name, data) end
end

-- The headset owns the first-person camera direction: absolute Dota yaw and pitch.
local function camera()
    send("qr_view", { eye = view and 1 or 0, yaw = yaw, pitch = pitch })
end

-- In first person the headset draws the hands and the weapon. The hero model would only block the eye.
local function hide(hero, hidden)
    if not hero then return end
    if hidden then hero:AddNoDraw() else hero:RemoveNoDraw() end
end

-- The server owns both the swing gate and the time displayed in the headset.
local function lock(hero)
    if GameRules:IsGamePaused() then return "Paused" end
    if not hero or not hero:IsAlive() then return "Dead" end
    if hero:IsStunned() then return "Stunned" end
    if hero:IsDisarmed() then return "Disarmed" end
    if hero:IsChanneling() then return "Channeling" end
    return "Free"
end

-- QUEST_RANGE nonce eye rapid_s cooldown_s kind hero wait_ms period_ms lock result yaw
local function report(hero, now, result)
    if result then feedback, feedbackUntil = result, now + 0.35 end
    if not session then return end
    print(string.format("QUEST_RANGE %d %d %d %d %d %d %d %d %s %s %d", session, view and 1 or 0,
        math.max(0, math.ceil(rapidUntil-now)), math.max(0, math.ceil(readyAt-now)),
        kind(hero), hero and hero:GetHeroID() or 0,
        math.max(0, math.ceil(math.min(period, nextShot-now)*1000)), math.ceil(period*1000),
        lock(hero), now < feedbackUntil and feedback or "Idle", math.floor(yaw + 0.5) % 360))
end

local function ready(hero, now)
    if lock(hero) ~= "Free" then report(hero, now, "Idle"); return false end
    if now < nextShot then report(hero, now, "Early"); return false end
    return true
end

local function attack(hero, target, now, projectile)
    if projectile then
        period = now < rapidUntil and 0.18 or hero:GetSecondsPerAttack(false)
    else
        period = now < rapidUntil and 0.11 or 0.16
    end
    nextShot = now + period
    hero:FaceTowards(target:GetAbsOrigin())
    hero:StartGesture(ACT_DOTA_ATTACK)
    hero:PerformAttack(target, true, true, true, false, projectile, false, false)
    report(hero, now, "Attack")
end

-- Visible models are wider than their collision hulls and about this tall. The headset shows the
-- game as a flat image seen from the eye, so a blade point strikes the model it covers: the ray
-- from the eye through the point passes through the model's cylinder.
local function covers(unit, eye, d)
    local o = unit:GetAbsOrigin()
    local r = unit:GetHullRadius() * 2 + 12
    local top = unit:IsBuilding() and 320 or unit:IsHero() and 190 or 130
    local dd = d.x*d.x + d.y*d.y
    if dd < 1 then return false end
    local wx, wy = o.x - eye.x, o.y - eye.y
    local t = (wx*d.x + wy*d.y) / dd
    local cx, cy = wx - t*d.x, wy - t*d.y
    local gap = r*r - cx*cx - cy*cy
    if gap < 0 then return false end
    local h = math.sqrt(gap / dd)
    if t + h <= 0 then return false end
    local z1, z2 = eye.z + math.max(t - h, 0) * d.z, eye.z + (t + h) * d.z
    return math.max(z1, z2) >= o.z - 24 and math.min(z1, z2) <= o.z + top
end

-- The headset sends hilt and tip from its last frame and from this one, relative to the eye,
-- then how far the eye has moved from its place above the hero.
-- A strike counts once per swing, when the swept blade covers an enemy within attack range.
local function blade(hero, now, id, v)
    if id ~= swing then swing, swingDone, swingRange = id, false, false end
    if swingDone then return end
    local origin = hero:GetAbsOrigin()
    local eye = origin + Vector(v[13], v[14], EYE + v[15])
    local reach = hero:Script_GetAttackRange() + hero:GetHullRadius()
    -- Search past the reach, so a blade over a distant enemy says it is out of range.
    local units = FindUnitsInRadius(hero:GetTeamNumber(), origin, nil, reach + 1200,
        DOTA_UNIT_TARGET_TEAM_ENEMY, DOTA_UNIT_TARGET_HERO + DOTA_UNIT_TARGET_BASIC + DOTA_UNIT_TARGET_BUILDING,
        DOTA_UNIT_TARGET_FLAG_FOW_VISIBLE + DOTA_UNIT_TARGET_FLAG_NO_INVIS + DOTA_UNIT_TARGET_FLAG_NOT_ATTACK_IMMUNE,
        FIND_CLOSEST, false)
    local farHit = false
    for _, unit in ipairs(units) do
        if unit:IsAlive() and not unit:IsInvulnerable() then
            local inRange = (unit:GetAbsOrigin() - origin):Length2D() <= reach + unit:GetHullRadius()
            if inRange or not (farHit or swingRange) then
                for s = 0, 4 do
                    local k = s / 4
                    local hilt = Vector(v[1] + (v[7]-v[1])*k, v[2] + (v[8]-v[2])*k, v[3] + (v[9]-v[3])*k)
                    local tip = Vector(v[4] + (v[10]-v[4])*k, v[5] + (v[11]-v[5])*k, v[6] + (v[12]-v[6])*k)
                    for t = 0, 6 do
                        if covers(unit, eye, hilt + (tip - hilt) * (t / 6)) then
                            if inRange then
                                swingDone = true
                                if ready(hero, now) then attack(hero, unit, now, false) end
                                return
                            end
                            farHit = true
                            break
                        end
                    end
                    if farHit and not inRange then break end
                end
            end
        end
    end
    if farHit and not swingRange then
        swingRange = true
        report(hero, now, "Range")
    end
end

-- The headset switches heroes without the mouse. The new hero takes the old one's place, gold and experience.
local function pick(hero, name)
    if switching or hero:GetUnitName() == name then return end
    switching = true
    PrecacheUnitByNameAsync(name, function()
        switching = false
        if view then return end
        local old = PlayerResource:GetSelectedHeroEntity(playerID)
        if not old or old:GetUnitName() == name then return end
        local pos, fwd = old:GetAbsOrigin(), old:GetForwardVector()
        local new = PlayerResource:ReplaceHeroWith(playerID, name, old:GetGold(), old:GetCurrentXP())
        if not new then return end
        if (new:GetAbsOrigin() - pos):Length2D() > 32 and FindClearSpaceForUnit then
            FindClearSpaceForUnit(new, pos, true)
        end
        if new.SetForwardVector and fwd then new:SetForwardVector(fwd) end
        UTIL_Remove(old)
        local now = GameRules:GetGameTime()
        if kind(hero) == 1 then nextShot, period = now, 0 end
        send("qr_focus", {})
        report(new, now, "Idle")
    end, playerID)
end

-- Refresh visible targets on the 250 ms headset heartbeat. Restore native bars on exit.
local bars = {}
local function updateBars(hero)
    local visible, ids = {}, {}
    if view and hero then
        local units = FindUnitsInRadius(hero:GetTeamNumber(), hero:GetAbsOrigin(), nil, 1600,
            DOTA_UNIT_TARGET_TEAM_ENEMY, DOTA_UNIT_TARGET_HERO + DOTA_UNIT_TARGET_BASIC,
            DOTA_UNIT_TARGET_FLAG_FOW_VISIBLE + DOTA_UNIT_TARGET_FLAG_NO_INVIS, FIND_CLOSEST, false)
        for _, unit in ipairs(units) do
            if not unit:HasModifier("modifier_qr_bar") then
                unit:AddNewModifier(hero, nil, "modifier_qr_bar", {})
            end
            visible[unit] = true
            ids[#ids+1] = unit:entindex()
        end
        send("qr_bars", { ids = table.concat(ids, ",") })
    end
    for unit in pairs(bars) do
        if not visible[unit] and not unit:IsNull() then unit:RemoveModifierByName("modifier_qr_bar") end
    end
    bars = visible
end

local function input(_, action, ...)
    local args = { ... }
    local hero = PlayerResource:GetSelectedHeroEntity(playerID)
    local now = GameRules:GetGameTime()
    local x, y = tonumber(args[1]), tonumber(args[2])
    if action == "ping" and x then
        session = x
        if view then
            hide(hero, true)
            updateBars(hero)
        end
        return report(hero, now)
    end
    if not hero then return end
    -- From the map view only: replacing the hero resets the first-person camera.
    if action == "hero" and not view and args[1] and args[1]:match("^[a-z_]+$") then
        return pick(hero, "npc_dota_hero_" .. args[1])
    end
    if action == "view" and not switching and kind(hero) ~= 0 then
        view, pitch = not view, LEVEL
        -- Start the first-person view where the hero is facing. The tactical map keeps north up.
        local f = hero:GetForwardVector()
        yaw = view and math.floor(math.deg(atan2(-f.x, f.y)) + 0.5) % 360 or 0
        hide(hero, view)
        if view then
            hero:Stop()
            hero:AddNewModifier(hero, nil, "modifier_qr_manual", {})
        else
            hero:RemoveModifierByName("modifier_qr_manual")
            updateBars(hero)
        end
        camera()
        return report(hero, now, "Idle")
    end
    if action == "look" and view and x and y and y >= 0 and y <= 60 then
        yaw, pitch = x % 360, y
        camera()
        return
    end
    if action == "miss" and view and kind(hero) == 1 then
        if ready(hero, now) then report(hero, now, "Miss") end
        return
    end
    if action == "blade" and view and kind(hero) == 2 and x and #args == 16 then
        local v = {}
        for i = 2, 16 do
            v[i-1] = tonumber(args[i])
            if not v[i-1] or math.abs(v[i-1]) > 400 then return end
        end
        return blade(hero, now, x, v)
    end
    if not hero:IsAlive() or GameRules:IsGamePaused() then return end
    if action == "rapid" and view and now >= readyAt then
        rapidUntil, readyAt = now + 6, now + 30
        nextShot, period = now, 0
        report(hero, now, "Idle")
    elseif action == "move" and x and y and x*x+y*y <= 1.01 then
        local dir = RotatePosition(Vector(0,0,0), QAngle(0, yaw, 0), Vector(x,y,0))
        hero:MoveToPosition(hero:GetAbsOrigin() + dir * 160)
    elseif action == "stop" then
        hero:Stop()
    elseif action == "shot" and view and kind(hero) == 1 and x and y and y >= -60 and y <= 89 then
        -- An absolute direction. Panorama projects it through the camera of its current frame.
        if ready(hero, now) then send("qr_point", { yaw = x % 360, pitch = y, shot = 1 }) end
    elseif action == "click" and not view and x and y and x >= 0 and x <= 1 and y >= 0 and y <= 1 then
        send("qr_point", { x = x, y = y, shot = 0 })
    end
end

local function shoot(_, args)
    if args.PlayerID ~= playerID or not view or GameRules:IsGamePaused() then return end
    local hero = PlayerResource:GetSelectedHeroEntity(playerID)
    local now = GameRules:GetGameTime()
    if kind(hero) ~= 1 or not ready(hero, now) then return end
    local id = tonumber(args.target)
    if not id or id <= 0 or id ~= math.floor(id) then return report(hero, now, "Miss") end
    local target = EntIndexToHScript(id)
    if not target or not target.IsBaseNPC or not target:IsBaseNPC() or not target:IsAlive()
        or target:IsInvulnerable() or target:IsAttackImmune()
        or target:GetTeamNumber() == hero:GetTeamNumber() or not hero:CanEntityBeSeenByMyTeam(target)
        then return report(hero, now, "Miss") end
    local targetHull = target.GetHullRadius and target:GetHullRadius() or 0
    if (hero:GetAbsOrigin() - target:GetAbsOrigin()):Length2D() > hero:Script_GetAttackRange() + hero:GetHullRadius() + targetHull then
        return report(hero, now, "Range")
    end
    attack(hero, target, now, true)
end

function Activate()
    if not IsInToolsMode() then return end
    LinkLuaModifier("modifier_qr_manual", "vr_modifiers", LUA_MODIFIER_MOTION_NONE)
    LinkLuaModifier("modifier_qr_bar", "vr_modifiers", LUA_MODIFIER_MOTION_NONE)
    PlayerResource:SetCustomTeamAssignment(playerID, DOTA_TEAM_GOODGUYS)
    GameRules:SetCustomGameSetupTimeout(0)
    GameRules:SetHeroSelectionTime(120)
    GameRules:SetStrategyTime(0)
    GameRules:SetShowcaseTime(0)
    GameRules:SetPreGameTime(5)
    -- Picked without the mouse, so the player never leaves the headset.
    GameRules:GetGameModeEntity():SetCustomGameForceHero("npc_dota_hero_juggernaut")
    Convars:RegisterCommand("quest_range", input, "Quest Range local controller", 0)
    CustomGameEventManager:RegisterListener("qr_shoot", shoot)
    print("QUEST_RANGE loaded")
end
