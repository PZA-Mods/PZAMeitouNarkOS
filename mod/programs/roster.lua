-- NarkOS program: roster. Squad combat records, ranks and battle reports from PZA's Service Record. Reads only.
-- Author: PZA. Licence: GPLv3 or later.
-- roster                 squad table sorted by merit / kills
-- roster <name>          full dossier for one character
-- roster battles [n]     recent battle reports (default 8)

local function pad(s, n) s = tostring(s or "") if #s >= n then return s:sub(1, n) end return s .. string.rep(" ", n - #s) end
local function lpad(s, n) s = tostring(s or "") if #s >= n then return s:sub(1, n) end return string.rep(" ", n - #s) .. s end

local function battles(limit)
  local rows = squad.battles(0)
  term.head(string.format("BATTLE REPORTS (%d)", #rows))
  if #rows == 0 then term.print("no battles recorded this session.", "dim") return end
  local n = math.max(1, math.min(20, limit or 8))
  for i = math.max(1, #rows - n + 1), #rows do
    local b = rows[i]
    local day = (b.Day and b.Day >= 0) and ("D" .. tostring(math.floor(b.Day))) or "D?"
    local place = b.Place ~= "" and b.Place or "wilds"
    local enemy = b.Enemy ~= "" and b.Enemy or "hostiles"
    local out = string.upper(tostring(b.Outcome or "?"))
    local ink = out == "VICTORY" and "bright" or (out == "DEFEAT" and "inverse" or nil)
    term.print(string.format("%s %s vs %s (%d/%d) %s",
      pad(day, 4), pad(place, 14), pad(enemy, 14),
      math.floor(b.EnemyDown or 0), math.floor(b.EnemyCount or 0), out), ink)
  end
end

local function dossier(name)
  local s = squad.stats(name)
  if type(s) ~= "table" or not s.Name then
    term.print("roster: no record for '" .. name .. "'", "dim")
    return
  end
  term.head("DOSSIER: " .. tostring(s.Name) .. "  [" .. tostring(s.Rank or "?") .. "]")
  term.print(string.format("  Merit: %-8d   Fights: %d", math.floor(s.Merit or 0), math.floor(s.Fights or 0)), "bright")
  term.print(string.format("  Kills: %-8d   KOs dealt: %-5d  suffered: %d",
    math.floor(s.Kills or 0), math.floor(s.KnockoutsDealt or 0), math.floor(s.KnockoutsSuffered or 0)))
  term.print(string.format("  Limbs taken: %-4d lost: %d", math.floor(s.LimbsTaken or 0), math.floor(s.LimbsLost or 0)))
  term.print(string.format("  Damage dealt: %-7d  taken: %d", math.floor(s.DamageDealt or 0), math.floor(s.DamageTaken or 0)))
  if (s.BiggestHit or 0) > 0 then
    term.print(string.format("  Biggest hit: %d on %s", math.floor(s.BiggestHit), tostring(s.BiggestHitOn or "?")), "bright")
  end
  if (s.FriendlyFireHits or 0) > 0 then
    term.print(string.format("  Friendly fire: %d hits, %d KOs (%d dmg)",
      math.floor(s.FriendlyFireHits), math.floor(s.FriendlyFireKnockouts or 0), math.floor(s.FriendlyFireDamage or 0)), "dim")
  end
end

function run(args)
  if not squad.available() or not squad.ready() then
    term.print("roster: no signal from records office (PZA's Service Record is not running)", "inverse")
    return
  end
  term.rule()
  if args[1] == "battles" then battles(tonumber(args[2])) return end
  if args[1] and args[1] ~= "" then
    local query = table.concat(args, " ")
    dossier(query)
    return
  end
  term.head("SQUAD SERVICE ROSTER")
  if auth and auth.tier then
    local tier = auth.tier() or 1
    local badge = tier >= 2 and ("TIER 2: " .. tostring(auth.reason())) or "TIER 1: FLESH OPERATOR ('whoami')"
    term.print("  Auth: " .. badge, tier >= 2 and "bright" or "dim")
  end
  local members = squad.members()
  if #members == 0 then
    term.print("no squad members sampled yet.", "dim")
    return
  end
  local rows = {}
  local seen = {}
  for _, name in ipairs(members) do
    if not seen[name] then
      seen[name] = true
      local s = squad.stats(name)
      rows[#rows + 1] = {
        name = name,
        rank = (type(s) == "table" and s.Rank) or squad.rank(name) or "-",
        kills = (type(s) == "table" and s.Kills) or 0,
        kos = (type(s) == "table" and s.KnockoutsDealt) or 0,
        dmg = (type(s) == "table" and s.DamageDealt) or 0,
        merit = (type(s) == "table" and s.Merit) or 0,
      }
    end
  end
  table.sort(rows, function(a, b)
    if a.merit ~= b.merit then return a.merit > b.merit end
    if a.kills ~= b.kills then return a.kills > b.kills end
    return a.name < b.name
  end)
  term.head(pad("NAME", 16) .. pad("RANK", 13) .. lpad("KILLS", 6) .. lpad("KO", 5) .. lpad("DMG", 8))
  for i, r in ipairs(rows) do
    if i > 15 then term.print(string.format("  ... %d more ('roster <name>')", #rows - 15), "dim") break end
    local ink = i <= 3 and r.merit > 0 and "bright" or (r.merit == 0 and "dim" or nil)
    term.print(pad(r.name, 16) .. pad(r.rank, 13) .. lpad(math.floor(r.kills), 6) .. lpad(math.floor(r.kos), 5) .. lpad(math.floor(r.dmg), 8), ink)
  end
  term.print("tip: 'roster <name>' for dossier, 'roster battles' for AARs", "dim")
end
