-- Projection of the pinned PoB2 CALCS environment. Formulae, applicability,
-- modifier queries and table definitions all come from the original runtime.
local json = require("dkjson")
local function array() return setmetatable({}, { __jsontype = "array" }) end
local function object() return setmetatable({}, { __jsontype = "object" }) end

local function scalar(value)
    local kind = type(value)
    if kind == "number" then
        if value ~= value then return "NaN" end
        if math.abs(value) == math.huge then return value > 0 and "+Infinity" or "-Infinity" end
        return value
    end
    if kind == "string" or kind == "boolean" then return value end
end

local function outputAt(output, path)
    local parent, key = path:match("^([^.]+)%.(.+)$")
    if parent then return type(output[parent]) == "table" and scalar(output[parent][key]) or nil end
    return scalar(output[path])
end

local function scalarMap(source)
    local result = object()
    for key, value in pairs(source or {}) do
        if type(key) == "string" then result[key] = scalar(value) end
    end
    return result
end

local function projectBreakdown(tab, cell, warnings, id)
    local control = tab.controls.breakdown
    control.sectionList = {}
    for _, data in ipairs(cell) do
        if tab:CheckFlag(data) then
            local method = data.breakdown and control.AddBreakdownSection or data.modName and control.AddModSection
            if method then
                local previous = #control.sectionList
                local ok, problem = pcall(method, control, data)
                if not ok then
                    for i = #control.sectionList, previous + 1, -1 do control.sectionList[i] = nil end
                    warnings[#warnings + 1] = id .. ": " .. tostring(problem)
                end
            end
        end
    end
    local projected = array()
    for _, part in ipairs(control.sectionList) do
        local lines, columns, rows = array(), array(), array()
        if part.type == "TEXT" then
            for _, line in ipairs(part.lines) do
                if type(line) == "string" then lines[#lines + 1] = line end
            end
        elseif part.type == "TABLE" then
            for _, column in ipairs(part.colList) do
                columns[#columns + 1] = { Key = column.key, Label = column.label }
            end
            for _, row in ipairs(part.rowList) do
                local values = object()
                for _, column in ipairs(part.colList) do values[column.key] = scalar(row[column.key]) end
                local mod = row.mod
                local source = mod and mod.source or nil
                rows[#rows + 1] = { Values = values, SourceId = source,
                    NodeId = source and tonumber(source:match("^Tree:(%d+)")),
                    ItemId = source and tonumber(source:match("^Item:(%d+)")),
                    Slot = mod and mod.sourceSlot, ModName = mod and mod.name,
                    ModType = mod and mod.type, Value = scalar(row.value),
                    Flags = mod and mod.flags, KeywordFlags = mod and mod.keywordFlags,
                    Query = mod and "PoB2 breakdown" or nil }
            end
        elseif part.type == "RADIUS" then
            lines[1] = "PoB2: radius visualisation"
        end
        projected[#projected + 1] = {
            Kind = part.type, Label = part.label, Footer = part.footer, Lines = lines, Columns = columns, Rows = rows
        }
    end
    return projected
end

local function format(format, actor, cell, warnings, id)
    local raw, paths, missing = object(), array(), false
    for path in format:gmatch("output:([%a%.:]+)") do
        paths[#paths + 1] = path
        local value = outputAt(actor.output, path)
        raw[path] = value
        if value == nil then missing = true end
    end
    local safeFormat = format:gsub("{[^{}]-output:([%a%.:]+)}", function(path)
        if raw[path] == nil then return "—" end
    end)
    local ok, rendered = pcall(formatCalcStr, safeFormat, actor, cell)
    if not ok then
        warnings[#warnings + 1] = id .. ": " .. tostring(rendered)
        rendered = "—"
    end
    return rendered, raw, paths, missing
end

local function actorProjection(tab, actor, kind, warnings)
    tab.input.showMinion = kind == "Minion"
    local sections, breakdowns = array(), object()
    for _, section in ipairs(tab.sectionList) do
        local subs = array()
        local enabled = tab:CheckFlag(section) == true
        local applicable, definitions = 0, 0
        for _, sub in ipairs(section.subSection) do
            local rows, headings = array(), array()
            for rowIndex, row in ipairs(sub.data) do
                local rowEnabled = enabled and tab:CheckFlag(row) == true
                local columns = array()
                for colIndex, cell in ipairs(row) do
                    local id = section.id .. "/" .. sub.id .. "/" .. rowIndex .. "/" .. colIndex
                    if cell.format then
                        definitions = definitions + 1
                        if rowEnabled and tab:CheckFlag(cell) then
                            local formatted, raw, paths, missing = format(cell.format, actor, cell, warnings, id)
                            if not row.label and #paths == 0 and #cell == 0 and #row > 1 then
                                headings[colIndex] = formatted
                            end
                            local detail = #cell > 0 and projectBreakdown(tab, cell, warnings, id)
                            if detail and #detail > 0 then breakdowns[id] = detail end
                            applicable = applicable + 1
                            columns[#columns + 1] = {
                                Id = id, Column = colIndex, Caption = headings[colIndex], OutputPaths = paths,
                                Raw = raw, Text = formatted, Format = cell.format, Missing = missing,
                                HasBreakdown = breakdowns[id] ~= nil, Flag = cell.flag or cell.haveOutput
                            }
                        end
                    elseif cell.controlName then
                        definitions = definitions + 1
                    end
                end
                if #columns > 0 then rows[#rows + 1] = { Label = row.label, Cells = columns } end
            end
            local extra = sub.data.extra and enabled and format(sub.data.extra, actor, {}, warnings, section.id) or nil
            subs[#subs + 1] = { Id = sub.id, Title = sub.label, Rows = rows, Extra = extra }
        end
        sections[#sections + 1] = { Id = section.id, Title = section.subSection[1].label, Group = section.group,
            Applicable = applicable, Defined = definitions, Subsections = subs }
    end
    local skill = actor.mainSkill
    return { Actor = kind, Skill = skill and skill.activeEffect and tab.calcs.getActiveSkillDisplayName(skill),
        Outputs = scalarMap(actor.output), Sections = sections, Details = breakdowns,
        Trigger = skill and (skill.infoTrigger or (skill.triggeredBy and skill.triggeredBy.grantedEffect.name)),
        Warning = skill and (skill.disableReason or skill.infoMessage) }
end

local function project()
    local xml = assert(io.read("*a"))
    assert(xml:match("^%s*<PathOfBuilding"), "Expected PoB2 XML")
    dofile("HeadlessWrapper.lua")
    loadBuildFromXML(xml, "ExileLens Calcs")
    local tab = build.calcsTab
    local env = assert(tab.calcsEnv, "PoB2 did not construct a CALCS environment")
    local projectStart = os.clock()
    local warnings, groups, actors, skillSets, minionSkills = array(), array(), array(), array(), array()
    for _, id in ipairs(build.skillsTab.skillSetOrderList) do
        skillSets[#skillSets + 1] = { Id = id, Name = build.skillsTab.skillSets[id].title }
    end
    local entries = array()
    for index, group in ipairs(build.skillsTab.socketGroupList) do
        local variants = array()
        for variant, skill in ipairs(group.displaySkillListCalcs or {}) do
            local effect, parts, statSets, gemIndex = skill.activeEffect, array(), array()
            for i, gem in ipairs(group.gemList) do
                if gem == effect.srcInstance then gemIndex = i; break end
            end
            for i, part in ipairs(effect.grantedEffect.parts or {}) do
                parts[i] = { Name = part.name, Stages = not not part.stages }
            end
            for i, statSet in ipairs(effect.grantedEffect.statSets or {}) do statSets[i] = statSet.label or tostring(i) end
            variants[variant] = { Name = tab.calcs.getActiveSkillDisplayName(skill), GemIndex = gemIndex,
                GrantedEffect = effect.grantedEffect.id, Parts = parts, StatSets = statSets,
                MultiStage = not not ((effect.statSetCalcs or {}).skillFlags or {}).multiStage }
        end
        groups[index] = { Name = group.displayLabel, Variants = variants,
            Selected = group.mainActiveSkillCalcs or 1, Enabled = not not group.enabled, SlotEnabled = not not group.slotEnabled }
    end
    for _, row in ipairs(tab.mainOutput.SkillDPS or {}) do entries[#entries + 1] = scalarMap(row) end
    local skill = env.player.mainSkill
    if env.minion and env.minion.activeSkillList then
        for index, activeSkill in ipairs(env.minion.activeSkillList) do
            minionSkills[index] = tab.calcs.getActiveSkillDisplayName(activeSkill)
        end
    end
    local config = scalarMap(env.configInput)
    for _, line in ipairs((build.controls.warnings or {}).lines or {}) do
        if type(line) == "string" then warnings[#warnings + 1] = line end
    end
    actors[1] = actorProjection(tab, env.player, "Player", warnings)
    if env.minion then actors[2] = actorProjection(tab, env.minion, "Minion", warnings) end
    return { Runtime = "0.23.1", Commit = "7d6f530cbdab20389ff8bc6ba97a37ac27f74e41", Lua = jit.version,
        Mode = tab.input.misc_buffMode, Group = env.mainSocketGroup, SkillSet = build.skillsTab.activeSkillSetId,
        SkillSets = skillSets, MinionSkills = minionSkills,
        MinionSkill = skill and skill.activeEffect and skill.activeEffect.srcInstance and skill.activeEffect.srcInstance.skillMinionSkillCalcs,
        WeaponSet = build.itemsTab.activeItemSet.useSecondWeaponSet and 2 or 1, ConfigSet = build.configTab.activeConfigSetId,
        StatSet = skill and skill.activeEffect and skill.activeEffect.srcInstance and
            (skill.activeEffect.srcInstance.statSetCalcs or {})[skill.activeEffect.grantedEffect.id],
        Part = skill and skill.activeEffect and skill.activeEffect.srcInstance and skill.activeEffect.srcInstance.skillPartCalcs,
        Stage = skill and skill.activeEffect and skill.activeEffect.srcInstance and skill.activeEffect.srcInstance.skillStageCountCalcs,
        EnemyLevel = env.enemyLevel, Config = config, Warnings = warnings, Groups = groups, Actors = actors,
        FullDps = scalar(tab.mainOutput.FullDPS), FullDotDps = scalar(tab.mainOutput.FullDotDPS), FullDpsSkills = entries,
        ProjectionMs = (os.clock() - projectStart) * 1000 }
end

local ok, result = pcall(project)
if not ok then result = { Error = tostring(result) } end
local encodeStart = os.clock()
local payload = assert(json.encode(result))
local encodeMs = (os.clock() - encodeStart) * 1000
io.write("\nEXILELENS_CALCS ", payload, "\nEXILELENS_CALCS_SERIALIZATION_MS ", tostring(encodeMs), "\n")
if not ok then os.exit(1) end
