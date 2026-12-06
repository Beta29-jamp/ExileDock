-- Independent parity probe. Run in the pinned original src directory in LuaJIT,
-- or load from Launch.lua in a test copy of original PoB2 Desktop.
local keys = { "CombinedDPS", "TotalDPS", "AverageHit", "TotalDotDPS", "CritChance", "CritMultiplier", "SkillTriggerRate",
    "Life", "Mana", "EnergyShield", "Str", "Dex", "Int", "TotalEHP", "PhysicalMaximumHitTaken",
    "LightningMaximumHitTaken", "ColdMaximumHitTaken", "FireMaximumHitTaken", "ChaosMaximumHitTaken" }
local breakdownKeys = { "Str", "Dex", "Life", "Mana", "CritChance", "TotalEHP", "PhysicalMaximumHitTaken", "Speed", "LightningEffMult" }
local function read(path)
    local file = assert(io.open(path, "rb"))
    local text = file:read("*a")
    file:close()
    return text
end

local function normalized(value)
    if type(value) == "number" then
        if value ~= value then return "NaN" end
        if math.abs(value) == math.huge then return value > 0 and "+Infinity" or "-Infinity" end
        return string.format("%.12g", value)
    end
    if type(value) == "string" then return (value:gsub("[\r\n\t]", " ")) end
    return "-"
end

local function inspect(which, build)
    local tab = assert(build.calcsTab)
    local environment = assert(tab.calcsEnv)
    local answer = {}
    local function emit(actor, kind, metric, value)
        answer[#answer + 1] = table.concat({ which, actor, kind, metric, normalized(value) }, "\t")
    end
    for _, actorName in ipairs({ "player", "minion" }) do
        local actor = environment[actorName]
        if actor then
            for _, key in ipairs(keys) do emit(actorName, "output", key, actor.output[key]) end
            for _, key in ipairs(breakdownKeys) do
                local lines = actor.breakdown and actor.breakdown[key] or {}
                for _, line in ipairs(lines) do
                    if type(line) == "string" then emit(actorName, "line", key, line) end
                end
            end
            for _, row in ipairs(actor.modDB:Tabulate(nil, {}, "Str", "Dex", "Int")) do
                emit(actorName, "mod", row.mod.name, (row.mod.source or "") .. "|" .. row.mod.type .. "|" .. normalized(row.value))
            end
        end
    end
    emit("main", "output", "FullDPS", tab.mainOutput.FullDPS)
    emit("main", "output", "FullDotDPS", tab.mainOutput.FullDotDPS)
    emit("main", "output", "FullDPSRows", #(tab.mainOutput.SkillDPS or {}))
    return table.concat(answer, "\n")
end

if not CALCS_DESKTOP_CASES then
    local path, name, output = assert(arg[1]), assert(arg[2]), assert(arg[3])
    dofile("HeadlessWrapper.lua")
    loadBuildFromXML(read(path), "ExileLens Calcs verification")
    local report = assert(io.open(output, "ab"))
    report:write(inspect(name, build), "\n")
    report:close()
    return
end

local target = {}
for path in io.lines(CALCS_DESKTOP_CASES) do target[#target + 1] = path end
local index, original = 1, launch.OnFrame
function launch:OnFrame()
    original(self)
    if not self.main or not self.main.modes or not target[index] then return end
    local path = target[index]
    local name = assert(path:match("([^/\\]+)%.xml$"))
    local ok, value = pcall(function()
        self.main:SetMode("BUILD", false, "ExileLens Calcs verification", read(path))
        self.main:OnFrame()
        return inspect(name, self.main.modes.BUILD)
    end)
    local report = assert(io.open("calcs-desktop-results.tsv", "ab"))
    report:write(ok and value or "ERROR " .. name .. ": " .. tostring(value), "\n")
    report:close()
    index = index + 1
end
