-- ExileLens virtual comparisons. Each request owns a fresh original PoB2 build.
local json = require("dkjson")
local function list() return setmetatable({}, { __jsontype = "array" }) end
local function dict() return setmetatable({}, { __jsontype = "object" }) end
local function element(parent, name)
    for i, child in ipairs(parent or {}) do
        if type(child) == "table" and child.elem == name then return child, i end
    end
end
local function ensure(parent, name)
    local child = element(parent, name)
    if not child then
        child = { elem = name, attrib = {} }
        parent[#parent + 1] = child
    end
    child.attrib = child.attrib or {}
    return child
end
local function scalar(value)
    if type(value) == "number" then
        if value ~= value then return "NaN" end
        if math.abs(value) == math.huge then return value > 0 and "+Infinity" or "-Infinity" end
        return value
    elseif type(value) == "string" or type(value) == "boolean" then return value end
end

local function pointCounts(spec)
    local normal, asc, secondary, _, weapon1, weapon2 = spec:CountAllocNodes()
    return { Normal = normal - weapon1 - weapon2, Ascendancy = asc, Secondary = secondary, Weapon1 = weapon1, Weapon2 = weapon2 }
end

local function validNode(spec, node)
    return node and node.type ~= "ClassStart" and node.type ~= "AscendClassStart" and
        node.type ~= "OnlyImage" and node.type ~= "Mastery" and
        build.treeTab.viewer:checkUnlockConstraints(build, node)
end

local function pathIds(spec, node, alternate)
    if not validNode(spec, node) or node.alloc or not node.path then return end
    local path = spec:GetEffectiveAllocationPath(node)
    if not path then return end
    if alternate then
        local root = (node.pathRoot and node.pathRoot.alloc and node.pathRoot) or path.root
        local function another(candidate)
            if not candidate then return end
            local function identity(route)
                local ids = {}
                for _, step in ipairs(route) do if not step.alloc then ids[#ids + 1] = step.id end end
                return table.concat(ids, ",")
            end
            if identity(candidate) == identity(path) then return end
            for _, step in ipairs(candidate) do if not validNode(spec, step) then return end end
            return candidate
        end
        local alternative = root and another(spec:GetAllocationPath(node, spec.allocMode, false, root))
        if not alternative then
            local function except(items, target)
                local result = {}
                for _, item in ipairs(items) do if item ~= target then result[#result + 1] = item end end
                return result
            end
            for i = 1, math.min(#path, 4) do
                local left, right = path[i], path[i + 1] or root
                if right and isValueInArray(left.linked, right) then
                    local linkedLeft, linkedRight = left.linked, right.linked
                    left.linked, right.linked = except(linkedLeft, right), except(linkedRight, left)
                    local ok, result = pcall(spec.GetAllocationPath, spec, node, spec.allocMode)
                    left.linked, right.linked = linkedLeft, linkedRight
                    if ok then alternative = another(result) end
                    if alternative then break end
                end
            end
        end
        if not alternative then return end
        path = alternative
    end
    local ids = list()
    if #node.intuitiveLeapLikesAffecting > 0 then ids[1] = node.id
    else
        for i = #path, 1, -1 do
            if not path[i].alloc then ids[#ids + 1] = path[i].id end
        end
    end
    if #ids > 0 then return ids, path end
end

local function inspectNodes(spec, query)
    spec.allocMode = query.Mode or 0
    local result = list()
    for id, node in pairs(spec.nodes) do
        if validNode(spec, node) and (not query.Nodes or not query.Nodes[1] or isValueInArray(query.Nodes, id)) then
            local shortest = pathIds(spec, node, false)
            if node.alloc or (shortest and #shortest <= (query.Budget or 5)) then
                local alternatives, options = list(), list()
                if shortest then alternatives[1] = shortest end
                if query.Alternatives and shortest then
                    local such = pathIds(spec, node, true)
                    if such and #such <= query.Budget and table.concat(such, ",") ~= table.concat(shortest, ",") then
                        alternatives[#alternatives + 1] = such
                    end
                end
                for i, option in ipairs(node.options or {}) do
                    if node.isAttribute then options[i] = option.dn or option.name or tostring(i) end
                end
                result[#result + 1] = { Id = id, Name = node.dn, Kind = node.type, Allocated = not not node.alloc,
                    Ascendancy = node.ascendancyName, Options = options, Paths = alternatives, Mode = node.allocMode }
            end
        end
    end
    table.sort(result, function(a, b) return a.Id < b.Id end)
    return result
end

local slots = { "Weapon 1", "Weapon 2", "Weapon 1 Swap", "Weapon 2 Swap", "Helmet", "Body Armour", "Gloves", "Boots",
    "Amulet", "Ring 1", "Ring 2", "Belt", "Flask 1", "Flask 2", "Charm 1", "Charm 2", "Charm 3" }

local function inspectSlots(item)
    local items, matches = build.itemsTab, list()
    for _, name in ipairs(slots) do
        if items.slots[name] and items:IsItemValidForSlot(item, name) then matches[#matches + 1] = name end
    end
    return matches
end

local function setSlot(xml, name, id)
    local top = ensure(xml, "Items")
    local idText = top.attrib.activeItemSet or tostring(build.itemsTab.activeItemSetId)
    local itemSet
    for _, child in ipairs(top) do
        if type(child) == "table" and child.elem == "ItemSet" and child.attrib.id == idText then itemSet = child; break end
    end
    if not itemSet then
        itemSet = { elem = "ItemSet", attrib = { id = idText } }
        top[#top + 1] = itemSet
        top.attrib.activeItemSet = idText
    end
    for _, slot in ipairs(itemSet) do
        if type(slot) == "table" and slot.elem == "Slot" and slot.attrib.name == name then
            slot.attrib.itemId = tostring(id)
            return
        end
    end
    itemSet[#itemSet + 1] = { elem = "Slot", attrib = { name = name, itemId = tostring(id) } }
end

local function editItem(xml, item, slotName, notes)
    local items = build.itemsTab
    assert(items.slots[slotName] and isValueInArray(slots, slotName), "Unknown equipment slot")
    if item then
        assert(items:IsItemValidForSlot(item, slotName), "PoB2 rejects the item in this slot")
        local oldOff = slotName == "Weapon 1" and "Weapon 2" or slotName == "Weapon 1 Swap" and "Weapon 2 Swap"
        items:AddItem(item, true)
        items.slots[slotName]:SetSelItemId(item.id)
        local top = ensure(xml, "Items")
        top[#top + 1] = { elem = "Item", attrib = { id = tostring(item.id) }, [1] = item.raw }
        setSlot(xml, slotName, item.id)
        if oldOff then
            local off = items.slots[oldOff]
            local equipped = off and items.items[off.selItemId]
            if equipped and not items:IsItemValidForSlot(equipped, oldOff) then
                off:SetSelItemId(0)
                setSlot(xml, oldOff, 0)
                notes[#notes + 1] = "Снят несовместимый предмет: " .. oldOff .. " · " .. equipped.name
            end
        end
    else
        setSlot(xml, slotName, 0)
    end
end

-- Stage 13: a complete multi-slot change, applied once to a fresh build so the result is calculated as a whole.
local function slotOrder(name)
    for i, slot in ipairs(slots) do if slot == name then return i end end
    return #slots + 1
end

local function selected()
    local result = {}
    for _, name in ipairs(slots) do
        local entry = build.itemsTab.slots[name]
        result[name] = entry and entry.selItemId or 0
    end
    return result
end

local function editEquipment(xml, changes, notes)
    local ordered = {}
    for _, change in ipairs(changes) do ordered[#ordered + 1] = change end
    -- Main hands come first: off-hand legality depends on the weapon being worn.
    table.sort(ordered, function(a, b) return slotOrder(a.Slot) < slotOrder(b.Slot) end)
    local wanted = {}
    for _, change in ipairs(ordered) do
        local item = new("Item", change.Item)
        assert(item.base and item.type, "PoB2 did not recognise the item base")
        assert(build.itemsTab.slots[change.Slot] and slotOrder(change.Slot) <= #slots, "Unknown equipment slot")
        if not build.itemsTab:IsItemValidForSlot(item, change.Slot) then
            return nil, change.Slot .. " - " .. item.name
        end
        editItem(xml, item, change.Slot, notes)
        wanted[change.Slot] = item.id
    end
    return wanted
end

-- Slots an item could occupy. Off-hand items stay eligible because another candidate weapon may allow them.
local function potentialSlots(item)
    local found = {}
    for _, name in ipairs(inspectSlots(item)) do found[name] = true end
    local kind = item.type
    local info = data.weaponTypeInfo[kind]
    if kind == "Shield" or kind == "Focus" or kind == "Quiver" or kind == "Buckler" or (info and info.oneHand) then
        found["Weapon 2"], found["Weapon 2 Swap"] = true, true
    end
    if info then found["Weapon 1"], found["Weapon 1 Swap"] = true, true end
    local result = list()
    for _, name in ipairs(slots) do if found[name] then result[#result + 1] = name end end
    return result
end

local function inspectItems(texts)
    local result = list()
    for i, text in ipairs(texts) do
        local ok, entry = pcall(function()
            local item = new("Item", text)
            assert(item.base and item.type, "PoB2 did not recognise the item base")
            return { Name = item.name, Base = item.baseName, Rarity = item.rarity, Type = item.type,
                Slots = potentialSlots(item) }
        end)
        result[i] = ok and entry or { Error = tostring(entry), Slots = list() }
    end
    return result
end

local function writeSpec(xml, spec)
    local tree = ensure(xml, "Tree")
    local position = 0
    local selected, slot
    for i, child in ipairs(tree) do
        if type(child) == "table" and child.elem == "Spec" then
            position = position + 1
            if position == build.treeTab.activeSpec then selected, slot = child, i; break end
        end
    end
    local native = { elem = "Spec" }
    spec:Save(native)
    -- Preserve unrelated original extensions and update only allocation-owned data.
    if selected then
        for _, key in ipairs({ "nodes", "masteryEffects" }) do selected.attrib[key] = native.attrib[key] end
        for i = #selected, 1, -1 do
            if type(selected[i]) == "table" and (selected[i].elem == "WeaponSet1" or selected[i].elem == "WeaponSet2") then
                table.remove(selected, i)
            end
        end
        local target = ensure(selected, "Overrides")
        local replacement, at = element(target, "AttributeOverride")
        local value = element(element(native, "Overrides"), "AttributeOverride")
        if at then target[at] = value elseif value then target[#target + 1] = value end
    else
        selected = native
        tree[#tree + 1] = native
    end
    local weaponIds = { {}, {} }
    for id, node in pairs(spec.allocNodes) do
        if node.allocMode > 0 then table.insert(weaponIds[node.allocMode], id) end
    end
    if selected == native then
        for i = #selected, 1, -1 do
            if type(selected[i]) == "table" and (selected[i].elem == "WeaponSet1" or selected[i].elem == "WeaponSet2") then table.remove(selected, i) end
        end
    end
    for mode, values in ipairs(weaponIds) do
        table.sort(values)
        if #values > 0 then selected[#selected + 1] = { elem = "WeaponSet" .. mode, attrib = { nodes = table.concat(values, ",") } } end
    end
end

local function applyNodes(xml, spec, query)
    spec.allocMode = query.Mode or 0
    local before = {}
    for id in pairs(spec.allocNodes) do before[id] = true end
    for i, id in ipairs(query.Nodes or {}) do
        local node = spec.nodes[id]
        assert(validNode(spec, node), "PoB2 rejects node " .. tostring(id))
        if query.Remove then
            assert(node.alloc, "Node is not allocated")
            spec:DeallocNode(node)
        elseif not node.alloc then
            local ids, alternative = pathIds(spec, node, query.Alternate and i == 1)
            assert(ids, "No legal allocation path")
            if query.Choices and query.Choices[i] and query.Choices[i] > 0 then spec.attributeIndex = query.Choices[i] end
            spec:AllocNode(node, query.Alternate and i == 1 and alternative or nil)
            assert(spec.nodes[id].alloc, "PoB2 did not allocate the node")
        end
        local choice = query.Choices and query.Choices[i]
        if choice and choice > 0 then
            assert(node.isAttribute and node.options[choice], "Invalid attribute for node")
            spec:SwitchAttributeNode(id, choice)
            spec:BuildAllDependsAndPaths()
        end
    end
    local added, removed = list(), list()
    for id in pairs(spec.allocNodes) do if not before[id] then added[#added + 1] = id end end
    for id in pairs(before) do if not spec.allocNodes[id] then removed[#removed + 1] = id end end
    table.sort(added)
    table.sort(removed)
    writeSpec(xml, spec)
    return added, removed
end

local function describe(query)
    local tab = assert(build.calcsTab)
    local main = assert(tab.mainOutput, "Missing PoB2 MAIN output")
    local actor = tab.mainEnv.player
    local result, notes, blocking = dict(), list(), list()
    for key, value in pairs(main) do if type(key) == "string" then result[key] = scalar(value) end end
    if tab.mainEnv.minion then
        for key, value in pairs(tab.mainEnv.minion.output) do
            if type(key) == "string" then result["Minion." .. key] = scalar(value) end
        end
    end
    for _, warning in ipairs((build.controls.warnings or {}).lines or {}) do
        if type(warning) == "string" then notes[#notes + 1] = warning end
    end
    local out = tab.calcsOutput or {}
    for _, attribute in ipairs({ "Str", "Dex", "Int" }) do
        -- Only the original CALCS environment colour-codes unmet requirements.
        local req = out["Req" .. attribute .. "String"]
        if type(req) == "string" and req:sub(1, #colorCodes.NEGATIVE) == colorCodes.NEGATIVE then
            blocking[#blocking + 1] = attribute .. " ≥ " .. req:sub(#colorCodes.NEGATIVE + 1)
        end
    end
    local skill = actor.mainSkill
    local effect = skill and skill.activeEffect
    local reason = skill and skill.disableReason
    if reason and reason ~= "" then blocking[#blocking + 1] = reason end
    local items = build.itemsTab
    local weapon = items.activeItemSet.useSecondWeaponSet and 2 or 1
    for _, name in ipairs(slots) do
        local entry = items.slots[name]
        local item = entry and items.items[entry.selItemId]
        if item and (not entry.weaponSet or entry.weaponSet == weapon) and item.requirements and
            item.requirements.level and item.requirements.level > build.characterLevel then
            blocking[#blocking + 1] = name .. " · уровень ≥ " .. item.requirements.level
        end
    end
    for _, key in ipairs({ "SpiritUnreserved", "ManaUnreserved", "LifeUnreserved" }) do
        if main[key] and main[key] < 0 then blocking[#blocking + 1] = key .. " < 0" end
    end
    return { Runtime = "0.23.1", Lua = jit.version, Outputs = result, Warnings = notes, Blocking = blocking,
        Skill = effect and tab.calcs.getActiveSkillDisplayName(skill), SkillId = effect and effect.grantedEffect.id,
        BuildLevel = build.characterLevel, Weapon = weapon, Group = build.mainSocketGroup,
        SkillSet = build.skillsTab.activeSkillSetId, ItemSet = items.activeItemSetId,
        Spec = build.treeTab.activeSpec, Tree = build.spec.treeVersion, Config = build.configTab.activeConfigSetId,
        EnemyLevel = tab.mainEnv.enemyLevel, Points = pointCounts(build.spec) }
end

-- Stage 15: build advisor. Every answer comes from the original calculation of a freshly loaded build.
local function children(parent, name)
    local found = {}
    for index, child in ipairs(parent or {}) do
        if type(child) == "table" and child.elem == name then found[#found + 1] = { node = child, index = index } end
    end
    return found
end

local function activeChild(parent, name, activeAttribute)
    local entries = children(parent, name)
    if #entries == 0 then return parent end
    local wanted = (parent.attrib or {})[activeAttribute] or "1"
    for _, entry in ipairs(entries) do
        if (entry.node.attrib or {}).id == wanted then return entry.node end
    end
    return entries[1].node
end

local function editGems(xml, changes)
    local skills = assert(element(xml, "Skills"), "Build has no skills")
    local groups = children(activeChild(skills, "SkillSet", "activeSkillSet"), "Skill")
    local ordered = {}
    for _, change in ipairs(changes) do ordered[#ordered + 1] = change end
    -- Removals run last and from the end, so earlier positions keep their meaning.
    table.sort(ordered, function(a, b)
        if not a.Remove ~= not b.Remove then return not a.Remove end
        if a.Remove then return a.Position > b.Position end
        return a.Position < b.Position
    end)
    for _, change in ipairs(ordered) do
        local group = assert(groups[change.Group], "Unknown socket group").node
        local gems = children(group, "Gem")
        if change.Remove then
            local target = assert(gems[change.Position], "Unknown gem position")
            table.remove(group, target.index)
        else
            local gem = assert(data.gems[change.Key], "Unknown gem " .. tostring(change.Key))
            local attrib = { nameSpec = gem.name, gemId = gem.gameId, variantId = gem.variantId,
                skillId = gem.grantedEffectId, level = tostring(change.Level or gem.naturalMaxLevel or 1),
                quality = tostring(change.Quality or 0), enabled = "true", enableGlobal1 = "true",
                enableGlobal2 = "true", count = "1" }
            local target = gems[change.Position]
            if target then target.node.attrib = attrib
            else group[#group + 1] = { elem = "Gem", attrib = attrib } end
        end
    end
end

local function editConfig(xml, changes)
    local config = ensure(xml, "Config")
    local set = activeChild(config, "ConfigSet", "activeConfigSet")
    for _, change in ipairs(changes) do
        for i = #set, 1, -1 do
            local child = set[i]
            if type(child) == "table" and child.elem == "Input" and (child.attrib or {}).name == change.Name then
                table.remove(set, i)
            end
        end
        if not change.Remove then
            local attrib = { name = change.Name }
            if change.Text then attrib.string = change.Text
            elseif change.Number then attrib.number = tostring(change.Number)
            else attrib.boolean = tostring(change.Flag == true) end
            set[#set + 1] = { elem = "Input", attrib = attrib }
        end
    end
end

local function nonEmpty(values) return type(values) == "table" and values[1] ~= nil end

-- Applies a whole set of changes to the original XML and calculates the result once.
local function applyChanges(original, changes)
    local xml = assert(common.xml.ParseXML(original))[1]
    local notes, added, removed, wanted, before = list(), list(), list(), nil, nil
    if nonEmpty(changes.RemoveNodes) or nonEmpty(changes.Nodes) or nonEmpty(changes.Equipment) then
        loadBuildFromXML(original, "ExileLens advisor base")
        before = selected()
        if nonEmpty(changes.RemoveNodes) or nonEmpty(changes.Nodes) then
            local ok, problem = pcall(function()
                if nonEmpty(changes.RemoveNodes) then
                    local _, gone = applyNodes(xml, build.spec, { Nodes = changes.RemoveNodes, Remove = true })
                    for _, id in ipairs(gone) do removed[#removed + 1] = id end
                end
                if nonEmpty(changes.Nodes) then
                    local ids, choices = {}, {}
                    for i, pick in ipairs(changes.Nodes) do ids[i], choices[i] = pick.Id, pick.Choice or 0 end
                    local new_ = applyNodes(xml, build.spec, { Nodes = ids, Choices = choices })
                    for _, id in ipairs(new_) do added[#added + 1] = id end
                end
            end)
            if not ok then return nil, "passives - " .. tostring(problem) end
        end
        if nonEmpty(changes.Equipment) then
            local reason
            wanted, reason = editEquipment(xml, changes.Equipment, notes)
            if not wanted then return nil, reason end
        end
    end
    if nonEmpty(changes.Gems) then editGems(xml, changes.Gems) end
    if nonEmpty(changes.Config) then editConfig(xml, changes.Config) end
    local candidate = assert(common.xml.ComposeXML(xml))
    loadBuildFromXML(candidate, "ExileLens advisor candidate")
    local result = describe({})
    if wanted then
        local after, cleared = selected(), list()
        for _, name in ipairs(slots) do
            if wanted[name] then
                if after[name] ~= wanted[name] then result.Incompatible = name .. " - PoB2 discarded the item" end
            elseif before[name] ~= 0 and after[name] == 0 then cleared[#cleared + 1] = name end
        end
        result.ClearedSlots = cleared
    end
    for _, id in ipairs(added) do
        if not build.spec.nodes[id].alloc then result.Incompatible = "PoB2 discarded allocated node " .. id end
    end
    for _, id in ipairs(changes.RemoveNodes or {}) do
        if build.spec.nodes[id].alloc then result.Incompatible = "PoB2 restored removed node " .. id end
    end
    local checks = list()
    for i, change in ipairs(changes.Gems or {}) do
        local check = { Group = change.Group, Position = change.Position, Present = false, Applied = false }
        local group = build.skillsTab.socketGroupList[change.Group]
        if not change.Remove and group then
            local gem = group.gemList[change.Position] or group.gemList[#group.gemList]
            local wantedGem = data.gems[change.Key]
            if gem and gem.gemData and wantedGem and gem.gemData.grantedEffectId == wantedGem.grantedEffectId then
                check.Present = true
                check.Message = gem.errMsg
                -- A support counts only when the calculated main skill actually uses it.
                local main = build.calcsTab.mainEnv.player.mainSkill
                for _, effect in ipairs(main and main.effectList or {}) do
                    if effect.grantedEffect == wantedGem.grantedEffect then check.Applied = true end
                end
            end
        else check.Present, check.Applied = true, true end
        checks[i] = check
    end
    result.Xml, result.Added, result.Removed, result.Notes, result.GemChecks = candidate, added, removed, notes, checks
    return result
end

-- Cheap pre-selection: several candidates in one process. Reported values are re-verified in a fresh process.
local function screen(request)
    local results = list()
    for i, changes in ipairs(assert(request.Candidates, "Missing candidates")) do
        local ok, entry = pcall(function()
            local result, reason = applyChanges(request.Xml, changes)
            if not result then return { Incompatible = reason } end
            local outputs = dict()
            for _, key in ipairs(request.Items or {}) do outputs[key] = result.Outputs[key] end
            local applied = true
            for _, check in ipairs(result.GemChecks) do applied = applied and check.Applied end
            return { Outputs = outputs, Blocking = result.Blocking, SkillId = result.SkillId, Applied = applied,
                Points = result.Points, Incompatible = result.Incompatible, Added = result.Added,
                Removed = result.Removed }
        end)
        results[i] = ok and entry or { Error = tostring(entry) }
    end
    return results
end

local function profile(request)
    local tab = build.calcsTab
    local main = tab.mainEnv.player.mainSkill
    local effect = main and main.activeEffect
    local flags = main and (main.skillFlags or (effect and effect.statSet and effect.statSet.skillFlags)) or {}
    local flagNames, typeNames = list(), list()
    for name, value in pairs(flags) do if value and type(name) == "string" then flagNames[#flagNames + 1] = name end end
    for name, value in pairs(SkillType) do
        if main and main.skillTypes and main.skillTypes[value] then typeNames[#typeNames + 1] = name end
    end
    table.sort(flagNames)
    table.sort(typeNames)
    local groups, mainGroup = list(), 0
    for g, group in ipairs(build.skillsTab.socketGroupList) do
        if main and group == main.socketGroup then mainGroup = g end
        local gems = list()
        for i, gem in ipairs(group.gemList) do
            local info = gem.gemData
            local granted = info and info.grantedEffect or gem.grantedEffect
            local applied = false
            for _, used in ipairs(main and group == main.socketGroup and main.effectList or {}) do
                if used.grantedEffect == granted then applied = true end
            end
            gems[i] = { Position = i, Name = info and info.name or gem.nameSpec or "?", Level = gem.level,
                Quality = gem.quality, Enabled = gem.enabled ~= false, Support = not not (granted and granted.support),
                EffectId = granted and granted.id, Applied = applied, Message = gem.errMsg,
                FromItem = not not gem.fromItem, Known = granted ~= nil }
        end
        groups[g] = { Index = g, Label = group.displayLabel, Enabled = group.enabled ~= false,
            SlotEnabled = group.slotEnabled ~= false, FromItem = group.source ~= nil, Gems = gems }
    end
    local supports, seen = list(), {}
    if main then
        local keys = {}
        for key in pairs(data.gems) do keys[#keys + 1] = key end
        table.sort(keys)
        for _, key in ipairs(keys) do
            local gem = data.gems[key]
            local granted = gem.grantedEffect
            if granted and granted.support and not granted.hidden and not granted.unsupported and not seen[granted.id]
                and calcLib.canGrantedEffectSupportActiveSkill(granted, main) then
                seen[granted.id] = true
                supports[#supports + 1] = { Key = key, Name = gem.name, EffectId = granted.id,
                    Tags = gem.tagString or "", Level = gem.naturalMaxLevel or 1, Family = gem.gemFamily,
                    Tier = gem.Tier or 0, Lineage = not not (gem.tags and gem.tags.lineage) }
            end
        end
        table.sort(supports, function(a, b) return a.Name < b.Name end)
    end
    local inputs, known = list(), {}
    for _, option in ipairs(LoadModule("Modules/ConfigOptions")) do
        if option.var then known[option.var] = option end
    end
    local xml = assert(common.xml.ParseXML(request.Xml))[1]
    local config = element(xml, "Config")
    if config then
        for _, entry in ipairs(children(activeChild(config, "ConfigSet", "activeConfigSet"), "Input")) do
            local attrib = entry.node.attrib or {}
            local option = known[attrib.name]
            if attrib.name then
                inputs[#inputs + 1] = { Name = attrib.name, Label = option and option.label or attrib.name,
                    Type = option and option.type, Value = attrib.string or attrib.number or attrib.boolean or "",
                    Known = option ~= nil }
            end
        end
    end
    local bossChoices = list()
    for _, choice in ipairs(known.enemyIsBoss and known.enemyIsBoss.list or {}) do
        bossChoices[#bossChoices + 1] = tostring(choice.val)
    end
    local spec = build.spec
    local keystones, leaves = list(), list()
    for id, node in pairs(spec.allocNodes) do
        if node.type == "Keystone" then keystones[#keystones + 1] = node.dn end
        if node.type ~= "ClassStart" and node.type ~= "AscendClassStart" and node.isFreeAllocate == nil
            and node.depends and #node.depends == 1 and (node.allocMode or 0) == 0 then
            leaves[#leaves + 1] = { Id = id, Name = node.dn, Kind = node.type, Ascendancy = node.ascendancyName }
        end
    end
    table.sort(keystones)
    table.sort(leaves, function(a, b) return a.Id < b.Id end)
    local uniques, equipped = list(), selected()
    for _, name in ipairs(slots) do
        local item = build.itemsTab.items[equipped[name]]
        if item and item.rarity == "UNIQUE" then uniques[#uniques + 1] = name .. " - " .. item.name end
    end
    -- The same limits PoB2 uses for its "too many points" warnings.
    local used, ascUsed, _, _, set1, set2 = spec:CountAllocNodes()
    local extra = tab.mainOutput.ExtraPoints or 0
    local display = (build.controls.pointDisplay or {}).req
    local progress = { Used = used - math.min(set1, set2), Maximum = 99 + (build.maxWeaponSets or 0) + extra,
        Ascendancy = ascUsed, AscendancyMaximum = 8,
        RequiredLevel = tonumber(type(display) == "string" and display:match("Required Level: (%d+)") or nil) or 0 }
    local mainGem = effect and effect.srcInstance and effect.srcInstance.gemData
    return { Progress = progress, SkillTags = mainGem and mainGem.tagString, ClassName = spec.curClassName, Ascendancy = spec.curAscendClassName, Level = build.characterLevel,
        SkillFlags = flagNames, SkillTypes = typeNames, MainGroup = mainGroup, Groups = groups, Supports = supports,
        Config = inputs, BossChoices = bossChoices, Keystones = keystones, Leaves = leaves, Uniques = uniques,
        Weapon1 = tab.mainEnv.player.weaponData1 and tab.mainEnv.player.weaponData1.type,
        HasMinion = tab.mainEnv.minion ~= nil }
end

local function run()
    local request = assert(json.decode(assert(io.read("*a"))))
    assert(type(request.Xml) == "string", "Missing XML")
    dofile("HeadlessWrapper.lua")
    loadBuildFromXML(request.Xml, "ExileLens optimisation")
    assert(build.calcsTab and build.calcsTab.mainOutput, "Invalid build")
    local item
    if request.Item then
        item = new("Item", request.Item)
        assert(item.base and item.type, "PoB2 did not recognise the item base")
    end
    local result
    if request.Operation == "nodes" or request.Operation == "slots" then
        result = describe(request)
        if request.Operation == "nodes" then result.Nodes = inspectNodes(build.spec, request)
        else result.Slots = inspectSlots(assert(item, "Missing item")); result.ItemName = item.name end
        return result
    end
    if request.Operation == "read" or not request.Operation then return describe(request) end
    if request.Operation == "profile" then
        result = describe(request)
        result.Profile = profile(request)
        return result
    end
    if request.Operation == "screen" then
        result = describe(request)
        result.Screened = screen(request)
        return result
    end
    if request.Operation == "modify" then
        local changed, reason = applyChanges(request.Xml, assert(request.Changes, "Missing changes"))
        if changed then return changed end
        loadBuildFromXML(request.Xml, "ExileLens optimisation")
        result = describe(request)
        result.Incompatible = reason
        return result
    end
    if request.Operation == "inspect" then
        result = describe(request)
        result.Inspected = inspectItems(assert(request.Items, "Missing items"))
        return result
    end
    local xml = assert(common.xml.ParseXML(request.Xml))[1]
    local notes, added, removed = list(), list(), list()
    if request.Operation == "item" then editItem(xml, item, request.Slot, notes)
    elseif request.Operation == "passives" then added, removed = applyNodes(xml, build.spec, request)
    elseif request.Operation ~= "equipment" then error("Unknown preview operation") end
    local wanted, before
    if request.Operation == "equipment" then
        before = selected()
        local reason
        wanted, reason = editEquipment(xml, assert(request.Equipment, "Missing equipment"), notes)
        if not wanted then
            -- An impossible pairing is a definite answer, not a runtime failure.
            loadBuildFromXML(request.Xml, "ExileLens optimisation")
            result = describe(request)
            result.Incompatible = reason
            return result
        end
    end
    local candidate = assert(common.xml.ComposeXML(xml))
    loadBuildFromXML(candidate, "ExileLens candidate")
    result = describe(request)
    if item then
        local equipped = build.itemsTab.slots[request.Slot]
        assert(equipped and equipped.selItemId == item.id, "PoB2 discarded the equipment change")
    end
    if wanted then
        local after, cleared = selected(), list()
        for _, name in ipairs(slots) do
            if wanted[name] then
                if after[name] ~= wanted[name] then result.Incompatible = name .. " - PoB2 discarded the item" end
            elseif before[name] ~= 0 and after[name] == 0 then cleared[#cleared + 1] = name end
        end
        result.ClearedSlots = cleared
    end
    for _, id in ipairs(added) do assert(build.spec.nodes[id].alloc, "PoB2 discarded allocated node " .. id) end
    for _, id in ipairs(removed) do assert(not build.spec.nodes[id].alloc, "PoB2 restored removed node " .. id) end
    result.Xml, result.Added, result.Removed, result.Notes = candidate, added, removed, notes
    return result
end

local ok, result = pcall(run)
if not ok then result = { Error = tostring(result) } end
io.write("\nEXILELENS_OPTIMIZER ", assert(json.encode(result)), "\n")
if not ok then os.exit(1) end
