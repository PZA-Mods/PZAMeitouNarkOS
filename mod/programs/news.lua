-- NarkOS program: news. What the Wasteland remembers + World's End Machinist wire. Reads only.
-- Author: PZA. Licence: GPLv3 or later.
-- news               live town heat & hunts from The Wasteland Remembers
-- news bulletins     Finch-approved World's End Machinist bulletins & bounty flyers
-- news intercept     [TIER 2] Iyo's pre-censorship edits vs. raw Tech Hunter field reports

local function pad(s, n) s = tostring(s or "") if #s >= n then return s:sub(1, n) end return s .. string.rep(" ", n - #s) end

local function bulletins()
  term.rule()
  term.head("WORLD'S END MACHINIST BULLETINS [FINCH APPROVED]")
  term.print("  [MACH-04] Sea-level surveys confirm Swamp iron barges", nil)
  term.print("            predate the Second Empire recession.", "dim")
  term.print("  [BOUNTY ] BUGMASTER (Arach): 100,000c Shek / 100,000c UC.", "bright")
  term.print("            Holy Nation ledger: 0c. Bounty hunters claim", nil)
  term.print("            he is 500 years old and eats iron spiders.", "dim")
  term.print("  [NOTICE ] Deep-sector queries: 'archive' | 'news intercept'", "dim")
end

local function intercept()
  term.rule()
  local tier = (auth and auth.tier and auth.tier()) or 1
  if tier < 2 then
    term.print("INTERCEPT CHANNEL -- ACCESS DENIED (UID: IYO_DESK_02)", "inverse")
    term.print("ERR_CEREBRAL_OVERFLOW: Skeleton units overfill and wipe.", "bright")
    term.print("No unredacted pre-Finch transcripts exist in ROM.", nil)
    term.print("Hint: Skeleton operator or slot 2nd AI Core / Ashlands CPU.", "dim")
    return
  end
  term.head("INTERCEPTED REDACTION DIFFS [handshake_brother]")
  term.print("  RAW FIELD #119: 'Behemoth pit at Obedience -- molten iron'", "bright")
  term.print("  IYO EDIT  #119: [STRUCK] replaced w/ 'geological slag'", "dim")
  term.print("  RAW FIELD #204: 'Stobe corpse matches Chitrin reliefs'", "bright")
  term.print("  IYO EDIT  #204: [STRUCK] filed as 'unverified folklore'", "dim")
  term.print("  RAW FIELD #388: 'Cat-Lon & Hat-12 ruled Second Empire'", "bright")
  term.print("  IYO EDIT  #388: [STRUCK] 'Second Empire rulers unknown'", "dim")
end

function run(args)
  if args[1] == "bulletins" then bulletins() return end
  if args[1] == "intercept" then intercept() return end
  if not twr.available() or not twr.ready() then
    term.print("news: no signal (The Wasteland Remembers is not running)", "inverse")
    term.print("tip: 'news bulletins' and 'news intercept' work offline.", "dim")
    return
  end
  term.rule()
  term.head("NEWS FEED - WHAT THE WASTELAND REMEMBERS")
  local towns = twr.towns()
  table.sort(towns, function(a, b) return (a.Heat or 0) > (b.Heat or 0) end)
  for i, t in ipairs(towns) do
    if i > 8 then break end
    term.print("  " .. pad(t.Town, 22) .. string.format("heat %5.1f  ", t.Heat or 0) .. twr.tier(t.Town or ""), (t.Heat or 0) > 50 and "bright" or nil)
  end
  local hunts = twr.hunts()
  if #hunts > 0 then
    term.head("HUNTS")
    for i, h in ipairs(hunts) do
      if i > 5 then break end
      term.print("  " .. tostring(h.Target or h.Name or "?") .. "  " .. tostring(h.By or h.Hunter or ""))
    end
  end
  term.print("wire: 'news bulletins' (World's End) | 'news intercept'", "dim")
end
