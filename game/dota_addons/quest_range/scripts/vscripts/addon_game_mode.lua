-- Local Workshop Tools only. No callbacks or commands in a public lobby.
local playerID = 0
local LEVEL = 8 -- camera pitch of the first-person view with the head held level
local view, yaw, look, pitch, rapidUntil, readyAt, nextShot = false, 0, 0, LEVEL, 0, 0, 0
local session, period, feedback, feedbackUntil = nil, 0, "Idle", 0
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

-- The first-person camera looks along yaw (body, snap turns) plus look (head).
local function camera()
    send("qr_view", { eye = view and 1 or 0, yaw = (yaw + look) % 360, pitch = pitch })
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

local function report(hero, now, result)
    if result then feedback, feedbackUntil = result, now + 0.35 end
    if not session then return end
    print(string.format("QUEST_RANGE %d %d %d %d %d %d %d %d %s %s", session, view and 1 or 0,
        math.max(0, math.ceil(rapidUntil-now)), math.max(0, math.ceil(readyAt-now)),
        kind(hero), hero and hero:GetHeroID() or 0,
        math.max(0, math.ceil(math.min(period, nextShot-now)*1000)), math.ceil(period*1000),
        lock(hero), now < feedbackUntil and feedback or "Idle"))
end

local function ready(hero, now)
    if lock(hero) ~= "Free" then report(hero, now, "Idle"); return false end
    if now < nextShot then report(hero, now, "Early"); return false end
    return true
end

local function attack(hero, target, now, projectile)
    period = now < rapidUntil and (projectile and 0.18 or 0.25) or hero:GetSecondsPerAttack(false)
    nextShot = now + period
    hero:FaceTowards(target:GetAbsOrigin())
    hero:StartGesture(ACT_DOTA_ATTACK)
    hero:PerformAttack(target, true, true, true, false, projectile, false, false)
    report(hero, now, "Attack")
end

-- A swing hits the enemy closest to the centre of the view within attack reach.
local function strike(hero, now)
    local origin = hero:GetAbsOrigin()
    local a = math.rad(yaw + look)
    local fx, fy = -math.sin(a), math.cos(a)
    local units = FindUnitsInRadius(hero:GetTeamNumber(), origin, nil, hero:Script_GetAttackRange() + 120,
        DOTA_UNIT_TARGET_TEAM_ENEMY, DOTA_UNIT_TARGET_HERO + DOTA_UNIT_TARGET_BASIC + DOTA_UNIT_TARGET_BUILDING,
        DOTA_UNIT_TARGET_FLAG_FOW_VISIBLE + DOTA_UNIT_TARGET_FLAG_NO_INVIS + DOTA_UNIT_TARGET_FLAG_NOT_ATTACK_IMMUNE,
        FIND_CLOSEST, false)
    local best, score = nil, 0.34 -- within about 70 degrees of the view direction
    for _, unit in ipairs(units) do
        local d = unit:GetAbsOrigin() - origin
        local length = d:Length2D()
        local s = length < 1 and 1 or (d.x * fx + d.y * fy) / length
        if s > score and unit:IsAlive() and not unit:IsInvulnerable() then best, score = unit, s end
    end
    if not best then return report(hero, now, "Miss") end
    attack(hero, best, now, false)
end

local function input(_, action, a, b)
    local hero = PlayerResource:GetSelectedHeroEntity(playerID)
    local now = GameRules:GetGameTime()
    if action == "ping" and tonumber(a) then
        session = tonumber(a)
        return report(hero, now)
    end
    if not hero then return end
    local x, y = tonumber(a), tonumber(b)
    if action == "view" and kind(hero) ~= 0 then
        view, yaw, look, pitch = not view, 0, 0, LEVEL
        if view then
            -- Start the first-person view where the hero is facing.
            local f = hero:GetForwardVector()
            yaw = math.floor(math.deg(atan2(-f.x, f.y)) + 0.5) % 360
        end
        camera()
        return report(hero, now, "Idle")
    end
    if action == "look" and view and x and y and x >= -180 and x <= 180 and y >= 0 and y <= 60 then
        look, pitch = x, y
        camera()
        return
    end
    if action == "fold" and view then
        -- The client recentred on the current head direction. The camera stays put.
        yaw, look = (yaw + look) % 360, 0
        return
    end
    if action == "miss" and view and kind(hero) == 1 then
        if ready(hero, now) then report(hero, now, "Miss") end
        return
    end
    if action == "swing" and view and kind(hero) == 2 then
        if ready(hero, now) then strike(hero, now) end
        return
    end
    if not hero:IsAlive() or GameRules:IsGamePaused() then return end
    if action == "rapid" and view and now >= readyAt then
        rapidUntil, readyAt = now + 6, now + 30
        nextShot, period = now, 0
        report(hero, now, "Idle")
    elseif action == "turn" and view and (x == 1 or x == -1) then
        yaw = (yaw - x * 30) % 360
        camera()
    elseif action == "move" and x and y and x*x+y*y <= 1.01 then
        local dir = RotatePosition(Vector(0,0,0), QAngle(0, yaw + look, 0), Vector(x,y,0))
        hero:MoveToPosition(hero:GetAbsOrigin() + dir * 160)
    elseif action == "stop" then
        hero:Stop()
    elseif x and y and x >= 0 and x <= 1 and y >= 0 and y <= 1 then
        if (action == "shot" and view and kind(hero) == 1 and ready(hero, now)) or (action == "click" and not view) then
            send("qr_point", { x = x, y = y, shot = view and 1 or 0 })
        end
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
    if (hero:GetAbsOrigin() - target:GetAbsOrigin()):Length2D() > hero:Script_GetAttackRange() then
        return report(hero, now, "Range")
    end
    attack(hero, target, now, true)
end

function Activate()
    if not IsInToolsMode() then return end
    PlayerResource:SetCustomTeamAssignment(playerID, DOTA_TEAM_GOODGUYS)
    GameRules:SetCustomGameSetupTimeout(0)
    GameRules:SetHeroSelectionTime(120)
    GameRules:SetStrategyTime(0)
    GameRules:SetShowcaseTime(0)
    GameRules:SetPreGameTime(5)
    Convars:RegisterCommand("quest_range", input, "Quest Range local controller", 0)
    CustomGameEventManager:RegisterListener("qr_shoot", shoot)
    print("QUEST_RANGE loaded")
end
