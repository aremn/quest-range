local tools, cmd, shoot, event, time, hits, printed = false, nil, nil, nil, 1, 0, nil
local function noop() end
local function yes() return true end
local function no() return false end
local function near(a, b) return math.abs(a - b) < 0.01 end
function IsInToolsMode() return tools end

local V = {}
V.__index = V
function Vector(x, y, z) return setmetatable({ x = x or 0, y = y or 0, z = z or 0 }, V) end
V.__add = function(a, b) return Vector(a.x + b.x, a.y + b.y, a.z + b.z) end
V.__sub = function(a, b) return Vector(a.x - b.x, a.y - b.y, a.z - b.z) end
V.__mul = function(a, k) return Vector(a.x * k, a.y * k, a.z * k) end
function V:Length2D() return math.sqrt(self.x * self.x + self.y * self.y) end
function QAngle(p, y, r) return { p, y, r } end
function RotatePosition(_, angle, v)
    local a = math.rad(angle[2])
    return Vector(v.x * math.cos(a) - v.y * math.sin(a), v.x * math.sin(a) + v.y * math.cos(a), v.z)
end
DOTA_UNIT_TARGET_TEAM_ENEMY, DOTA_UNIT_TARGET_HERO, DOTA_UNIT_TARGET_BASIC, DOTA_UNIT_TARGET_BUILDING = 2, 1, 18, 4
DOTA_UNIT_TARGET_FLAG_FOW_VISIBLE, DOTA_UNIT_TARGET_FLAG_NO_INVIS, DOTA_UNIT_TARGET_FLAG_NOT_ATTACK_IMMUNE = 128, 262144, 32
FIND_CLOSEST, ACT_DOTA_ATTACK = 1, 1503
function print(line) printed = line end

GameRules = { SetCustomGameSetupTimeout=noop, SetHeroSelectionTime=noop, SetPreGameTime=noop,
    SetStrategyTime=noop, SetShowcaseTime=noop,
    GetGameTime=function() return time end, IsGamePaused=function() return false end }
Convars = { RegisterCommand=function(_, name, fn) assert(name == "quest_range"); cmd = fn end }
CustomGameEventManager = {
    RegisterListener=function(_, name, fn) assert(name == "qr_shoot"); shoot = fn end,
    Send_ServerToPlayer=function(_, _, name, data) event = {name, data} end
}

local id, distance, ranged, disarmed, forward = 6, 200, true, false, Vector(1, 0, 0)
local struck, projectile, moved, reach, gestures
local hero = {
    GetHeroID=function() return id end, IsRangedAttacker=function() return ranged end, IsAlive=yes,
    IsStunned=no, IsDisarmed=function() return disarmed end, IsChanneling=no, GetTeamNumber=function() return 2 end,
    CanEntityBeSeenByMyTeam=yes, GetAbsOrigin=function() return Vector(0, 0, 0) end,
    GetForwardVector=function() return forward end, Stop=noop,
    Script_GetAttackRange=function() return ranged and 600 or 150 end, GetSecondsPerAttack=function() return 1.5 end,
    FaceTowards=noop, StartGesture=function(_, act) gestures = act end,
    MoveToPosition=function(_, p) moved = p end,
    PerformAttack=function(_, target, _, _, _, _, useProjectile) hits = hits+1; struck = target; projectile = useProjectile end
}
PlayerResource = { SetCustomTeamAssignment=noop, GetSelectedHeroEntity=function() return hero end, GetPlayer=yes }
local archerTarget = { IsBaseNPC=yes, IsAlive=yes, IsInvulnerable=no, IsAttackImmune=no,
    GetTeamNumber=function() return 3 end, GetAbsOrigin=function() return Vector(0, distance, 0) end }
function EntIndexToHScript(i)
    assert(i == 99)
    return archerTarget
end
local function unit(x, y, invulnerable)
    return { IsAlive=yes, IsInvulnerable=function() return invulnerable end,
        GetAbsOrigin=function() return Vector(x, y, 0) end }
end
local ahead, behind = unit(0, 120), unit(-100, -50)
local enemies = { ahead, behind }
function FindUnitsInRadius(team, origin, _, radius)
    assert(team == 2 and origin.x == 0)
    reach = radius
    return enemies
end

dofile("game/dota_addons/quest_range/scripts/vscripts/addon_game_mode.lua")
Activate()
assert(not cmd and not shoot)
tools=true
Activate()
cmd(nil,"click","0.15","0.85")
assert(event[1] == "qr_point" and event[2].shot == 0)
id=1
cmd(nil,"view")
assert(event[1] == "qr_point")
cmd(nil,"ping","5")
assert(printed == "QUEST_RANGE 5 0 0 0 0 1 0 0 Free Idle", printed)
id=21
cmd(nil,"view")
-- Facing east: the first-person view starts at yaw 270.
assert(event[1] == "qr_view" and event[2].eye == 1 and event[2].yaw == 270 and event[2].pitch == 8)
cmd(nil,"ping","6")
assert(printed == "QUEST_RANGE 6 1 0 0 1 21 0 0 Free Idle", printed)
cmd(nil,"miss")
assert(printed:match("Free Miss$"), printed)
cmd(nil,"shot","0.3","0.2")
assert(event[2].shot == 1)
local shot = { PlayerID=0, target=99 }
shoot(nil, { PlayerID=1, target=99 })
distance=700
shoot(nil, shot)
assert(printed:match("Free Range$"), printed)
shoot(nil,{PlayerID=0,target=-1})
assert(printed:match("Free Miss$"), printed)
assert(hits == 0)
distance=200
shoot(nil, shot)
assert(printed:match("1500 1500 Free Attack$"), printed)
shoot(nil, shot)
assert(printed:match("1500 1500 Free Early$"), printed)
assert(hits == 1 and projectile == true)
cmd(nil, "rapid")
shoot(nil, shot)
time=1.2
shoot(nil, shot)
assert(hits == 3)
time=8
cmd(nil, "rapid")
shoot(nil, shot)
time=8.3
shoot(nil, shot)
assert(hits == 4)
cmd(nil, "swing")
assert(hits == 4)

-- Head look turns the camera and the walking direction.
cmd(nil, "look", "30", "20")
assert(event[2].yaw == 300 and event[2].pitch == 20)
cmd(nil, "look", "200", "20")
cmd(nil, "look", "10", "70")
assert(event[2].yaw == 300)
cmd(nil, "move", "0", "1")
assert(near(moved.x, 160 * math.sin(math.rad(60))) and near(moved.y, 80), moved.x .. " " .. moved.y)
cmd(nil, "fold")
cmd(nil, "look", "0", "8")
assert(event[2].yaw == 300 and event[2].pitch == 8)
cmd(nil, "turn", "1")
assert(event[2].yaw == 270)
cmd(nil,"view")
assert(event[2].eye == 0 and event[2].yaw == 0)
time=11
shoot(nil,shot)
assert(hits == 4)
cmd(nil, "look", "30", "20")
assert(event[2].eye == 0)

-- Melee heroes strike the enemy in front with a swing.
id, ranged, forward, time = 8, false, Vector(0, 1, 0), 20
cmd(nil, "swing")
assert(hits == 4)
cmd(nil, "view")
assert(event[2].eye == 1 and event[2].yaw == 0)
cmd(nil,"ping","7")
assert(printed == "QUEST_RANGE 7 1 0 11 2 8 0 1500 Free Idle", printed)
shoot(nil, shot)
assert(hits == 4)
cmd(nil, "swing")
assert(hits == 5 and struck == ahead and projectile == false and gestures == ACT_DOTA_ATTACK and reach == 270)
assert(printed:match("1500 1500 Free Attack$"), printed)
time=20.5
cmd(nil, "swing")
assert(printed:match("1000 1500 Free Early$"), printed)
assert(hits == 5)
time=22
cmd(nil, "look", "180", "8")
cmd(nil, "swing")
assert(hits == 6 and struck == behind)
time=24
cmd(nil, "look", "-90", "8")
cmd(nil, "swing")
assert(hits == 6)
cmd(nil, "look", "0", "8")
enemies = { unit(0, 120, true) }
cmd(nil, "swing")
assert(printed:match("Free Miss$"), printed)
assert(hits == 6)
enemies = { ahead }
disarmed = true
cmd(nil, "swing")
assert(printed:match("Disarmed Idle$"), printed)
assert(hits == 6)
disarmed, time = false, 40
cmd(nil, "rapid")
cmd(nil, "swing")
assert(printed:match("250 250 Free Attack$"), printed)
time=40.3
cmd(nil, "swing")
assert(hits == 8)
time=40.4
cmd(nil, "swing")
assert(hits == 8)
io.write("PASS Tools gate, hero gate, ping, aim, range, owner, cooldown, rapid, head look, fold, turn, move, melee swing, view exit\n")
