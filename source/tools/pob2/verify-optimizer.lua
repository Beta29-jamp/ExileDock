-- Independently observe the pinned desktop or headless PoB2 MAIN output.
local keys = { "CombinedDPS", "TotalDPS", "FullDPS", "AverageHit", "CritChance", "CritMultiplier",
 "Speed", "Life", "Mana", "EnergyShield", "FireResist", "ColdResist", "LightningResist", "ChaosResist",
 "TotalEHP", "PhysicalMaximumHitTaken", "FireMaximumHitTaken", "ColdMaximumHitTaken",
 "LightningMaximumHitTaken", "ChaosMaximumHitTaken", "Str", "Dex", "Int" }

local function read(path)
    local input = assert(io.open(path, "rb"))
    local content = input:read("*a")
    input:close()
    return content
end
local function line(name, build)
    local output = assert(build.calcsTab.mainOutput)
    local fields = { name }
    for _, key in ipairs(keys) do
        local value = output[key]
        fields[#fields + 1] = key .. "=" .. (type(value) == "number" and string.format("%.12g", value) or "-")
    end
    return table.concat(fields, "\t")
end
if not OPTIMIZER_DESKTOP_CASES then
    local path, name = assert(arg[1]), assert(arg[2])
    dofile("HeadlessWrapper.lua")
    loadBuildFromXML(read(path), "Stage 10 independent verification")
    print("OPTIMIZER_REFERENCE " .. line(name, build))
    return
end
local cases = {}
for path in io.lines(OPTIMIZER_DESKTOP_CASES) do cases[#cases + 1] = path end
local index, original = 1, launch.OnFrame
function launch:OnFrame()
    original(self)
    if not self.main or not self.main.modes or not cases[index] then return end
    local path = cases[index]
    local name = assert(path:match("([^/\\]+)%.xml$"))
    local ok, value = pcall(function()
        self.main:SetMode("BUILD", false, "Stage 10 independent verification", read(path))
        self.main:OnFrame()
        return line(name, self.main.modes.BUILD)
    end)
    local report = assert(io.open("optimizer-desktop.tsv", "ab"))
    report:write(ok and value or "ERROR " .. name .. " " .. tostring(value), "\n")
    report:close()
    index = index + 1
end
