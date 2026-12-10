-- NarkOS program: news. What the Wasteland remembers: the hottest towns, rivals and hunts from The Wasteland Remembers. Reads only.
-- Author: PZA. Licence: GPLv3 or later.

local function pad(s, n) s = tostring(s or "") if #s >= n then return s:sub(1, n) end return s .. string.rep(" ", n - #s) end

function run(args)
  if not twr.available() or not twr.ready() then
    term.print("news: no signal (The Wasteland Remembers is not running)", "inverse")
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
end
