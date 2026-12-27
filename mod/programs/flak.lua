-- NarkOS program: flak. Live gun mount & air-defence status from PZA's Stobe's Foundry. Reads only.
-- Author: PZA. Licence: GPLv3 or later.
-- flak            all active mounts (gunner, reload, hit chance, lock/spot status)
-- flak manned     only manned mounts

local function pad(s, n) s = tostring(s or "") if #s >= n then return s:sub(1, n) end return s .. string.rep(" ", n - #s) end
local function lpad(s, n) s = tostring(s or "") if #s >= n then return s:sub(1, n) end return string.rep(" ", n - #s) .. s end

local function bar(f, n)
  f = math.max(0, math.min(1, f or 0))
  local k = math.floor(f * n + 0.5)
  return string.rep("#", k) .. string.rep(".", n - k)
end

function run(args)
  if not flak.available() then
    term.print("flak: no signal from air defence (PZA's Stobe's Foundry is not running)", "inverse")
    return
  end
  term.rule()
  local ver = flak.version() or 0
  local head = string.format("STOBE'S FOUNDRY - AIR DEFENCE (API v%d)", math.floor(ver))
  if flak.aiming() then head = head .. "  [AIMING]" end
  term.head(head)

  local onlyManned = args[1] == "manned"
  local mounts = flak.mounts()
  local shown = 0
  term.head(pad("ID", 5) .. pad("GUNNER", 14) .. pad("RELOAD", 11) .. lpad("HIT%", 6) .. "  STATE")
  for _, m in ipairs(mounts) do
    if not onlyManned or m.Manned then
      shown = shown + 1
      if shown > 16 then term.print(string.format("  ... %d more", #mounts - 16), "dim") break end
      local gunner = m.Manned and (m.Gunner ~= "" and m.Gunner or "MANNED") or "unmanned"
      local r = m.Reload or 0
      local rel = r <= 0.01 and "READY     " or ("[" .. bar(1 - r, 7) .. "] ")
      local hit = math.floor((m.HitChance or 0) * 100 + 0.5)
      local state = m.OnSpot and "SPOT" or (m.HasLead and "LOCK" or (m.Manned and "STANDBY" or "IDLE"))
      local ink = (m.HasLead or m.OnSpot) and "bright" or (not m.Manned and "dim" or nil)
      term.print(pad("#" .. tostring(math.floor(m.Id or 0)), 5) .. pad(gunner, 14) .. pad(rel, 11) .. lpad(hit .. "%", 6) .. "  " .. state, ink)
    end
  end
  if shown == 0 then
    term.print(onlyManned and "no manned gun mounts." or "no gun mounts active on this network.", "dim")
  end
  term.print("ORBITAL: THE EYE (Venge) -- daylight laser sweep active", "dim")
end
