-- Local, headless PoB2 process. Build input is XML data read from stdin.
local json = require("dkjson")
local ok, result = pcall(function()
    local xml = assert(io.read("*a"))
    assert(xml:match("^%s*<PathOfBuilding"), "Expected PoB2 XML")
    dofile("HeadlessWrapper.lua")
    assert(type(loadBuildFromXML) == "function", "PoB2 failed to start")
    loadBuildFromXML(xml, "ExileLens")
    local calcs = build.calcsTab
    local output = assert(calcs.mainOutput, "No PoB2 calculation output")
    local actor = calcs.mainEnv.player
    local minion = calcs.mainEnv.minion or actor.minion
    local mainSkill = actor.mainSkill
    local stats = {}
    local known = {"Life", "Mana", "EnergyShield", "Armour", "Evasion", "Spirit", "Str",
        "Dex", "Int", "TotalDPS", "CombinedDPS", "FullDPS", "AverageHit",
        "TotalDot", "TotalDotDPS", "FullDotDPS", "HitChance", "CritChance", "CritMultiplier",
        "Speed", "HitSpeed", "SkillTriggerRate", "TriggerRateCap", "Cooldown", "ManaCost", "CritDPS",
        "FireResist", "ColdResist", "LightningResist", "ChaosResist", "CharmLimit"}
    for _, key in ipairs(known) do
        local value = key == "CharmLimit" and (build.calcsTab.calcsOutput or {})[key] or output[key]
        if type(value) == "number" and value == value and math.abs(value) ~= math.huge then
            stats[#stats + 1] = { Name = key, Value = string.format("%.10g", value) }
        end
    end
    assert(#stats > 0, "PoB2 returned no numeric stats")
    for _, attribute in ipairs({"Str", "Dex", "Int"}) do
        local value = (build.calcsTab.calcsOutput or {})["Req" .. attribute .. "String"]
        if type(value) == "string" and colorCodes.NEGATIVE and value:sub(1, #colorCodes.NEGATIVE) == colorCodes.NEGATIVE then
            stats[#stats + 1] = { Name = "Missing" .. attribute, Value = value:sub(#colorCodes.NEGATIVE + 1) }
        end
    end
    local function scalarOutput(values)
        local raw = setmetatable({}, { __jsontype = "object" })
        for key, value in pairs(values or {}) do
            if type(key) == "string" and (type(value) == "boolean" or
                (type(value) == "number" and value == value and math.abs(value) ~= math.huge)) then
                raw[key] = value
            end
        end
        return raw
    end
    local groups = {}
    for index, group in ipairs(build.skillsTab.socketGroupList) do
        local variants = {}
        for variant, skill in ipairs(group.displaySkillList or {}) do
            local effect = skill.activeEffect
            local gemIndex
            for i, gem in ipairs(group.gemList) do
                if gem == effect.srcInstance then gemIndex = i; break end
            end
            local parts, statSets = {}, {}
            for i, part in ipairs(effect.grantedEffect.parts or {}) do
                parts[i] = { Name = part.name, Stages = not not part.stages }
            end
            for i, statSet in ipairs(effect.grantedEffect.statSets or {}) do
                statSets[i] = statSet.label or tostring(i)
            end
            variants[variant] = {
                Name = calcs.calcs.getActiveSkillDisplayName(skill), GemIndex = gemIndex,
                GrantedEffect = effect.grantedEffect.id,
                Parts = parts, StatSets = statSets, MultiStage = not not ((skill.skillFlags or {}).multiStage),
            }
        end
        groups[index] = { Name = group.displayLabel, Variants = variants,
            Enabled = not not group.enabled, SlotEnabled = not not group.slotEnabled, Selected = group.mainActiveSkill }
    end
    local configOptions = {}
    local configKeys = { enemyLevel = true, enemyIsBoss = true, enemyLightningResist = true, enemyColdResist = true,
        enemyFireResist = true, enemyChaosResist = true, buffOnslaught = true,
        usePowerCharges = true, useFrenzyCharges = true, useEnduranceCharges = true,
        overridePowerCharges = true, overrideFrenzyCharges = true, overrideEnduranceCharges = true }
    for _, option in ipairs(LoadModule("Modules/ConfigOptions")) do
        if configKeys[option.var] then
            local choices = {}
            for i, choice in ipairs(option.list or {}) do
                choices[i] = { Value = tostring(choice.val), Label = choice.label }
            end
            configOptions[#configOptions + 1] = { Key = option.var, Name = option.label, Type = option.type, Choices = choices }
        end
    end
    local flags = mainSkill.skillFlags or (mainSkill.activeEffect and mainSkill.activeEffect.statSet and
        mainSkill.activeEffect.statSet.skillFlags) or {}
    local skillData = mainSkill.skillData or {}
    local types = mainSkill.skillTypes or {}
    return { Stats = stats, Raw = scalarOutput(output), Minion = scalarOutput(minion and minion.output),
        SkillName = mainSkill.activeEffect and calcs.calcs.getActiveSkillDisplayName(mainSkill), MainGroup = build.mainSocketGroup,
        SkillSet = build.skillsTab.activeSkillSetId, ItemSet = build.itemsTab.activeItemSetId,
        WeaponSet = build.itemsTab.activeItemSet.useSecondWeaponSet and 2 or 1, TreeSpec = build.treeTab.activeSpec,
        NodeCount = build.spec:CountAllocNodes(), Groups = groups, ConfigOptions = configOptions, LuaJit = jit.version,
        Attack = not not flags.attack, Spell = not not flags.spell,
        Triggered = not not (skillData.triggered or types[SkillType.InbuiltTrigger] or types[SkillType.Triggered]),
        TriggerSource = mainSkill.triggeredBy and mainSkill.triggeredBy.grantedEffect.name,
        Warning = mainSkill.disableReason or mainSkill.infoMessage or mainSkill.infoTrigger or
            (type(skillData.triggerSource) == "string" and skillData.triggerSource or nil) }
end)
if not ok then result = { Error = tostring(result) } end
io.write("\nEXILELENS_RESULT ", assert(json.encode(result)), "\n")
if not ok then os.exit(1) end
