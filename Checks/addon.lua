local tools, cmd, shoot, event, time, hits = false, nil, nil, nil, 1, 0
local function noop() end
function IsInToolsMode() return tools end
GameRules = { SetCustomGameSetupTimeout=noop, SetHeroSelectionTime=noop, SetPreGameTime=noop,
    SetStrategyTime=noop, SetShowcaseTime=noop,
    GetGameTime=function() return time end, IsGamePaused=function() return false end }
Convars = { RegisterCommand=function(_, name, fn) assert(name == "quest_range"); cmd = fn end }
CustomGameEventManager = {
    RegisterListener=function(_, name, fn) assert(name == "qr_shoot"); shoot = fn end,
    Send_ServerToPlayer=function(_, _, name, data) event = {name, data} end
}
local function yes() return true end
local function no() return false end
local id, distance = 6, 200
local pos = setmetatable({}, {__sub=function() return { Length2D=function() return distance end } end})
local hero = {
    GetHeroID=function() return id end, IsRangedAttacker=yes, IsAlive=yes,
    IsStunned=no, IsDisarmed=no, IsChanneling=no, GetTeamNumber=function() return 2 end,
    CanEntityBeSeenByMyTeam=yes, GetAbsOrigin=function() return pos end,
    Script_GetAttackRange=function() return 600 end, GetSecondsPerAttack=function() return 1.5 end,
    FaceTowards=noop, PerformAttack=function() hits = hits+1 end
}
PlayerResource = { SetCustomTeamAssignment=noop, GetSelectedHeroEntity=function() return hero end, GetPlayer=yes }
function EntIndexToHScript(i)
    assert(i == 99)
    return { IsBaseNPC=yes, IsAlive=yes, IsInvulnerable=no, IsAttackImmune=no,
        GetTeamNumber=function() return 3 end, GetAbsOrigin=function() return pos end }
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
id=21
cmd(nil,"view")
assert(event[1] == "qr_view" and event[2].eye == 1)
cmd(nil,"shot","0.3","0.2")
assert(event[2].shot == 1)
local shot = { PlayerID=0, target=99 }
shoot(nil, { PlayerID=1, target=99 })
distance=700
shoot(nil, shot)
assert(hits == 0)
distance=200
shoot(nil, shot)
shoot(nil, shot)
assert(hits == 1)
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
cmd(nil,"view")
time=11
shoot(nil,shot)
assert(hits == 4)
print("PASS Tools gate, hero gate, aim, range, owner, cooldown, rapid, view exit")
