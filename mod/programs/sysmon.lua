-- NarkOS program: sysmon. The machine's own health: frames, GPU, CPU, memory, the simulation's pace and the AI Cores' compute.
-- Author: PZA. Licence: GPLv3 or later.
-- sysmon              one reading            watch sysmon       live, once a second (type anything to stop)
-- sysmon overlay      Meitou's own statistics overlay on / off

local function mb(b) return string.format("%7.1f MB", (b or 0) / 1048576) end
local function bar(f, n)
  f = math.max(0, math.min(1, f or 0))
  local k = math.floor(f * n + 0.5)
  return "[" .. string.rep("#", k) .. string.rep(".", n - k) .. "]"
end
local function row(label, value, ink) term.print(string.format("  %-14s %s", label, value), ink) end

function run(args)
  if args[1] == "overlay" then
    local now = sys.overlay()
    if now == nil then term.print("sysmon: this machine has no overlay switch", "inverse") return end
    sys.overlay(not now)
    term.print("overlay " .. ((not now) and "ON" or "OFF"), "bright")
    return
  end
  term.head("SYSMON")
  local fps = sys.fps()
  row("FRAMES", string.format("%6.1f FPS  %6.2f ms", fps, sys.frame_ms()), fps < 30 and "bright" or nil)
  local gpu = sys.gpu_ms()
  row("GPU", gpu >= 0 and string.format("%6.2f ms a frame", gpu) or "n/a")
  local cpu = sys.cpu()
  row("CPU", string.format("%5.1f %%  ", cpu) .. bar(cpu / 100, 20) .. string.format("  %d threads", sys.threads()))
  row("RAM", mb(sys.ram()) .. "   managed" .. mb(sys.managed()))
  local used, budget = sys.vram_used(), sys.vram_budget()
  if budget > 0 then
    row("VRAM", mb(used) .. " of" .. mb(budget) .. "  " .. bar(used / budget, 12), used / budget > 0.9 and "bright" or nil)
  else
    row("VRAM", "n/a")
  end
  row("SIMULATION", string.format("%5.1f ticks a second", sys.tps()))
  row("AI CORES", string.format("%d   %s a program call", sys.cores(), sys.ops()))
end
