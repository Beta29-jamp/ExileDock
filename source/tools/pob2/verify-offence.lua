-- Run in the pinned PoB2 src directory with luajit -joff. On the desktop,
-- load via Launch.lua after its definitions and pass a case list as a global.
local keys = { "AverageHit", "TotalDPS", "CombinedDPS", "FullDPS", "CritChance", "CritMultiplier",
    "Speed", "HitChance", "Str", "Dex", "Int", "Life", "EnergyShield", "Mana" }

local function read(path)
    local file = assert(io.open(path, "rb"))
    local text = file:read("*a")
    file:close()
    return text
end

local function line(name, stats)
    local values = { name }
    for _, key in ipairs(keys) do
        values[#values + 1] = key .. "=" .. (type(stats[key]) == "number" and string.format("%.10g", stats[key]) or "")
    end
    return table.concat(values, ",")
end

if not OFFENCE_DESKTOP_CASES then
    local path, name = assert(arg[1]), assert(arg[2])
    dofile("HeadlessWrapper.lua")
    loadBuildFromXML(read(path), "ExileLens offence verification")
    print("OFFENCE_PARITY " .. line(name, assert(build.calcsTab.mainOutput)))
    return
end

local cases = {}
for path in io.lines(OFFENCE_DESKTOP_CASES) do cases[#cases + 1] = path end
local current = 1
local original = launch.OnFrame
function launch:OnFrame()
    original(self)
    if not self.main or not self.main.modes or not cases[current] then return end
    local path = cases[current]
    local name = path:match("([^/\\]+)%.xml$") or tostring(current)
    local output = assert(io.open("offence-desktop-results.txt", "a"))
    local ok, value = pcall(function()
        self.main:SetMode("BUILD", false, "ExileLens offence verification", read(path))
        self.main:OnFrame()
        return line(name, assert(self.main.modes.BUILD.calcsTab.mainOutput))
    end)
    output:write(ok and value or ("ERROR: " .. name .. " " .. tostring(value)), "\n")
    output:close()
    current = current + 1
end
