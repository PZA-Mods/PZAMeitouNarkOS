-- NarkOS program: war. The war ticker: the latest war reports from Dustlife, with the Composer's mood. Reads only.
-- Author: PZA. Licence: GPLv3 or later.
-- war         the last 10 reports       war 20      the last 20       war places   who holds what

local function pad(s, n) s = tostring(s or "") if #s >= n then return s:sub(1, n) end return s .. string.rep(" ", n - #s) end

function run(args)
  if not dustlife.available() then
    term.print("war: no signal from the front (Dustlife is not running)", "inverse")
    return
  end
  term.rule()
  local head = "WAR TICKER"
  if composer.available() and composer.active() and composer.phase() ~= "" then head = head .. "   story: " .. composer.phase() end
  term.head(head)
  if args[1] == "places" then
    for i, p in ipairs(dustlife.places()) do
      if i > 16 then break end
      local name = type(p) == "table" and (p.Name or p.Place or p.Id) or tostring(p)
      term.print("  " .. pad(name, 24) .. " " .. dustlife.holder(name))
    end
    return
  end
  local n = tonumber(args[1]) or 10
  n = math.max(1, math.min(30, n))
  local rows = dustlife.news(0, 64)
  if #rows == 0 then term.print("all quiet on every front. for now.", "dim") return end
  for i = math.max(1, #rows - n + 1), #rows do
    local r = rows[i]
    local imp = r.Importance or 0
    term.print(string.format("%s %s", imp >= 3 and "!!" or (imp >= 2 and " !" or "  "), r.Text or ""), imp >= 3 and "bright" or (imp < 2 and "dim" or nil))
  end
end
