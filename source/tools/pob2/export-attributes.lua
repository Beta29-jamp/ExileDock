-- Run with the bundled LuaJIT and dkjson. Argument 1 is the PoB2 src directory.
local json = require("dkjson")
local export = {}
for _, version in ipairs({"0_1", "0_2", "0_3", "0_4", "0_5"}) do
    local tree = dofile(arg[1] .. "/TreeData/" .. version .. "/tree.lua")
    local nodes = {}
    for id, node in pairs(tree.nodes) do
        if node.isAttribute and node.options and #node.options == 3 then
            local options = {}
            for index, option in ipairs(node.options) do
                options[index] = { Name = option.name, Icon = option.icon, Stats = option.stats }
            end
            nodes[tostring(id)] = options
        end
    end
    export[version] = nodes
end
io.write(assert(json.encode(export)))
