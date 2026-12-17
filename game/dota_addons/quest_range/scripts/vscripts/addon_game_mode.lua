-- Local Workshop Tools only. No callbacks or commands in a public lobby.
local playerID = 0
local view, yaw, rapidUntil, readyAt, nextShot = false, 0, 0, 0, 0
local archers = { [6] = true, [21] = true }

local function archer(hero)
    return hero and archers[hero:GetHeroID()] and hero:IsRangedAttacker()
end

local function send(name, data)
    local player = PlayerResource:GetPlayer(playerID)
    if player then CustomGameEventManager:Send_ServerToPlayer(player, name, data) end
end

local function input(_, action, a, b)
    local hero = PlayerResource:GetSelectedHeroEntity(playerID)
    local now = GameRules:GetGameTime()
    if action == "ping" and tonumber(a) then
        print(string.format("QUEST_RANGE %d %d %d %d", tonumber(a), view and 1 or 0,
            math.max(0, math.ceil(rapidUntil-now)), math.max(0, math.ceil(readyAt-now))))
        return
    end
    if not hero then return end
    if action == "view" and archer(hero) then
        view, yaw = not view, 0
        send("qr_view", { eye = view and 1 or 0, yaw = yaw })
        return
    end
    if not hero:IsAlive() or GameRules:IsGamePaused() then return end
    local x, y = tonumber(a), tonumber(b)
    if action == "rapid" and view and now >= readyAt then
        rapidUntil, readyAt = now + 6, now + 30
        nextShot = now
    elseif action == "turn" and view and (x == 1 or x == -1) then
        yaw = (yaw - x * 30) % 360
        send("qr_view", { eye = 1, yaw = yaw })
    elseif action == "move" and x and y and x*x+y*y <= 1.01 then
        local dir = RotatePosition(Vector(0,0,0), QAngle(0, yaw, 0), Vector(x,y,0))
        hero:MoveToPosition(hero:GetAbsOrigin() + dir * 160)
    elseif action == "stop" then
        hero:Stop()
    elseif x and y and x >= 0 and x <= 1 and y >= 0 and y <= 1 then
        if (action == "shot" and view) or (action == "click" and not view) then
            send("qr_point", { x = x, y = y, shot = view and 1 or 0 })
        end
    end
end

local function shoot(_, args)
    if args.PlayerID ~= playerID or not view or GameRules:IsGamePaused() then return end
    local hero = PlayerResource:GetSelectedHeroEntity(playerID)
    local now = GameRules:GetGameTime()
    if not archer(hero) or not hero:IsAlive() or hero:IsStunned() or hero:IsDisarmed()
        or hero:IsChanneling() or now < nextShot then return end
    local id = tonumber(args.target)
    if not id or id <= 0 or id ~= math.floor(id) then return end
    local target = EntIndexToHScript(id)
    if not target or not target.IsBaseNPC or not target:IsBaseNPC() or not target:IsAlive()
        or target:IsInvulnerable() or target:IsAttackImmune()
        or target:GetTeamNumber() == hero:GetTeamNumber() or not hero:CanEntityBeSeenByMyTeam(target)
        or (hero:GetAbsOrigin() - target:GetAbsOrigin()):Length2D() > hero:Script_GetAttackRange() then return end
    nextShot = now + (now < rapidUntil and 0.18 or hero:GetSecondsPerAttack(false))
    hero:FaceTowards(target:GetAbsOrigin())
    hero:PerformAttack(target, true, true, true, false, true, false, false)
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
