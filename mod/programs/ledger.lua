-- NarkOS program: ledger. The supply ledger: food stocks, shortages and caravans from PZA's Supply Lines. Reads only.
-- Author: PZA. Licence: GPLv3 or later.
-- ledger            the places shortest of food, and the caravans on the road
-- ledger all        every place
-- ledger roads      only the caravans

local function pad(s, n) s = tostring(s or "") if #s >= n then return s:sub(1, n) end return s .. string.rep(" ", n - #s) end
local function lpad(s, n) s = tostring(s or "") if #s >= n then return s:sub(1, n) end return string.rep(" ", n - #s) .. s end

local function bar(f, n)
  f = math.max(0, math.min(1, f or 0))
  local k = math.floor(f * n + 0.5)
  return string.rep("#", k) .. string.rep(".", n - k)
end

local function places(all)
  local rows = {}
  for _, r in ipairs(economy.nodes()) do
    local cap = r.food_cap or 0
    local fill = cap > 0 and (r.food or 0) / cap or 1
    local short = economy.shortage(r.Node or "", "food")
    if all or short > 0.01 or r.IsPlayerBase then
      rows[#rows + 1] = { name = r.Name or r.Node or "?", fill = fill, short = short, besieged = r.Besieged, mine = r.IsPlayerBase }
    end
  end
  table.sort(rows, function(a, b) if a.short ~= b.short then return a.short > b.short end return a.name < b.name end)
  term.head(pad("PLACE", 22) .. pad("FOOD", 14) .. lpad("SHORT", 7) .. "  NOTE")
  local shown = 0
  for _, r in ipairs(rows) do
    shown = shown + 1
    if shown > 14 and not all then term.print(string.format("  ... %d more ('ledger all')", #rows - 14), "dim") break end
    local note = r.besieged and "SIEGE" or (r.mine and "yours" or "")
    local ink = r.short > 0.5 and "bright" or (r.short > 0.01 and nil or "dim")
    term.print(pad(r.name, 22) .. "[" .. bar(r.fill, 10) .. "]  " .. lpad(string.format("%d%%", math.floor(r.short * 100 + 0.5)), 6) .. "  " .. note, ink)
  end
  if #rows == 0 then term.print("no shortages anywhere. the Wasteland eats tonight.", "dim") end
end

local function roads()
  local cs = economy.caravans()
  -- town names, not node ids (the user's clip: "town:63-Ne")
  local names = {}
  for _, r in ipairs(economy.nodes()) do if r.Node then names[r.Node] = r.Name or r.Node end end
  local function town(id) return names[id or ""] or tostring(id or "?") end
  term.head(string.format("CARAVANS ON THE ROAD: %d", #cs))
  for i, c in ipairs(cs) do
    if i > 8 then term.print(string.format("  ... %d more", #cs - 8), "dim") break end
    local who = c.Smuggler and "smugglers" or (c.Faction or "?")
    -- at most 58 columns: the CRT is 60 wide
    term.print(string.format("  %s>%s %s x%s %s %s", pad(town(c.From), 11), pad(town(c.To), 11), pad(c.Good, 6),
      pad(tostring(math.floor(c.Amount or 0)), 3), pad(who, 9), "[" .. bar(c.Progress or 0, 5) .. "]"), c.Smuggler and "bright" or nil)
  end
end

function run(args)
  if not economy.available() or not economy.active() then
    term.print("ledger: no signal from the trade houses (PZA's Supply Lines is not running)", "inverse")
    return
  end
  term.rule()
  term.head("SUPPLY LEDGER")
  if args[1] == "roads" then roads() return end
  places(args[1] == "all")
  term.print("")
  roads()
  if auth and auth.tier and (auth.tier() or 1) >= 2 then
    term.print("")
    term.head("HIDDEN PARTITION // WORLD'S END OFF-LEDGER [TIER 2]")
    term.print("  AI Core buybacks -> UID: IYO_DESK_02 (burn pile, 0c)", "dim")
  end
end
