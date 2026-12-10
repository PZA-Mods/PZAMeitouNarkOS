-- NarkOS program: history. Persistent world chronicle queried from PZA's Chronicle (LiteDB). Reads only.
-- Author: PZA. Licence: GPLv3 or later.
-- Usage:
--   history                 overview + latest 8 events
--   history war [faction]   territory & war chronicle
--   history econ [node]     supply lines economic history
--   history battles [enemy] persisted Service Record AAR battles
--   history squads [fac]    active & historical Dustlife warbands
--   history bio <name>      unified NPC / fighter dossier
--   history top             top merit/renown fighters & warlords
--   history trend <nodeId>  multi-day town treasury & price trend
--   history legends [fac]   cross-save Hall of Fame (universe.db)
--   history immortalize <n> export a fighter into the Hall of Fame

local function pad(s, n)
  s = tostring(s or "")
  if #s >= n then return s:sub(1, n) end
  return s .. string.rep(" ", n - #s)
end

local function show_events(stream, faction, node, limit)
  local rows = chronicle.events(stream or "", faction or "", node or "", limit or 12)
  if #rows == 0 then
    term.print("no archived events match that query.", "dim")
    return
  end
  for i = 1, #rows do
    local r = rows[i]
    local imp = r.Importance or 0
    local ink = imp >= 3 and "bright" or (imp < 2 and "dim" or nil)
    term.print(string.format("D%-3d %-10s %s", r.Day or 1, pad(r.Kind or "", 10), r.Text or ""), ink)
  end
end

function run(args)
  if not chronicle.available() then
    term.print("history: PZA's Chronicle (pza.chronicle) is not loaded.", "inverse")
    return
  end
  if not chronicle.active() then
    term.print("history: archive offline (no world active).", "dim")
    return
  end

  local sub = args[1] or ""
  term.rule()

  if sub == "" then
    local st = chronicle.stats()
    term.head(string.format("WORLD CHRONICLE  [%s]", tostring(st.PlaythroughId or "")))
    term.print(string.format("  war:%d  econ:%d  battles:%d  bios:%d  squads:%d",
      st.TerritoryEvents or 0, st.EconomyEvents or 0, st.Battles or 0, st.Biographies or 0, st.Squads or 0), "bright")
    term.rule()
    show_events("", "", "", 8)
    return
  end

  if sub == "war" then
    term.head("WAR CHRONICLE" .. (args[2] and ("  (" .. args[2] .. ")") or ""))
    show_events("territory", args[2] or "", "", 14)
    return
  end

  if sub == "econ" then
    term.head("ECONOMY CHRONICLE" .. (args[2] and ("  (" .. args[2] .. ")") or ""))
    show_events("economy", "", args[2] or "", 14)
    return
  end

  if sub == "battles" then
    term.head("BATTLE ARCHIVE" .. (args[2] and ("  vs " .. args[2]) or ""))
    local rows = chronicle.battles(args[2] or "", 12)
    if #rows == 0 then term.print("no archived battles yet.", "dim") return end
    for i = 1, #rows do
      local b = rows[i]
      term.print(string.format("D%-3d %-10s %s (%d/%d vs %d/%d)",
        b.Day or 1, pad(b.Outcome or "", 10), pad(b.PlaceName or b.Title or "", 18),
        b.OursDown or 0, b.OursCount or 0, b.EnemyDown or 0, b.EnemyCount or 0))
    end
    return
  end

  if sub == "squads" then
    term.head("A-LIFE WARBANDS" .. (args[2] and ("  (" .. args[2] .. ")") or ""))
    local rows = chronicle.squads(args[2] or "", 14)
    if #rows == 0 then term.print("no archived warbands yet.", "dim") return end
    for i = 1, #rows do
      local s = rows[i]
      local ink = s.State == "Dead" and "dim" or nil
      term.print(string.format("#%-4d %-12s %-8s %-7s %2d/%-2d %s",
        s.BandId or 0, pad(s.FactionKey or "", 12), pad(s.Role or "", 8), pad(s.State or "", 7),
        s.Size or 0, s.SizeMax or 0, pad(s.TargetNode or s.HomeNode or "", 12)), ink)
    end
    return
  end

  if sub == "top" then
    term.head("NOTABLE BIOGRAPHIES")
    local rows = chronicle.top_bios(12)
    if #rows == 0 then term.print("no biographies recorded yet.", "dim") return end
    for i = 1, #rows do
      local b = rows[i]
      local status = b.Alive and " " or "X"
      term.print(string.format("%s %-16s %-10s K:%-3d F:%-3d M:%-4.0f",
        status, pad(b.Name or "", 16), pad(b.Rank or "", 10), b.Kills or 0, b.Fights or 0, b.Merit or 0),
        b.Alive and nil or "dim")
    end
    return
  end

  if sub == "bio" then
    if not args[2] then term.print("usage: history bio <name>", "dim") return end
    local b = chronicle.bio(args[2])
    if not b then term.print("no dossier found for '" .. args[2] .. "'.", "dim") return end
    term.head("DOSSIER: " .. tostring(b.Name or ""))
    term.print(string.format("  rank: %-12s  faction: %s  (%s)", tostring(b.Rank or ""), tostring(b.FactionKey or ""), b.Alive and "ALIVE" or "DEAD"), "bright")
    term.print(string.format("  kills: %d  KOs: %d  limbs: %d  fights: %d", b.Kills or 0, b.KosDealt or 0, b.LimbsRemoved or 0, b.Fights or 0))
    term.print(string.format("  merit: %.0f  wounds: %d  renown: %.1f", b.Merit or 0, b.Wounds or 0, b.Renown or 0))
    if (b.BiggestHit or 0) > 0 then
      term.print(string.format("  biggest hit: %.0f on %s", b.BiggestHit or 0, tostring(b.BiggestHitOn or "?")), "dim")
    end
    return
  end

  if sub == "trend" then
    if not args[2] then term.print("usage: history trend <nodeId>  (e.g. town:1234)", "dim") return end
    term.head("ECONOMY TREND: " .. args[2])
    local rows = chronicle.trend(args[2], 12)
    if #rows == 0 then term.print("no daily snapshots for '" .. args[2] .. "' yet.", "dim") return end
    for i = 1, #rows do
      local r = rows[i]
      local siege = r.Besieged and " [SIEGE]" or ""
      term.print(string.format("D%-3d  cats:%-7.0f  food:%4.2fx  arms:%4.2fx  hng:%4.1f%s",
        r.Day or 1, r.Treasury or 0, r.FoodPriceMult or 1, r.ArmsPriceMult or 1, r.Hunger or 0, siege),
        r.Besieged and "bright" or nil)
    end
    return
  end

  if sub == "legends" then
    term.head("HALL OF FAME (CROSS-SAVE)" .. (args[2] and ("  (" .. args[2] .. ")") or ""))
    local rows = chronicle.legends(12, args[2] or "")
    if #rows == 0 then term.print("no legends immortalized yet. use: history immortalize <name>", "dim") return end
    for i = 1, #rows do
      local l = rows[i]
      local tag = l.AliveAtExport and " " or "+"
      term.print(string.format("%s %-15s %-9s K:%-3d M:%-4.0f [%s]",
        tag, pad(l.Name or "", 15), pad(l.Rank or "", 9), l.Kills or 0, l.Merit or 0, pad(l.PlaythroughId or "", 10)),
        l.AliveAtExport and nil or "bright")
      if l.Epitaph and l.Epitaph ~= "" then
        term.print("    \"" .. l.Epitaph .. "\"", "dim")
      end
    end
    return
  end

  if sub == "immortalize" then
    if not args[2] then term.print("usage: history immortalize <name> [epitaph]", "dim") return end
    local epitaph = args[3] or ""
    if chronicle.export_legend(args[2], epitaph) then
      term.print("immortalized '" .. args[2] .. "' into the cross-save Hall of Fame.", "bright")
    else
      term.print("could not export '" .. args[2] .. "' (no biography found in this save).", "inverse")
    end
    return
  end

  term.print("usage: history [war|econ|battles|squads|bio|top|trend|legends|immortalize]", "dim")
end
