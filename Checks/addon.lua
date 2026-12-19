local tools, cmd, event, time, hits, printed, forced = false, nil, nil, 1, 0, nil, nil
local function noop() end
function class(t) return t end
function LinkLuaModifier(_, file) dofile("game/dota_addons/quest_range/scripts/vscripts/" .. file .. ".lua") end
MODIFIER_PROPERTY_DISABLE_AUTOATTACK, MODIFIER_STATE_NO_HEALTH_BAR = 144, 23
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

local think, unitsThink
GameRules = { SetCustomGameSetupTimeout=noop, SetHeroSelectionTime=noop, SetPreGameTime=noop,
    SetStrategyTime=noop, SetShowcaseTime=noop,
    GetGameTime=function() return time end, IsGamePaused=function() return false end,
    GetGameModeEntity=function() return { SetContextThink=function(_, name, fn) if name == "QuestRangeUnits" then unitsThink=fn else think=fn end end, SetCustomGameForceHero=function(_, name) forced = name end } end }
Convars = { RegisterCommand=function(_, name, fn) assert(name == "quest_range"); cmd = fn end }
CustomGameEventManager = {
    Send_ServerToPlayer=function(_, _, name, data) event = {name, data} end
}

local id, ranged, disarmed, forward, hidden = 6, true, false, Vector(1, 0, 0), false
local struck, projectile, moved, reach, gestures
local hero = {
    GetHeroID=function() return id end, IsRangedAttacker=function() return ranged end, IsAlive=yes, IsNull=no,
    IsStunned=no, IsDisarmed=function() return disarmed end, IsChanneling=no, GetTeamNumber=function() return 2 end,
    CanEntityBeSeenByMyTeam=yes, GetAbsOrigin=function() return Vector(0, 0, 0) end, GetHullRadius=function() return 24 end,
    GetForwardVector=function() return forward end, Stop=noop,
    AddNoDraw=function() hidden = true end, RemoveNoDraw=function() hidden = false end,
    Script_GetAttackRange=function() return ranged and 600 or 150 end, GetSecondsPerAttack=function() return 1.5 end,
    FaceTowards=noop, StartGesture=function(_, act) gestures = act end,
    MoveToPosition=function(_, p) moved = p end,
    PerformAttack=function(_, target, _, _, _, _, useProjectile) hits = hits+1; struck = target; projectile = useProjectile end
}
local selected = hero
local hurt
function ListenToGameEvent(name, handler) assert(name == "entity_hurt"); hurt = handler end
function hero:entindex() return 52 end
function EntIndexToHScript(id)
    if id == 52 then return hero end
    if id == 77 then return { GetTeamNumber=function() return 3 end } end
end
local function addModifier(self, _, _, name) self.mod = name end
local function removeModifier(self, name) assert(self.mod == name); self.mod = nil end
hero.AddNewModifier, hero.RemoveModifierByName = addModifier, removeModifier
PlayerResource = { SetCustomTeamAssignment=noop, GetSelectedHeroEntity=function() return selected end, GetPlayer=yes }
local function unit(x, y, invulnerable)
    return { IsAlive=yes, IsNull=no, IsInvulnerable=function() return invulnerable end, IsBuilding=no, IsHero=no,
        GetHealth=function() return 300 end, GetMaxHealth=function() return 400 end,
        GetHullRadius=function() return 16 end, GetAbsOrigin=function() return Vector(x, y, 0) end }
end
local ahead, far = unit(0, 120), unit(0, 600)
ahead.AddNewModifier, ahead.RemoveModifierByName = addModifier, removeModifier
ahead.IsNull, ahead.entindex = no, function() return 77 end
function ahead:HasModifier(name) return self.mod == name end
local enemies = { ahead }
function FindUnitsInRadius(team, origin, _, radius)
    assert(team == 2 and origin.x == 0)
    reach = radius
    return enemies
end
-- Blade points relative to the eye, 140 units above the hero: hilt and tip of the last frame, then this one.
local lean = { 0, 0, 0 } -- how far the headset moved the eye
local function blade(swing, ...)
    local args = { ... }
    for _, v in ipairs(lean) do args[#args+1] = v end
    for i, v in ipairs(args) do args[i] = tostring(v) end
    cmd(nil, "blade", tostring(swing), unpack(args))
end
local function across(swing, tipZ)
    blade(swing, 40, 30, -40, 90, 100, tipZ, -40, 30, -40, -90, 100, tipZ)
end

dofile("game/dota_addons/quest_range/scripts/vscripts/addon_game_mode.lua")
Activate()
assert(not cmd)
tools=true
Activate()
assert(forced == "npc_dota_hero_juggernaut", "hero picked without the mouse")
cmd(nil,"click","0.15","0.85")
assert(event[1] == "qr_point" and event[2].x == .15)
id=1
cmd(nil,"view")
assert(event[1] == "qr_point" and not hidden)
cmd(nil,"ping","5")
assert(printed == "QUEST_RANGE 5 0 0 0 0 1 0 0 Free Idle 0", printed)
id=21
cmd(nil,"view")
-- Facing east: the first-person view starts at yaw 270, with the hero model hidden from the eye.
assert(event[1] == "qr_view" and event[2].eye == 1 and event[2].yaw == 270 and event[2].pitch == 8 and hidden)
hidden = false
cmd(nil,"ping","6")
assert(printed == "QUEST_RANGE 6 1 0 0 1 21 0 0 Free Idle 270", printed)
assert(hidden, "ping hides the hero again")
assert(hero.mod == "modifier_qr_manual" and modifier_qr_manual:GetDisableAutoAttack() == 1)
assert(ahead.mod == "modifier_qr_bar" and modifier_qr_bar:CheckState()[MODIFIER_STATE_NO_HEALTH_BAR])
assert(event[1] == "qr_bars" and event[2].ids == "77")
cmd(nil,"click","0.15","0.85")
assert(event[1] == "qr_bars")
local function shot()
    cmd(nil, "shot", "12.00", "0.00", "-20.00", "0.00", "87.50", "0.00")
end
cmd(nil, "shot", "12", "1")
cmd(nil, "shot", "401", "0", "0", "0", "87", "0")
assert(hits == 0, "malformed shots ignored")
enemies = { unit(0,700) }
shot()
assert(printed:match("Free Range 270$"), printed)
enemies = { unit(0,120,true), unit(0,-100), unit(0,200) }
cmd(nil,"shot","100","0","-20","0","87","0")
assert(printed:match("Free Miss 270$"), printed)
cmd(nil,"shot","0","0","0","0","87","20")
assert(printed:match("Free Miss 270$") and hits == 0, printed)
shot()
assert(struck == enemies[3], "bow ray hits visible target without screen picking")
enemies = { ahead }
assert(printed:match("1500 1500 Free Attack 270$"), printed)
shot()
assert(printed:match("1500 1500 Free Early 270$"), printed)
assert(hits == 1 and projectile == true)
hurt({entindex_attacker=77, entindex_killed=52})
hurt({entindex_attacker=52, entindex_killed=52})
assert(printed:match("Free Early 270$"), "no feedback for incoming or self damage")
hurt({entindex_attacker=52, entindex_killed=77})
assert(printed == "QUEST_HIT 6", "damage confirms arrow contact")
cmd(nil, "rapid")
shot()
time=1.2
shot()
assert(hits == 3)
time=8
cmd(nil, "rapid")
shot()
time=8.3
shot()
assert(hits == 4)
across(1, -30)
assert(hits == 4, "archers have no blade")

-- The headset sends absolute camera angles; they also turn the walking direction.
cmd(nil, "look", "30", "20")
assert(event[1] == "qr_view" and event[2].yaw == 30 and event[2].pitch == 20)
cmd(nil, "look", "390", "8")
assert(event[2].yaw == 30 and event[2].pitch == 8)
cmd(nil, "look", "10", "70")
cmd(nil, "look", "10", "-5")
assert(event[2].yaw == 30 and event[2].pitch == 8, "pitch out of the camera's range ignored")
cmd(nil, "move", "0", "1")
assert(near(moved.x, -80) and near(moved.y, 160 * math.cos(math.rad(30))), moved.x .. " " .. moved.y)
cmd(nil,"ping","8")
assert(printed:match(" 30$"), printed)
cmd(nil,"view")
assert(event[2].eye == 0 and event[2].yaw == 0 and not hidden)
assert(not hero.mod and not ahead.mod)
time=11
shot()
assert(hits == 4)
cmd(nil, "look", "60", "20")
assert(event[2].eye == 0 and event[2].yaw == 0)

-- Melee heroes strike what the swept blade covers from the eye.
id, ranged, forward, time = 8, false, Vector(0, 1, 0), 20
across(2, -30)
assert(hits == 4, "no blade outside first person")
cmd(nil, "view")
assert(event[2].eye == 1 and event[2].yaw == 0 and hidden)
cmd(nil,"ping","7")
assert(printed == "QUEST_RANGE 7 1 0 11 2 8 0 1500 Free Idle 0", printed)
shot()
assert(hits == 4)
cmd(nil, "blade", "3", "1", "2", "3")
blade(3, 40, 30, -40, 90, 100, -30, -40, 30, -40, -90, 100, 500)
assert(hits == 4, "malformed blade ignored")
across(3, -30)
assert(hits == 5 and struck == ahead and projectile == false and gestures == ACT_DOTA_ATTACK and reach == 150 + 24 + 1200)
assert(printed:match("160 160 Free Attack 0$"), printed)
time=20.05
across(3, -30)
assert(hits == 5 and printed:match("Attack 0$"), "one strike per swing")
time=20.08
across(4, -30)
assert(printed:match("%d+ 160 Free Early 0$"), printed)
time=20.2
across(4, -30)
assert(hits == 5)
time=20.21
-- Blade held high: its points cover the sky above the creep.
blade(5, 40, 30, 30, 90, 100, 60, -40, 30, 30, -90, 100, 60)
assert(hits == 5)
-- The same blade seen by a player who crouched covers the creep, because the eye is lower.
lean = { 0, 0, 400.5 }
across(50, -30)
assert(hits == 5, "lean out of bounds ignored")
lean = { 0, 0, -110 }
enemies = {}
blade(51, 40, 30, 30, 90, 100, 60, -40, 30, 30, -90, 100, 60)
assert(hits == 5)
enemies = { ahead }
blade(51, 40, 30, 30, 90, 100, 60, -40, 30, 30, -90, 100, 60)
assert(hits == 6, "crouching lowers the eye")
lean, hits, time = { 0, 0, 0 }, 5, 24
-- Sweeping over a creep far down the lane: seen, but out of reach, and does not spoil hitting a close enemy in the same swing.
enemies = { far }
hero.IsAlive = no
across(601, -15)
assert(printed:match("Dead Idle 0$") and hits == 5, "no range feedback after death")
hero.IsAlive = yes
across(6, -15)
assert(hits == 5 and printed:match("Free Range 0$"), printed)
enemies = { ahead, far }
across(6, -30)
assert(hits == 6 and struck == ahead and printed:match("Free Attack 0$"), "out-of-range cover does not consume the swing")
time = 26
enemies = { unit(0, 120, true), far }
across(7, -30)
assert(hits == 6, "invulnerable skipped")
enemies = { ahead }
disarmed = true
across(8, -30)
assert(printed:match("Disarmed Idle 0$"), printed)
assert(hits == 6)
disarmed, time = false, 40
cmd(nil, "rapid")
across(9, -30)
assert(printed:match("110 110 Free Attack 0$"), printed)
time=40.3
across(10, -30)
assert(hits == 8)
time=40.4
across(11, -30)
assert(hits == 8)
-- Practice enemies stay away from spawn and do not reset the attack wind-up on every tick.
local spawned, orders, stops, visible, assets = {}, {}, 0, true, {}
DOTA_TEAM_BADGUYS, DOTA_UNIT_ORDER_ATTACK_TARGET = 3, 4
function PrecacheUnitByNameSync(name) assets[name] = true end
function CreateUnitByName(name, pos, clear, _, _, team)
    assert(assets[name] and team == 3 and clear)
    local index = #spawned + 1
    local bot = { pos=pos, IsAlive=yes, IsNull=no, IsMoving=no, entindex=function() return index end,
        CanEntityBeSeenByMyTeam=function() return visible end, GetAttackTarget=function() return hero end,
        Stop=function() stops = stops+1 end }
    spawned[index] = bot
    return bot
end
function ExecuteOrderFromTable(order)
    assert(order.OrderType == 4 and order.TargetIndex == 52)
    orders[#orders+1] = order.UnitIndex
end
function UTIL_Remove(unit) unit.IsNull = yes end
Precache({})
assert(think() == .5 and #spawned == 0)
local homeOrigin = hero.GetAbsOrigin
hero.GetAbsOrigin = function() return Vector(0,1800,0) end
think()
assert(#spawned == 2 and spawned[1].pos.x ~= spawned[2].pos.x and #orders == 2)
think()
assert(#orders == 2, "do not interrupt the attack")
visible = false
think()
assert(stops == 2)
visible = true
think()
assert(#orders == 4)
spawned[1].IsAlive = no
think()
assert(#spawned == 2 and spawned[1]:IsNull())
time = time + 16
think()
assert(#spawned == 3 and #orders == 5, "only the defeated opponent returns")
hero.GetAbsOrigin = homeOrigin
think()
assert(stops == 4, "stop at the base")
assert(unitsThink() == .06 and printed:match("^QUEST_UNITS 7 174 0,120,0,750,1,16,130$"), printed)
enemies = {}
assert(unitsThink() == .06 and printed == "QUEST_UNITS 7 174 -", printed)
enemies = { ahead }
-- The map view switches heroes: the new one takes the old one's place, gold and experience.
local replaced, removed, archerHidden, movedTo, pendingPrecache
local drowPos = Vector(999, 999, 0)
local drow = { GetHeroID=function() return 6 end, IsRangedAttacker=yes, IsAlive=yes, IsStunned=no, IsDisarmed=no,
    IsChanneling=no, GetUnitName=function() return "npc_dota_hero_drow_ranger" end,
    GetAbsOrigin=function() return drowPos end, SetForwardVector=noop,
    AddNoDraw=function() archerHidden = true end, RemoveNoDraw=function() archerHidden = false end }
function FindClearSpaceForUnit(unit, pos) movedTo = pos; drowPos = pos end
function PrecacheUnitByNameAsync(name, fn, pid) assert(pid == 0 and name == "npc_dota_hero_drow_ranger"); pendingPrecache = fn end
function UTIL_Remove(unit) removed = unit; unit.IsRangedAttacker = function() error("removed hero") end end
hero.GetUnitName = function() return "npc_dota_hero_juggernaut" end
hero.GetGold = function() return 625 end
hero.GetCurrentXP = function() return 230 end
PlayerResource.ReplaceHeroWith = function(_, pid, name, gold, xp)
    replaced = { pid, name, gold, xp }
    selected = drow
    return drow
end
cmd(nil, "hero", "juggernaut")
cmd(nil, "hero", "Drow;Ranger")
assert(not replaced, "same hero or a bad name does nothing")
cmd(nil, "ping", "9")
cmd(nil, "hero", "drow_ranger")
assert(not pendingPrecache, "no switch in first person")
cmd(nil, "view")
cmd(nil, "hero", "drow_ranger")
assert(pendingPrecache, "precache started")
cmd(nil, "view")
assert(event[2].eye == 0, "cannot enter first person while hero switch is pending")
pendingPrecache()
assert(replaced[1] == 0 and replaced[2] == "npc_dota_hero_drow_ranger" and replaced[3] == 625 and replaced[4] == 230)
assert(removed == hero and not archerHidden and movedTo and movedTo.x == 0 and movedTo.y == 0, "old hero removed and position preserved")
assert(event[1] == "qr_focus", "camera focuses new hero in map view")
assert(printed:match("^QUEST_RANGE 9 0 %d+ %d+ 1 6 "), printed)
io.write("PASS Tools gate, forced hero, hero switch, hero gate, hidden hero, ping, 3D bow ray, range, cooldown, rapid, head look, move, blade cover, reach, one strike per swing, two opponents, view exit\n")
