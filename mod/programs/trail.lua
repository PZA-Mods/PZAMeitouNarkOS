-- NarkOS program: trail. ASHLANDS TRAIL, Kenshi's Oregon Trail: lead a caravan from the Hub to the Ashlands.
-- Author: PZA. Licence: GPLv3 or later.
-- An interactive program (input(line)): every typed line is one turn, every turn redraws the screen (term.clear), so it fits a 60 x 25 text
-- screen: 10 rows of text under a picture, 23 without. Design: the NarkOS design notes, section 12e.
-- Hidden lines for the checks: "~check" (one line, "~ok" or "~bad: why"), "~bot 1|2|3" (plays a whole game by a simple policy).
-- The game lives in plain data (state.g): numbers, strings, tables. No function is stored, so it can be saved later.

local W = 58                       -- the text width
local MAXPIC, MAXTXT = 10, 23      -- text rows under a picture, and without one
local MAXPARTY = 8

state = state or {}
local S                            -- the game (state.g)

local function rnd(a, b) return math.random(a, b) end
local function chance(p) return math.random() < p end
local function clamp(v, lo, hi) if v < lo then return lo elseif v > hi then return hi end return v end
local function floor(v) return math.floor(v + 1e-9) end

-- ---------------------------------------------------------------------------------------------------------------- text

-- split on newlines without a lazy pattern (MoonSharp gives up on "(.-)" over a long text: "pattern too complex")
local function paragraphs(text)
  local out, pos = {}, 1
  while true do
    local nl = text:find("\n", pos, true)
    if not nl then out[#out + 1] = text:sub(pos); return out end
    out[#out + 1] = text:sub(pos, nl - 1)
    pos = nl + 1
  end
end

local function wrap(text, width)
  local out = {}
  text = tostring(text or "")
  for _, para in ipairs(paragraphs(text)) do
    if para == "" then out[#out + 1] = ""
    elseif #para <= width then out[#out + 1] = para
    else
      local line = ""
      for word in para:gmatch("%S+") do
        if #word > width then word = word:sub(1, width) end
        if line == "" then line = word
        elseif #line + 1 + #word <= width then line = line .. " " .. word
        else out[#out + 1] = line; line = word end
      end
      if line ~= "" then out[#out + 1] = line end
    end
  end
  return out
end

-- one whole screen: clear, the picture (nil takes it away), a heading, lines (a line may be {text, ink})
local function screen(pic, title, lines)
  term.clear()
  term.picture(pic)
  local limit = pic and MAXPIC or MAXTXT
  local rows = {}
  if title then rows[#rows + 1] = { title, "bright" } end
  for _, l in ipairs(lines or {}) do
    local text, ink = l, nil
    if type(l) == "table" then text, ink = l[1], l[2] end
    for _, w in ipairs(wrap(text, W)) do rows[#rows + 1] = { w, ink } end
  end
  if S and #rows > limit then S.overflow = S.overflow + 1 end
  for i = 1, math.min(#rows, limit) do term.print(rows[i][1], rows[i][2]) end
end

local function num(v) return string.format("%d", floor(v)) end

-- ---------------------------------------------------------------------------------------------------------------- data

local ROLES = {
  { name = "Trader",   cats = 1600, mult = 1, blurb = "better prices" },
  { name = "Engineer", cats = 800,  mult = 2, blurb = "mends gear" },
  { name = "Farmer",   cats = 400,  mult = 3, blurb = "finds food" },
}

-- the road: days from the stop before, the region (who raids there), a picture, what the stop has
local STOPS = {
  { id = "hub",       name = "THE HUB",              leg = 0, region = "border", pic = "caravan_guard",  shop = 1.0, water = true,
    text = "The Hub, the last trading town before the open road. The caravan guards nod you through. The Ashlands lie far beyond." },
  { id = "squin",     name = "SQUIN",                leg = 5, region = "border", pic = "recruit_kang",   water = true, recruit = { "kang", "ruka" },
    text = "Squin, in its red canyon. Shek warriors drink in the bar. Some of them are looking for a reason to leave." },
  { id = "toll",      name = "THE DUST KING'S TOLL", leg = 3, region = "border", pic = "dust_king",      toll = true,
    text = "The Dust King stands on the rise with his gang. Every caravan pays him, or fights him, or slips past." },
  { id = "mongrel",   name = "MONGREL",              leg = 4, region = "border", pic = "recruit_beep",   shop = 1.2, water = true, recruit = { "beep", "shryke" },
    text = "Mongrel, a town of mixed blood and mixed opinions. Two travellers in the bar are watching your bull." },
  { id = "tower",     name = "THE TOWER OF ABUSE",   leg = 4, region = "border", pic = "recruit_agnu",   recruit = { "agnu" }, tower = true,
    text = "A grim tower. A machine in chains stands outside it, head up. Its guards have not noticed you yet." },
  { id = "shark",     name = "SHARK",                leg = 5, region = "swamp",  pic = "swamp_gang",     shop = 1.3, water = true, recruit = { "green" },
    text = "Shark, a wrecked ship turned town, in the swamp. Wide straw hats watch from the boardwalks. Rain, always rain." },
  { id = "mud",       name = "MUD TOWN",             leg = 3, region = "swamp",  pic = "swamp_ninjas",   river = "swamp channel",
    text = "Mud Town. The channel here is wide and black. Something moves under the water." },
  { id = "bdcity",    name = "BLACK DESERT CITY",    leg = 5, region = "black",  pic = "recruit_sadneil", shop = 1.4, water = true, recruit = { "sadneil" },
    text = "Black Desert City, in rain and rust. The old machines here have not stopped walking in a thousand years." },
  { id = "scrap",     name = "SCRAPHOUSE",           leg = 3, region = "black",  pic = "iron_spiders",   river = "flooded rift",
    text = "Scraphouse and the Spider Factory behind it. A rift full of rain water cuts the road. Iron spiders patrol the far side." },
  { id = "burn",      name = "BURN'S TOWER",         leg = 4, region = "ash",    pic = "recruit_burn",   recruit = { "burn" },
    text = "Burn's Tower stands in dead grass. A figure in rags waits at its foot, a blade at his side." },
  { id = "skinhouse", name = "SKINHOUSE",            leg = 4, region = "ash",    pic = "skin_bandits",   water = true,
    text = "Skinhouse, the last roof before the Forbidden Zone. Pale shapes watch from the ridge, and an old man laughs somewhere in the dark. Behind you is the last safe road." },
}
local DEST_LEG = 5
local DESTS = {
  { name = "CAT-LON'S EXILE",        pic = "cat_lon",   strength = 165, lore = "A hero once, he ruled with a heavy grip until order slipped away. He still lives." },
  { name = "THE THRONE OF THE BUGMASTER", pic = "bugmaster", strength = 165, lore = "The Crater. Hundreds of years of the Bugmaster, and nobody comes back to say what he is." },
}

local WHO = {   -- the raiders of a region and their strength
  border = { name = "Dust Bandits",   pic = "dust_bandits",    str = 68, loot = 70, cry = "'Pay up, or else!'" },
  swamp  = { name = "Swampers",       pic = "swamp_gang",      str = 95, loot = 90 },
  black  = { name = "a Skeleton patrol", pic = "skeleton_patrol", str = 115, loot = 80 },
  ash    = { name = "Skin Bandits",   pic = "skin_bandits",    str = 138, loot = 100, cry = "'Flesh brothers! Give us that good skin!'" },
}
local BEAST = {
  border = { name = "a pack of bonedogs",  pic = "hungry_bandits", str = 45 },
  swamp  = { name = "blood spiders",       pic = "blood_spiders",  str = 60 },
  black  = { name = "iron spiders",        pic = "iron_spiders",   str = 95 },
  ash    = { name = "a skin spider",       pic = "skin_spider",    str = 115 },
}

local RECRUITS = {
  kang    = { name = "Kang",    fight = 15, perk = "a strong Shek fighter",             text = "Kang, a Shek warrior with a big shield, arms crossed. 'I have a score to settle. Anywhere is fine.'" },
  ruka    = { name = "Ruka",    fight = 10, perk = "hunts: finds food on the road",     text = "Ruka, a Shek with a long blade. 'I can find a meal anywhere. Take me.'" },
  beep    = { name = "Beep",    fight = 2,  perk = "keeps spirits up, fights badly",    text = "Beep, a Hiver, tilts a long beaked head. 'Beep. Do you need a friend?'" },
  shryke  = { name = "Shryke",  fight = 9,  perk = "a medic: medkits heal twice as well", text = "Shryke, with a pole at her back. 'You will get hurt. I know what to do about it.'" },
  agnu    = { name = "Agnu",    fight = 17, perk = "fights hard, wants revenge",        text = "Agnu, a machine in chains. 'Free me and I will fight for you. I owe the Thrall Masters something.'" },
  green   = { name = "Green",   fight = 7,  perk = "knows the swamp: safer crossings",  text = "Green, a Hiver in wrapped cloth. 'The black water is not so bad if you know where it is shallow.'" },
  sadneil = { name = "Sadneil", fight = 8,  perk = "finds scrap and spares in ruins",   text = "Sadneil, a machine in the rain. 'Nothing matters. But I will carry things, if you like.'" },
  burn    = { name = "Burn",    fight = 13, perk = "eats nothing, needs repair kits",   text = "Burn, wrapped in rags, helmet down. 'I need parts, not food. Walk on and I follow.'" },
}

local TALK = {   -- what people say at a stop: one line is picked. The Tech Hunters' notes are Kenshi's own lore, retold.
  hub       = { "A guard says Dust Bandits raid the road to Squin, and the Dust King taxes everyone past it. 'Bring bolts. Bring a medkit.'",
                "A Tech Hunter's note is pinned by the gate: the Ashlands are officially unsurvivable, every expedition has been lost, keep to the lands around them. Signed Iyo." },
  squin     = { "A Shek says the road to Mongrel is quiet, but beyond the toll the Hungry Bandits will take anything they can eat.",
                "Someone read out another Tech Hunter's note. Trepp reckons he can do it and only needs a squad that is not made of cowards." },
  toll      = { "One of the Dust King's men says: 'Pay, and he lets you pass. Fight, and some of you do not.'" },
  mongrel   = { "A trader says the Tower of Abuse holds a machine the Thrall Masters broke. 'Free him, and he is yours. If you can.'",
                "A note in the bar, Zed's: the lands around the Ashlands are the problem. Stobe's Gamble is huge, then the Sonorous Dark, and you must survive all of it again on the way back." },
  tower     = { "'The swamp is next,' a guard says, laughing. 'Bring wraps. Bring a good boatman.'",
                "Fish wrote that someone should build an outpost in the Pits and use it as a jump-off. Nobody here has tried." },
  shark     = { "A Swamper says the channel at Mud Town is shallow near the old pylon, if you know where to look.",
                "A Swamper says the Ashland Drifters came through here once. Only one of them came back out." },
  mud       = { "'Past the channel is the Black Desert,' says a ferryman. 'Rain that never stops. And things that never rest.'" },
  bdcity    = { "An old machine says the rift at Scraphouse is cold and deep. 'Take a bull across, or pay.'",
                "A Tech Hunter's note on the Black Desert: nothing is at home here but skeletons; organics wear boots and a longcoat. The city trades unusual tech. If you see a twister, get out." },
  scrap     = { "A scavenger says Burn is waiting in his tower. 'He will follow you. He always wanted to see the Ashlands.'" },
  burn      = { "Burn says the Skin Bandits wear what they take. 'Do not pay them. They only come back.'" },
  skinhouse = { "Someone says there are two roads on: to Cat-Lon's Exile, or to the Throne of the Bugmaster. Both end badly for somebody." },
}

local PRICES = {   -- item key, label, unit text, price in cats, amount a unit gives
  { key = "bulls",  label = "Pack bull",    price = 120, per = 1,  note = "pulls; the more, the faster" },
  { key = "food",   label = "Food (sack)",  price = 14,  per = 20, note = "20 rations" },
  { key = "water",  label = "Water (barrel)", price = 10, per = 20, note = "20 person-days" },
  { key = "bolts",  label = "Bolts (box)",  price = 8,   per = 10, note = "10 crossbow bolts" },
  { key = "kits",   label = "Repair kit",   price = 40,  per = 1,  note = "mends bull and gear" },
  { key = "medkits",label = "Medkit",       price = 60,  per = 1,  note = "heals a member" },
  { key = "wraps",  label = "Wraps (set)",  price = 25,  per = 1,  note = "against acid rain" },
}

local PACE   = { { "Steady", 1.0, 0 }, { "Hurried", 0.75, 1 }, { "Forced march", 0.55, 3 } }   -- name, days factor, health cost
local RATION = { { "Full", 1.0, 1 }, { "Half", 0.6, -1 }, { "Starving", 0.3, -4 } }              -- name, food a day, health

-- ---------------------------------------------------------------------------------------------------------------- party

local function alive_list()
  local l = {}
  for _, m in ipairs(S.party) do if m.alive then l[#l + 1] = m end end
  return l
end

local function nalive() return #alive_list() end

local function has(perk)
  for _, m in ipairs(S.party) do if m.alive and m.id == perk then return true end end
  return false
end

local function status(m)
  if m.hp > 70 then return "good" elseif m.hp > 45 then return "fair" elseif m.hp > 20 then return "poor" end
  return "very poor"
end

local function new_member(id, name, fight)
  return { id = id, name = name, hp = 100, alive = true, fight = fight }
end

local function party_power()
  local p = 0
  for _, m in ipairs(S.party) do
    if m.alive then p = p + m.fight * (0.4 + m.hp / 166) end
  end
  return p + math.min(S.bolts, 20) * 0.8
end

-- a death waits for its epitaph; the grave is written when the line comes (or an empty one)
local function die(m, cause)
  if not m.alive then return end
  m.alive = false
  m.hp = 0
  S.deaths[#S.deaths + 1] = { name = m.name, cause = cause }
end

local function hurt(m, amount, cause)
  if not m.alive then return end
  m.hp = m.hp - amount
  if m.hp <= 0 then die(m, cause) end
end

local function hurt_random(amount, cause)
  local l = alive_list()
  if #l == 0 then return nil end
  local m = l[rnd(1, #l)]
  hurt(m, amount, cause)
  return m
end

local function price_mult()
  local stop = STOPS[S.stop]
  local m = (stop and stop.shop) or 1.5
  if S.role == 1 then m = m * 0.85 end
  return m
end

local function price(item) return math.max(1, floor(item.price * price_mult() + 0.5)) end

-- ---------------------------------------------------------------------------------------------------------------- flow
local show_stop, continue_travel, after_result, arrive, finale, start_travel

local function set_mode(m) S.mode = m end

-- a result (or any text) that waits for Enter, then does what S.next names
local function wait(pic, title, lines, nxt)
  S.mode = "wait"
  S.next = nxt or "afterresult"
  local l = {}
  for _, x in ipairs(lines or {}) do l[#l + 1] = x end
  l[#l + 1] = { "[Enter]", "dim" }
  screen(pic, title, l)
end

local function graves_here()
  local out = {}
  for _, g in ipairs(state.graves or {}) do
    if g.stop == STOPS[S.stop].id then out[#out + 1] = g end
  end
  return out
end

local function game_over()
  S.mode = "over"
  S.over = true
  state.g = nil          -- no journey to resume; state.graves stays
  term.save()
  local lines = { "Nobody is left to walk the road.", "Day " .. S.day .. ", at " .. STOPS[S.stop].name .. ".", "Score: 0", "", { "Type 'again' to ride again, or q to leave.", "dim" } }
  screen(nil, "THE CARAVAN IS LOST", lines)
end

local function score()
  local total = 0
  for _, m in ipairs(S.party) do
    if m.alive then total = total + (m.hp > 70 and 120 or m.hp > 45 and 80 or m.hp > 20 and 45 or 20) end
  end
  total = total + S.bulls * 40 + floor(S.food / 10) + floor(S.water / 20) + floor(S.cats / 8) + S.bolts + S.kits * 12 + S.medkits * 15
  return total * ROLES[S.role].mult
end

-- epitaphs first, then the next thing
local function next_epitaph()
  local d = S.deaths[1]
  if not d then return false end
  S.mode = "epitaph"
  screen(nil, "A GRAVE", {
    d.name .. " is dead: " .. d.cause .. ".",
    "At " .. STOPS[S.stop].name .. ", on day " .. S.day .. ".",
    (STOPS[S.stop].region == "ash") and { "Nobody returns from the ash.", "dim" } or "",
    "Write a line for the grave (Enter for none):",
  })
  return true
end

function after_result()
  if next_epitaph() then return end
  if nalive() == 0 then return game_over() end
  if S.travelling then return continue_travel() end
  return show_stop()
end

-- ---------------------------------------------------------------------------------------------------------------- shop

local function show_shop(msg)
  S.mode = "shop"
  local lines = {}
  lines[#lines + 1] = "Cats: " .. num(S.cats) .. "   (click an item, or type: item  [how many])"
  for i, it in ipairs(PRICES) do
    local have = S[it.key]
    lines[#lines + 1] = string.format("%d  %-16s %4d cats  have %s", i, it.label, price(it), num(have))
  end
  lines[#lines + 1] = "0  Done shopping"
  if msg then lines[#lines + 1] = { msg, "bright" } end
  screen(nil, "SUPPLIES at " .. STOPS[S.stop].name, lines)
end

local function buy(i, qty)
  local it = PRICES[i]
  if not it then return "No such item." end
  qty = clamp(floor(qty), 1, 99)
  local cost = price(it) * qty
  if cost > S.cats then
    qty = floor(S.cats / price(it))
    if qty <= 0 then return "Not enough cats." end
    cost = price(it) * qty
  end
  S.cats = S.cats - cost
  S[it.key] = S[it.key] + it.per * qty
  return string.format("Bought %d x %s for %d cats.", qty, it.label, cost)
end

-- ---------------------------------------------------------------------------------------------------------------- the stop menu

local MENU_BASE = {
  "1  Continue on the trail", "2  Check supplies and the party", "3  Change pace", "4  Change rations", "5  Rest a day", "6  Talk to people",
}

function show_stop(msg)
  S.mode = "stop"
  local stop = STOPS[S.stop]
  local lines = {}
  lines[#lines + 1] = string.format("Day %d   Cats %s   Food %s   Water %s", S.day, num(S.cats), num(S.food), num(S.water))
  lines[#lines + 1] = string.format("Pace: %s   Rations: %s   Party %d", PACE[S.pace][1], RATION[S.rations][1], nalive())
  lines[#lines + 1] = ""
  for _, l in ipairs(MENU_BASE) do lines[#lines + 1] = l end
  local n = 7
  S.menu = { continue = 1, check = 2, pace = 3, rations = 4, rest = 5, talk = 6 }
  if stop.shop then lines[#lines + 1] = n .. "  Buy supplies"; S.menu.shop = n; n = n + 1 end
  local rec = S.offers
  if rec and #rec > 0 then lines[#lines + 1] = n .. "  Meet the travellers here"; S.menu.recruit = n; n = n + 1 end
  lines[#lines + 1] = "q  Save and quit"
  if msg then lines[#lines + 1] = ""; lines[#lines + 1] = { msg, "bright" } end
  term.save()   -- the game's save keeps the journey from here (state.g is plain data)
  screen(nil, stop.name, lines)
end

local function check_screen()
  local lines = {}
  lines[#lines + 1] = string.format("Cats %s  Bulls %d  Food %s  Water %s", num(S.cats), S.bulls, num(S.food), num(S.water))
  lines[#lines + 1] = string.format("Bolts %d  Repair kits %d  Medkits %d  Wraps %d", S.bolts, S.kits, S.medkits, S.wraps)
  lines[#lines + 1] = ""
  for _, m in ipairs(S.party) do
    lines[#lines + 1] = string.format("%-12s %-10s %s", m.name, m.alive and status(m) or "dead", m.alive and ("(" .. num(m.hp) .. ")") or "")
  end
  wait(nil, "SUPPLIES AND PARTY", lines, "stop")
end

local function offer_next()
  local id = S.offers and S.offers[1]
  if not id then show_stop(); return end
  local r = RECRUITS[id]
  S.mode = "recruit"
  local lines = { r.text, { "Perk: " .. r.perk, "bright" } }
  local stop = STOPS[S.stop]
  if stop.tower and id == "agnu" then
    lines[#lines + 1] = "1  Fight the guards and free him"
    lines[#lines + 1] = "2  Sneak him out"
  elseif nalive() >= MAXPARTY then
    lines[#lines + 1] = "The party is full (8)."
  else
    lines[#lines + 1] = "1  Take " .. r.name .. " along"
  end
  lines[#lines + 1] = "3  Leave"
  screen(r.pic or ("recruit_" .. id), r.name, lines)
end

local function join(id)
  local r = RECRUITS[id]
  S.party[#S.party + 1] = new_member(id, r.name, r.fight)
  table.remove(S.offers, 1)
end

local function pass_offer()
  table.remove(S.offers, 1)
end

-- ---------------------------------------------------------------------------------------------------------------- fights and events

-- a fight against an enemy of strength str: true if won; hurts the party; spends bolts
local function fight(str, who)
  local roll = party_power() + rnd(0, 50)
  local won = roll >= str
  S.bolts = math.max(0, S.bolts - rnd(2, 6))
  local hits = won and rnd(0, 1) or rnd(1, 3)
  local deaths = 0
  for i = 1, hits do
    local m = hurt_random(won and rnd(5, 18) or rnd(15, 45), "killed by " .. who)
    if m and not m.alive then deaths = deaths + 1 end
  end
  return won
end

local function lose_supplies(frac, label)
  local out = {}
  for _, k in ipairs({ "food", "water", "bolts", "cats", "kits", "medkits" }) do
    local take = floor(S[k] * frac)
    if take > 0 then S[k] = S[k] - take end
  end
  return label
end

local function continue_after(nxt) S.next = nxt end

local RESOLVE = {}

-- Raiders of the region: fight, run, or pay
local function ev_raid()
  local w = WHO[STOPS[S.stop].region]
  local str = w.str + rnd(-10, 15)
  if S.heard and STOPS[S.stop].region == "ash" then str = str - 15 end   -- Stone-Head's warning
  S.choice = { kind = "raid", who = w.name, str = str, loot = w.loot, pic = w.pic }
  S.mode = "choice"
  screen(w.pic, w.name:upper() .. "!", {
    w.name .. " block the road, blades out." .. (w.cry and (" " .. w.cry) or ""),
    "1  Fight",
    "2  Run for it",
    "3  Pay them off (" .. math.max(50, floor(S.cats * 0.12)) .. " cats)",
  })
end

function RESOLVE.raid(opt)
  local c = S.choice
  if opt == 3 then
    local pay = math.max(50, floor(S.cats * 0.12))
    if pay <= S.cats then
      S.cats = S.cats - pay
      return wait(c.pic, "YOU PAY", { "They take " .. pay .. " cats and let you through." })
    end
    opt = 1   -- nothing to pay with: they fight anyway
  end
  if opt == 2 then
    local ok = chance(0.35 + (S.bulls >= 2 and 0.15 or 0) + (S.pace - 1) * 0.12)
    if ok then
      local lost = floor(S.food * 0.1)
      S.food = S.food - lost
      return wait(c.pic, "YOU RUN", { "You get away, dropping " .. lost .. " rations on the road." })
    end
  end
  local won = fight(c.str, c.who)
  if won then
    local loot = rnd(math.floor(c.loot / 2), c.loot)
    S.cats = S.cats + loot
    return wait(c.pic, "YOU WIN", { "They scatter. You find " .. loot .. " cats on the bodies." })
  end
  lose_supplies(0.2)
  return wait(c.pic, "YOU LOSE", { "They beat you down and take a fifth of your supplies." })
end

local function ev_beast()
  local b = BEAST[STOPS[S.stop].region]
  S.choice = { kind = "beast", who = b.name, str = b.str + rnd(-8, 12), pic = b.pic }
  S.mode = "choice"
  screen(b.pic, b.name:upper(), {
    b.name .. " close in on the caravan.",
    "1  Fight (bolts help)",
    "2  Back away slowly",
  })
end

function RESOLVE.beast(opt)
  local c = S.choice
  if opt == 2 and chance(0.5) then
    return wait(c.pic, "YOU BACK AWAY", { "They lose interest. You lose an hour." })
  end
  local won = fight(c.str, c.who)
  if won then
    S.food = S.food + rnd(10, 30)
    return wait(c.pic, "YOU WIN", { "The thing is dead. You carve what meat you can." })
  end
  return wait(c.pic, "YOU LOSE", { "It tears through the caravan before it leaves." })
end

local function ev_bull()
  if S.bulls <= 0 then return false end
  S.choice = { kind = "bull" }
  S.mode = "choice"
  screen(nil, "A BULL GOES LAME", {
    "One of your pack bulls goes lame in the harness.",
    "1  Mend it with a repair kit (" .. S.kits .. " left)",
    "2  Leave it behind",
  })
  return true
end

function RESOLVE.bull(opt)
  if opt == 1 and (S.kits > 0 or S.role == 2) then
    if S.role ~= 2 then S.kits = S.kits - 1 end
    return wait(nil, "MENDED", { S.role == 2 and "You mend it yourself. The Engineer's hands." or "You use a repair kit. The bull walks again." })
  end
  S.bulls = S.bulls - 1
  return wait(nil, "YOU LEAVE IT", { "The bull stays behind. You walk slower now." })
end

local function ev_weather()
  local region = STOPS[S.stop].region
  local what = (region == "ash") and "Acid rain" or (region == "black") and "A rust storm" or (region == "swamp") and "Black rain" or "A dust storm"
  local need = math.ceil(nalive() / 2)
  local covered = S.wraps >= need
  local lines = { what .. " sweeps over the caravan." }
  if covered then
    S.wraps = math.max(0, S.wraps - 1)
    lines[#lines + 1] = "Your wraps keep most of it off. One set is ruined."
  else
    for _, m in ipairs(alive_list()) do hurt(m, rnd(4, 14), "burned by " .. what:lower()) end
    lines[#lines + 1] = "Without wraps it burns through everyone."
  end
  local lost = rnd(1, 2)
  lines[#lines + 1] = "You lose " .. lost .. " day(s) waiting it out."
  S.owed = (S.owed or 0) + lost
  wait(nil, what:upper(), lines)
end

local function ev_injury()
  local l = alive_list()
  local m = l[rnd(1, #l)]
  S.choice = { kind = "injury", who = m.name }
  S.mode = "choice"
  screen(nil, m.name:upper() .. " IS BLEEDING", {
    m.name .. " is cut and bleeding badly.",
    "1  Use a medkit (" .. S.medkits .. " left)",
    "2  Bind it with rags",
  })
end

function RESOLVE.injury(opt)
  local c = S.choice
  local m
  for _, x in ipairs(S.party) do if x.name == c.who and x.alive then m = x end end
  if not m then return wait(nil, "TOO LATE", { "There is nothing to be done." }) end
  if opt == 1 and S.medkits > 0 then
    S.medkits = S.medkits - 1
    local heal = has("shryke") and 80 or 40
    m.hp = clamp(m.hp + heal, 1, 100)
    return wait(nil, "PATCHED UP", { m.name .. " is stitched up (" .. status(m) .. ")." })
  end
  if chance(0.6) then
    m.hp = clamp(m.hp - rnd(5, 15), 1, 100)
    return wait(nil, "BOUND", { m.name .. " lives, but it was close (" .. status(m) .. ")." })
  end
  hurt(m, 100, "bled out")
  return wait(nil, "BLED OUT", { m.name .. " bleeds out before you can stop it." })
end

local function ev_thieves()
  local stolen = {}
  local f = floor(S.food * (0.1 + rnd(0, 10) / 100))
  local c = floor(S.cats * 0.08)
  S.food = S.food - f
  S.cats = S.cats - c
  wait(nil, "THIEVES IN THE NIGHT", { "You wake to find a pack gone: " .. f .. " rations and " .. c .. " cats." })
end

local function ev_find()
  local k = ({ "food", "water", "bolts" })[rnd(1, 3)]
  local n = k == "bolts" and rnd(5, 15) or rnd(15, 40)
  S[k] = S[k] + n
  wait(nil, "A FIND", { "A dead caravan by the road still has " .. n .. " " .. (k == "bolts" and "bolts" or k == "food" and "rations" or "person-days of water") .. "." })
end

local function ev_slavers()
  local l = alive_list()
  if #l < 2 then return false end
  local m = l[rnd(2, #l)]   -- never the leader
  S.choice = { kind = "slavers", who = m.name, str = 90 + rnd(0, 25) }
  S.mode = "choice"
  screen(nil, "SLAVERS", {
    "Slavers drag " .. m.name .. " off the road.",
    "1  Fight them",
    "2  Pay " .. math.max(80, floor(S.cats * 0.2)) .. " cats",
    "3  Leave " .. m.name,
  })
  return true
end

function RESOLVE.slavers(opt)
  local c = S.choice
  local m
  for _, x in ipairs(S.party) do if x.name == c.who and x.alive then m = x end end
  if not m then return wait(nil, "TOO LATE", { "They are already gone." }) end
  local pay = math.max(80, floor(S.cats * 0.2))
  if opt == 2 and pay <= S.cats then
    S.cats = S.cats - pay
    return wait(nil, "BOUGHT BACK", { m.name .. " is returned, shaken." })
  end
  if opt == 1 or opt == 2 then
    if fight(c.str, "slavers") then return wait(nil, "FREED", { "You cut " .. m.name .. " loose." }) end
  end
  m.alive = false; m.hp = 0
  S.deaths[#S.deaths + 1] = { name = m.name, cause = "taken by slavers" }
  return wait(nil, "GONE", { m.name .. " is gone into the slave pens." })
end

local EVENTS = {
  { w = 22, fn = ev_raid },
  { w = 14, fn = ev_beast },
  { w = 10, fn = ev_bull },
  { w = 12, fn = ev_weather },
  { w = 12, fn = ev_injury },
  { w = 8,  fn = ev_thieves },
  { w = 9,  fn = ev_find },
  { w = 6,  fn = ev_slavers },
}

local function pick_event()
  local total = 0
  for _, e in ipairs(EVENTS) do total = total + e.w end
  local r = rnd(1, total)
  for _, e in ipairs(EVENTS) do
    r = r - e.w
    if r <= 0 then return e.fn end
  end
  return EVENTS[1].fn
end

-- ---------------------------------------------------------------------------------------------------------------- rivers and the toll

local function river_screen()
  local stop = STOPS[S.stop]
  S.depth = rnd(1, 6)   -- feet, felt not seen
  S.mode = "river"
  screen(stop.pic, stop.river:upper(), {
    "The " .. stop.river .. " cuts the road. It looks " .. (S.depth <= 3 and "shallow" or S.depth <= 4 and "uncertain" or "deep") .. ".",
    "1  Wade across",
    "2  Take the bull across",
    "3  Hire a boatman (60 cats)",
    "4  Go round (2 days)",
  })
end

local function river_cross(opt)
  local stop = STOPS[S.stop]
  S.crossed[stop.id] = true
  local safe = S.depth <= 3 or has("green")
  if opt == 3 and S.cats >= 60 then
    S.cats = S.cats - 60
    return wait(stop.pic, "ACROSS", { "The boatman poles you over for 60 cats. No trouble." }, "afterriver")
  end
  if opt == 4 then
    S.owed = (S.owed or 0) + 2
    return wait(stop.pic, "THE LONG WAY", { "Two days of detour, and food gone with them." }, "afterriver")
  end
  local risk = (opt == 2) and (S.bulls > 0 and 0.35 or 0.7) or 1.0
  if safe and chance(0.9) then
    return wait(stop.pic, "ACROSS", { "You cross without trouble." }, "afterriver")
  end
  if not safe and chance(risk) then
    local lost = rnd(10, 35)
    S.food = math.max(0, S.food - lost)
    S.water = math.max(0, S.water - 10)
    local m = hurt_random(rnd(20, 60), "drowned in the " .. stop.river)
    local txt = { "The water takes " .. lost .. " rations and a pack." }
    if m and not m.alive then txt[#txt + 1] = m.name .. " is swept away." end
    return wait(stop.pic, "TROUBLE", txt, "afterriver")
  end
  return wait(stop.pic, "ACROSS", { "Lucky. You cross." }, "afterriver")
end

local function toll_screen()
  S.mode = "toll"
  screen("dust_king", "THE DUST KING", {
    "'Pay, or else,' says the Dust King, arms crossed.",
    "1  Pay 250 cats",
    "2  Fight his gang",
    "3  Slip past in the dark",
  })
end

local function toll_resolve(opt)
  S.tolled = true
  if opt == 1 and S.cats >= 250 then
    S.cats = S.cats - 250
    return wait("dust_king", "PAID", { "'Wise,' says the Dust King. His gang lets you go by." }, "aftertoll")
  end
  if opt == 3 and chance(0.45) then
    return wait("dust_king", "UNSEEN", { "You slip past on the far side of the rise. Nobody calls out." }, "aftertoll")
  end
  local won = fight(110 + rnd(0, 20), "the Dust King's gang")
  if won then
    local loot = rnd(100, 220)
    S.cats = S.cats + loot
    return wait("dust_king", "YOU BREAK HIS GANG", { "The Dust King retreats. You take " .. loot .. " cats from his camp." }, "aftertoll")
  end
  lose_supplies(0.25)
  return wait("dust_king", "THEY TAKE THEIR SHARE", { "The gang beats you down and takes a quarter of your supplies." }, "aftertoll")
end

local function tower_try(opt)
  local ok
  if opt == 1 then ok = fight(70 + rnd(0, 15), "the tower's guards")
  else ok = chance(0.5); if not ok then S.bolts = math.max(0, S.bolts - 4) end end
  if ok then
    join("agnu")
    return wait("recruit_agnu", "AGNU IS FREE", { "The chains fall. 'I owe you,' says Agnu. He joins the caravan." }, "afterrecruit")
  end
  pass_offer()
  return wait("recruit_agnu", "IT GOES WRONG", { "The guards drive you off. Agnu stays in his chains." }, "afterrecruit")
end

-- ---------------------------------------------------------------------------------------------------------------- travelling

local function days_for_leg(leg)
  local f = PACE[S.pace][2]
  local d = leg * f
  if S.bulls == 0 then d = d * 2 elseif S.bulls == 1 then d = d * 1.3 end
  return math.max(1, math.ceil(d))
end

-- one day on the road: food, water, health, the weather in the bones
local function day_pass()
  S.day = S.day + 1
  local eaters = 0
  for _, m in ipairs(S.party) do if m.alive and m.id ~= "burn" then eaters = eaters + 1 end end
  local need = eaters * RATION[S.rations][2]
  local thirst = nalive() * (S.pace == 3 and 1.3 or 1.0)
  local starving = S.food < need
  local parched = S.water < thirst
  S.food = math.max(0, S.food - need)
  S.water = math.max(0, S.water - thirst)
  if S.role == 3 then S.food = S.food + eaters * 0.7 end        -- the Farmer forages
  if has("ruka") then S.food = S.food + 1.5 end                 -- Ruka hunts
  for _, m in ipairs(S.party) do
    if m.alive then
      local d = RATION[S.rations][3] - PACE[S.pace][3]
      if m.id == "burn" then d = d + 1 - (S.kits <= 0 and 3 or 0) end
      if has("beep") and m.id ~= "beep" then d = d + 1 end
      if has("shryke") then d = d + 1 end
      if starving and m.id ~= "burn" then d = d - 4 end
      if parched then d = d - 7 end
      if d > 0 and m.hp < 100 then m.hp = clamp(m.hp + d, 0, 100)
      elseif d < 0 then
        m.hp = m.hp + d
        if m.hp <= 0 then die(m, parched and "died of thirst" or starving and "starved" or "worn out by the road") end
      end
    end
  end
  if has("burn") and S.kits > 0 and S.day % 10 == 0 then S.kits = S.kits - 1 end
  if has("sadneil") and chance(0.05) then S.kits = S.kits + 1 end
end

local function arrival_lines(stop)
  local lines = { stop.text }
  local g = graves_here()
  if #g > 0 then
    lines[#lines + 1] = { "A grave: " .. g[#g].name .. ", " .. g[#g].cause .. (g[#g].text ~= "" and (". '" .. g[#g].text .. "'") or "."), "dim" }
  end
  return lines
end

function arrive()
  S.travelling = false
  S.stop = S.target
  local stop = STOPS[S.stop]
  S.offers = {}
  for _, id in ipairs(stop.recruit or {}) do
    if not S.met[id] then S.offers[#S.offers + 1] = id end
  end
  S.met[stop.id] = true
  if stop.water then S.water = math.max(S.water, nalive() * 14) end   -- a well: fill up for two weeks
  local lines = arrival_lines(stop)
  S.mode = "wait"
  S.next = (stop.river and not S.crossed[stop.id]) and "river" or (stop.toll and not S.tolled) and "toll" or "stop"
  lines[#lines + 1] = { "Day " .. S.day .. ". [Enter]", "dim" }
  screen(stop.pic, stop.name, lines)
end

-- the days of the leg, one by one, until an event needs the player or the stop is reached
function continue_travel()
  while S.left > 0 or (S.owed or 0) > 0 do
    if (S.owed or 0) > 0 then
      S.owed = S.owed - 1          -- days lost to weather or a detour
      day_pass()
      if #S.deaths > 0 then return after_result() end
    else
      S.left = S.left - 1
      day_pass()
      if #S.deaths > 0 then return after_result() end
      if nalive() == 0 then return game_over() end
      if chance(0.36) and S.left > 0 then
        local fn = pick_event()
        local r = fn()
        if r ~= false then return end   -- an event took the screen (false: it did not apply)
      end
    end
    if nalive() == 0 then return game_over() end
  end
  if nalive() == 0 then return game_over() end
  if S.target > #STOPS then return finale() end
  arrive()
end

function start_travel()
  local nxt = S.stop + 1
  if nxt > #STOPS then
    S.target = #STOPS + 1
    S.left = days_for_leg(DEST_LEG)
  else
    S.target = nxt
    S.left = days_for_leg(STOPS[nxt].leg)
  end
  S.travelling = true
  continue_travel()
end

local function choose_destination()
  S.mode = "dest"
  screen("skin_bandits", "TWO ROADS ON", {
    "Beyond Skinhouse the road forks.",
    "1  Cat-Lon's Exile: a fallen hero who still lives",
    "2  The Throne of the Bugmaster, in the Crater",
  })
end

function finale()
  S.travelling = false
  local d = DESTS[S.dest]
  local roll = party_power() + rnd(0, 60)
  local won = roll >= d.strength
  local pts = score()
  S.mode = "end"
  S.final = pts
  state.g = nil
  term.save()
  local lines = { d.lore }
  if won then
    lines[#lines + 1] = "You reach " .. d.name .. " on day " .. S.day .. ". " .. nalive() .. " of you live."
    lines[#lines + 1] = "You stand your ground, and the road ends with you standing."
  else
    for _, m in ipairs(alive_list()) do hurt(m, rnd(30, 70), "lost at " .. d.name) end
    pts = floor(pts / 2)
    S.final = pts
    lines[#lines + 1] = "You reach " .. d.name .. " on day " .. S.day .. ". " .. nalive() .. " walk away."
    lines[#lines + 1] = "It is more than the caravan can face."
  end
  lines[#lines + 1] = { "SCORE " .. pts .. "  (" .. ROLES[S.role].name .. " x" .. ROLES[S.role].mult .. ")", "bright" }
  lines[#lines + 1] = { "Type 'again' to ride again, or q to leave.", "dim" }
  screen(d.pic, won and "THE END OF THE ROAD" or "THE ROAD WINS", lines)
end

-- ---------------------------------------------------------------------------------------------------------------- new game, title

local function role_screen()
  S.mode = "role"
  local lines = { "A lone traveller at the Hub, a long road, and the Ashlands at the end of it. Who are you?", "" }
  for i, r in ipairs(ROLES) do
    lines[#lines + 1] = string.format("%d  %-9s %4d cats, %-14s score x%d", i, r.name, r.cats, r.blurb, r.mult)
  end
  screen("caravan_guard", "ASHLANDS TRAIL", lines)
end

local function new_game()
  S = {
    mode = "role", day = 0, stop = 1, target = 1, left = 0, cats = 0, bulls = 0, food = 0, water = 0, bolts = 0, kits = 0, medkits = 0, wraps = 0,
    pace = 1, rations = 1, party = {}, deaths = {}, met = {}, crossed = {}, offers = {}, menu = {}, overflow = 0, tolled = false,
    travelling = false, owed = 0, dest_chosen = false, role = 1, dest = 1, final = 0, over = false, next = "stop",
  }
  state.g = S
  state.graves = state.graves or {}
  role_screen()
end

local function begin(role, name)
  S.role = role
  S.cats = ROLES[role].cats
  S.party = { new_member("leader", name, 12) }
  S.offers = {}
  S.met.hub = true
  S.mode = "shop"
  show_shop("Outfit your caravan. Pick sensible: the road is long.")
end

-- ---------------------------------------------------------------------------------------------------------------- input

local function trim(s) return (tostring(s or ""):gsub("^%s+", ""):gsub("%s+$", "")) end

local function cleanname(s)
  s = trim(s):gsub("[^%w ]", ""):sub(1, 12)
  return trim(s)
end

local function check()
  local bad
  if not S then return "~ok" end
  local function chk(c, why) if not c and not bad then bad = why end end
  chk(S.cats >= 0 and S.food >= 0 and S.water >= 0, "negative stock")
  chk(S.bulls >= 0 and S.bolts >= 0 and S.kits >= 0 and S.medkits >= 0 and S.wraps >= 0, "negative supply")
  chk(S.overflow == 0, "a screen overflowed (" .. S.overflow .. ")")
  chk(#S.party <= MAXPARTY, "party over " .. MAXPARTY)
  chk(S.stop >= 1 and S.stop <= #STOPS, "stop out of range")
  chk(S.pace >= 1 and S.pace <= 3 and S.rations >= 1 and S.rations <= 3, "pace or rations out of range")
  for _, m in ipairs(S.party) do
    chk(m.hp >= 0 and m.hp <= 100, "hp out of range for " .. m.name)
    chk(m.alive == (m.hp > 0), "alive and hp disagree for " .. m.name)
  end
  chk(S.day >= 0 and S.day < 400, "day out of range " .. S.day)
  chk(S.left >= 0 and S.left < 40, "days left out of range")
  chk(#S.deaths <= 8, "too many pending deaths")
  chk(#(state.graves or {}) <= 80, "too many graves")
  return bad and ("~bad: " .. bad) or "~ok"
end

local function die_write(text)
  local d = table.remove(S.deaths, 1)
  if not d then return end
  state.graves = state.graves or {}
  state.graves[#state.graves + 1] = { name = d.name, cause = d.cause, stop = STOPS[S.stop].id, day = S.day, text = trim(text):sub(1, 40) }
  while #state.graves > 80 do table.remove(state.graves, 1) end
end

local MODES = {}

function MODES.resume(line)
  local n = tonumber(trim(line))
  if n == 1 then return show_stop() end
  if n == 2 then state.g = nil; return new_game() end
  term.print("(choose 1 or 2)", "dim")
end

function MODES.role(line)
  local n = tonumber(line)
  if n and ROLES[n] then
    S.role = n
    S.mode = "name"
    return screen(nil, ROLES[n].name:upper(), { "What is your name?  (Enter for 'Wanderer')" })
  end
  role_screen()
end

function MODES.name(line)
  local n = cleanname(line)
  begin(S.role, n ~= "" and n or "Wanderer")
end

function MODES.shop(line)
  line = trim(line):lower()
  if line == "" or line == "done" or line == "0" or line == "d" then
    if S.stop == 1 and S.day == 0 and (S.bulls < 1 or S.food < 20) then
      return show_shop("You will not get far like this: you need a bull and some food.")
    end
    if S.stop == 1 and S.day == 0 then
      return wait("caravan_guard", "ON THE ROAD", { "You lead your bull out of the Hub. Behind you the guards go back to their bar. Ahead: the road to Squin." }, "stop")
    end
    return show_stop()
  end
  local a, b = line:match("^(%d+)%s*(%d*)$")
  if not a then return show_shop("Type an item number, and how many. 'done' to go.") end
  show_shop(buy(tonumber(a), b ~= "" and tonumber(b) or 1))
end

function MODES.stop(line)
  local n = tonumber(trim(line))
  local m = S.menu
  if n == m.continue then
    if S.stop == #STOPS and not S.dest_chosen then return choose_destination() end
    return start_travel()
  elseif n == m.check then return check_screen()
  elseif n == m.pace then
    S.mode = "pace"
    return screen(nil, "PACE", { "1  Steady   (normal speed)", "2  Hurried  (three days in four, hard on health)", "3  Forced march (barely half the days, very hard)" })
  elseif n == m.rations then
    S.mode = "rations"
    return screen(nil, "RATIONS", { "1  Full       (everyone eats well)", "2  Half       (food lasts, health slips)", "3  Starving   (one meal in three; people weaken fast)" })
  elseif n == m.rest then
    S.day = S.day + 1
    for _, mm in ipairs(S.party) do
      if mm.alive then mm.hp = clamp(mm.hp + 10, 0, 100) end
    end
    local eaters = 0
    for _, mm in ipairs(S.party) do if mm.alive and mm.id ~= "burn" then eaters = eaters + 1 end end
    S.food = math.max(0, S.food - eaters * RATION[S.rations][2])
    S.water = math.max(0, S.water - nalive())
    return show_stop("You rest a day. Everyone mends a little.")
  elseif n == m.talk then
    local pool = TALK[STOPS[S.stop].id]
    local text = (type(pool) == "table" and pool[rnd(1, #pool)]) or pool or "Nobody has much to say."
    if STOPS[S.stop].id == "skinhouse" then
      S.heard = true
      text = "An old man with a scarred, shaved head laughs at nothing: Stone-Head, last of the Ashland Drifters. 'Three ways in. The Pits, past the big sad skeleton, all gangs and crabs. The acid and smoke mountains, gorillos and bats. Or the Hives: we tried the Hives first, and went back.' He stops laughing. 'Whichever you take, you meet them. They peeled my friends.' (You listen. The Skin Bandits will not surprise you as much.)"
    end
    local rumour
    local ok, res = pcall(function()
      if twr and twr.available and twr.available() and twr.ready() then
        local t = twr.towns()
        table.sort(t, function(a, b) return (a.Heat or 0) > (b.Heat or 0) end)
        if t[1] and t[1].Town then return "They say " .. tostring(t[1].Town) .. " is the hottest place in the wasteland right now." end
      end
    end)
    if ok and res then rumour = res end
    local lines = { text }
    if rumour then lines[#lines + 1] = ""; lines[#lines + 1] = { rumour, "dim" } end
    return wait(nil, "YOU TALK TO PEOPLE", lines, "stop")
  elseif m.shop and n == m.shop then
    return show_shop()
  elseif m.recruit and n == m.recruit then
    return offer_next()
  end
  show_stop("Choose one of the numbers.")
end

function MODES.pace(line)
  local n = tonumber(trim(line))
  if n and PACE[n] then S.pace = n end
  show_stop()
end

function MODES.rations(line)
  local n = tonumber(trim(line))
  if n and RATION[n] then S.rations = n end
  show_stop()
end

function MODES.recruit(line)
  local n = tonumber(trim(line))
  local id = S.offers[1]
  if not id then return show_stop() end
  local stop = STOPS[S.stop]
  if stop.tower and id == "agnu" then
    if n == 1 or n == 2 then return tower_try(n) end
    pass_offer()
    return offer_next()
  end
  if n == 1 and nalive() < MAXPARTY then
    join(id)
    return wait("recruit_" .. id, RECRUITS[id].name:upper() .. " JOINS", { RECRUITS[id].name .. " joins the caravan: " .. RECRUITS[id].perk .. "." }, "afterrecruit")
  end
  pass_offer()
  offer_next()
end

function MODES.choice(line)
  local n = tonumber(trim(line))
  local c = S.choice
  if not n or n < 1 or n > 4 then return term.print("(choose a number)", "dim") end
  local fn = RESOLVE[c.kind]
  fn(n)                         -- the resolver reads S.choice
  if S.choice == c then S.choice = nil end
end

function MODES.river(line)
  local n = tonumber(trim(line))
  if n and n >= 1 and n <= 4 then return river_cross(n) end
  term.print("(choose a number)", "dim")
end

function MODES.toll(line)
  local n = tonumber(trim(line))
  if n and n >= 1 and n <= 3 then return toll_resolve(n) end
  term.print("(choose a number)", "dim")
end

function MODES.dest(line)
  local n = tonumber(trim(line))
  if n == 1 or n == 2 then
    S.dest = n
    S.dest_chosen = true
    return start_travel()
  end
  term.print("(choose 1 or 2)", "dim")
end

function MODES.epitaph(line)
  die_write(line)
  if next_epitaph() then return end
  if nalive() == 0 then return game_over() end
  if S.travelling then return continue_travel() end
  return show_stop()
end

function MODES.wait(line)
  local nxt = S.next
  S.next = "stop"
  if nxt == "afterresult" then return after_result()
  elseif nxt == "stop" then
    if next_epitaph() then return end
    if nalive() == 0 then return game_over() end
    return show_stop()
  elseif nxt == "river" then return river_screen()
  elseif nxt == "afterriver" then
    while (S.owed or 0) > 0 do S.owed = S.owed - 1; day_pass() end
    if next_epitaph() then return end
    if nalive() == 0 then return game_over() end
    return show_stop()
  elseif nxt == "toll" then return toll_screen()
  elseif nxt == "aftertoll" or nxt == "afterrecruit" then
    if next_epitaph() then return end
    if nalive() == 0 then return game_over() end
    if nxt == "afterrecruit" and S.offers and #S.offers > 0 then return offer_next() end
    return show_stop()
  end
  show_stop()
end

function MODES.over(line)
  if trim(line):lower() == "again" then return new_game() end
end
MODES["end"] = MODES.over

-- a whole game by a simple policy, for the checks: "~bot 1|2|3" prints one result line
local function bot(role)
  new_game()
  local guard = 0
  local function feed(l)
    guard = guard + 1
    if guard > 4000 then error("bot loop") end
    local fn = MODES[S.mode]
    if fn then fn(l) end
  end
  feed(tostring(role)); feed("Bot")
  -- outfit: bulls and food first
  feed("1 " .. (role == 3 and 1 or 2))
  feed("2 " .. (role == 1 and 6 or role == 2 and 4 or 2))
  feed("3 " .. (role == 1 and 4 or 2))
  feed("4 " .. 2)
  if role ~= 3 then feed("5 1"); feed("6 1") end
  feed("7 1")
  feed("done")
  feed("")
  while not S.over and S.mode ~= "end" and guard < 3500 do
    local m = S.mode
    if m == "stop" then
      if S.stop >= 1 and S.food < nalive() * 6 and S.cats > 40 and S.menu.shop then feed(tostring(S.menu.shop)); feed("2 " .. math.min(6, floor(S.cats / 20))); feed("3 2"); feed("done")
      elseif S.menu.recruit then feed(tostring(S.menu.recruit))
      else feed("1") end
    elseif m == "recruit" then feed(chance(0.8) and "1" or "3")
    elseif m == "choice" then feed(({ "1", "1", "3" })[rnd(1, 3)])
    elseif m == "river" then feed(({ "1", "2", "3", "4" })[rnd(1, 4)])
    elseif m == "toll" then feed(({ "1", "2", "3" })[rnd(1, 3)])
    elseif m == "dest" then feed(tostring(rnd(1, 2)))
    elseif m == "epitaph" then feed("")
    elseif m == "wait" then feed("")
    else feed("") end
  end
  local alive = nalive()
  local won = S.mode == "end" and alive > 0
  return string.format("~bot %s score=%d day=%d alive=%d stop=%d", won and "win" or "dead", won and S.final or 0, S.day, alive, S.stop)
end

-- ---------------------------------------------------------------------------------------------------------------- entry points

function run(args)
  term.prompt("trail [q=save+quit]> ")
  state.graves = state.graves or {}
  local g = state.g
  -- a journey kept in the game's save (written at every stop): offer to continue it
  if type(g) == "table" and not g.over and g.mode ~= "end" and type(g.stop) == "number" and STOPS[g.stop]
     and type(g.party) == "table" and #g.party > 0 and type(g.day) == "number" and type(g.menu) == "table" then
    S = g
    S.overflow = 0
    S.mode = "resume"
    screen(STOPS[S.stop].pic, "ASHLANDS TRAIL", {
      "Your caravan waits at " .. STOPS[S.stop].name .. ": day " .. S.day .. ", " .. nalive() .. " alive.",
      "1  Continue the journey",
      "2  Begin a new journey (this one is lost)",
    })
    return
  end
  state.g = nil
  new_game()
end

function input(line)
  line = tostring(line or "")
  if trim(line) == "~check" then term.print(check()); return end
  local b = trim(line):match("^~bot%s+(%d)$")
  if b then term.print(bot(tonumber(b))); return end
  if not S then return new_game() end
  local fn = MODES[S.mode]
  if fn then fn(line) else show_stop() end
end
