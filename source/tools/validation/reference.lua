-- Observes native PoB2 data without any ExileLens adapters.
local json = require("dkjson")
local function object() return setmetatable({}, { __jsontype = "object" }) end
local function read(path)
    local file = assert(io.open(path, "rb"))
    local contents = file:read("*a")
    file:close()
    return contents
end
local function scalar(value)
    if type(value) == "number" then
        if value ~= value then return "NaN" end
        if value == math.huge then return "+Infinity" end
        if value == -math.huge then return "-Infinity" end
        return value
    end
    if type(value) == "boolean" then return value end
end
local function all(source)
    local out = object()
    for key, value in pairs(source or {}) do
        if type(key) == "string" then out[key] = scalar(value) end
    end
    return out
end
local function actor(tab, value)
    if not value then return end
    local sourceMods, lines = {}, object()
    for _, row in ipairs(value.modDB:Tabulate(nil, {}, "Str", "Dex", "Int")) do
        sourceMods[#sourceMods + 1] = { Name = row.mod.name, Source = row.mod.source,
            Type = row.mod.type, Value = scalar(row.value) }
    end
    for _, key in ipairs({ "Str", "Dex", "Int", "Life", "Mana", "CritChance", "TotalEHP", "PhysicalMaximumHitTaken", "Speed" }) do
        local values = {}
        for _, line in ipairs(value.breakdown and value.breakdown[key] or {}) do
            if type(line) == "string" then values[#values + 1] = line end
        end
        if #values > 0 then lines[key] = values end
    end
    return {
        Skill = value.mainSkill and value.mainSkill.activeEffect and tab.calcs.getActiveSkillDisplayName(value.mainSkill),
        Outputs = all(value.output), SourceMods = sourceMods, Lines = lines,
    }
end
local function observe(build)
    local tab = assert(build.calcsTab, "No calculation tab")
    local main, calcs = assert(tab.mainEnv), assert(tab.calcsEnv)
    local full = {}
    for index, row in ipairs(tab.mainOutput.SkillDPS or {}) do
        full[index] = all(row)
        for k, v in pairs(row) do if type(k) == "string" and type(v) == "string" then full[index][k] = v end end
    end
    local cfg = object()
    for k, v in pairs(calcs.configInput or {}) do
        if type(k) == "string" then cfg[k] = type(v) == "string" and v or scalar(v) end
    end
    return {
        Context = { MainGroup = build.mainSocketGroup, SkillSet = build.skillsTab.activeSkillSetId,
            ItemSet = build.itemsTab.activeItemSetId, TreeSpec = build.treeTab.activeSpec,
            WeaponSet = build.itemsTab.activeItemSet.useSecondWeaponSet and 2 or 1,
            CalcsGroup = calcs.mainSocketGroup, ConfigSet = build.configTab.activeConfigSetId,
            EnemyLevel = calcs.enemyLevel, CalcsMode = tab.input.misc_buffMode },
        Main = { Player = actor(tab, main.player), Minion = actor(tab, main.minion or main.player.minion) },
        Calcs = { Player = actor(tab, calcs.player), Minion = actor(tab, calcs.minion) },
        Config = cfg, FullDpsSkills = full,
    }
end
local function cases(file)
    local entries = {}
    for row in io.lines(file) do
        local source, result = row:match("^([^\t]+)\t([^\t]+)$")
        assert(source and result, "Invalid case entry")
        entries[#entries + 1] = { source, result }
    end
    return entries
end
local function run(entry, load)
    local ok, result = pcall(function() return observe(load(read(entry[1]))) end)
    if not ok then result = { Error = tostring(result) } end
    local report = assert(io.open(entry[2], "wb"))
    report:write(assert(json.encode(result)), "\n")
    report:close()
end
if not STAGE11_DESKTOP_CASES then
    local batch = cases(assert(arg[1]))
    dofile("HeadlessWrapper.lua")
    for _, entry in ipairs(batch) do
        run(entry, function(xml)
            loadBuildFromXML(xml, "ExileLens validation fixture")
            return build
        end)
    end
    return
end
local batch = cases(STAGE11_DESKTOP_CASES)
local frame, index = launch.OnFrame, 1
function launch:OnFrame()
    frame(self)
    if not self.main or not self.main.modes then return end
    local entry = batch[index]
    if not entry then return end
    run(entry, function(xml)
        self.main:SetMode("BUILD", false, "ExileLens validation fixture", xml)
        self.main:OnFrame()
        return self.main.modes.BUILD
    end)
    index = index + 1
end
