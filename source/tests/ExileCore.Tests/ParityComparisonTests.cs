using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

internal static class ParityComparisonTests
{
    private const double Tolerance = 1e-8;
    private record Row(string Fixture, string Path, string Reference, string Subject, string Expected, string Actual,
        double? AbsoluteDifference, double? RelativeDifference, double? AllowedTolerance, string Status, string? Reason);

    internal static int Run(string work, string golden, string catalog, string fixture)
    {
        var goldenOnly = fixture.EndsWith("|golden-only", StringComparison.Ordinal);
        if (goldenOnly) fixture = fixture[..^12];
        using var manifest = JsonDocument.Parse(File.ReadAllText(catalog));
        var fixtures = manifest.RootElement.GetProperty("fixtures").EnumerateArray()
            .Where(x => fixture == "*" || Get(x, "id").GetString() == fixture).ToArray();
        if (fixtures.Length == 0) throw new InvalidDataException("No matching fixture.");
        var rows = new List<Row>();
        var duration = System.Diagnostics.Stopwatch.StartNew();
        foreach (var spec in fixtures)
        {
            var id = spec.GetProperty("id").GetString()!;
            var a = goldenOnly ? default : Read("Desktop", Path.Combine(work, "desktop", id + ".json"), id, rows);
            if (goldenOnly)
                rows.Add(new(id, "Desktop live", "PoB2 Desktop", "", "Live reference", "", null, null, null, "SKIPPED", "Golden-only run."));
            var b = Read("LuaJIT", Path.Combine(work, "direct", id + ".json"), id, rows);
            var c = Read("ExileDock", Path.Combine(work, "subject", id + ".json"), id, rows);
            var g = Read("Golden", Path.Combine(golden, id + ".json"), id, rows);
            if (a.ValueKind == JsonValueKind.Object && b.ValueKind == JsonValueKind.Object)
                Compare(id, "", "PoB2 Desktop", "LuaJIT", a, b, rows);
            if (g.ValueKind == JsonValueKind.Object && b.ValueKind == JsonValueKind.Object)
                Compare(id, "", "Golden Desktop", "LuaJIT", g, b, rows);
            if (b.ValueKind != JsonValueKind.Object || c.ValueKind != JsonValueKind.Object) continue;
            CheckFlag("StableRoundTrip");
            CheckFlag("Immutable");
            void CheckFlag(string field)
            {
                var passed = Get(c, field).ValueKind == JsonValueKind.True;
                rows.Add(new(id, "HubBuild." + field, "Invariant", "ExileDock", "true", passed ? "true" : "false",
                    null, null, null, passed ? "PASS" : "FAIL", passed ? null : "Compare original and exported XML."));
            }
            var main = Get(b, "Main");
            var player = Get(main, "Player");
            var raw = Get(player, "Outputs");
            var expectedContexts = Get(b, "Context");
            var calcs = Get(c, "Calcs");
            foreach (var field in new[] { "MainGroup", "SkillSet", "ItemSet", "TreeSpec", "WeaponSet" })
                Compare(id, "MAIN.Context." + field, "LuaJIT", "ExileDock", Get(expectedContexts, field), Get(Get(c, "Context"), field), rows);
            foreach (var (from, to) in new[] { ("CalcsGroup", "Group"), ("ConfigSet", "ConfigSet"),
                         ("EnemyLevel", "EnemyLevel"), ("CalcsMode", "Mode") })
                Compare(id, "CALCS.Context." + from, "LuaJIT", "ExileDock", Get(expectedContexts, from), Get(calcs, to), rows);
            Compare(id, "MAIN.Player.Skill", "LuaJIT", "ExileDock", Get(player, "Skill"), Get(c, "MainSkill"), rows);
            Compare(id, "MAIN.Player.Outputs", "LuaJIT", "ExileDock", raw, Get(c, "Main"), rows, mainOutput: true);
            if (Get(main, "Minion").ValueKind == JsonValueKind.Object)
                Compare(id, "MAIN.Minion.Outputs", "LuaJIT", "ExileDock", Get(Get(main, "Minion"), "Outputs"), Get(c, "MainMinion"), rows, mainOutput: true);
            var overview = Get(c, "Summary");
            foreach (var stat in overview.EnumerateObject().Where(s => !s.Name.StartsWith("Missing", StringComparison.Ordinal) && s.Name != "CharmLimit"))
                Compare(id, "Overview." + stat.Name, "LuaJIT MAIN", "ExileDock adapter", Get(raw, stat.Name), stat.Value, rows, formatted: true);
            var nativeCalcs = Get(b, "Calcs");
            foreach (var actor in Get(calcs, "Actors").EnumerateArray())
            {
                var key = Get(actor, "Actor").GetString()!;
                var expected = Get(nativeCalcs, key);
                Compare(id, "CALCS." + key + ".Outputs", "LuaJIT", "ExileDock", Get(expected, "Outputs"), Get(actor, "Outputs"), rows, allowExtra: true);
                if (key == "Player") CompareBreakdown(id, expected, actor, rows);
            }
            if (Get(nativeCalcs, "Minion").ValueKind == JsonValueKind.Object && !Get(calcs, "Actors").EnumerateArray()
                    .Any(actor => Get(actor, "Actor").GetString() == "Minion"))
                rows.Add(new(id, "CALCS.Minion", "LuaJIT", "ExileDock", "present", "missing", null, null, null, "FAIL", null));
            Compare(id, "CALCS.Config", "LuaJIT", "ExileDock", Get(b, "Config"), Get(calcs, "Config"), rows);
            Compare(id, "CALCS.FullDpsSkills", "LuaJIT MAIN", "ExileDock", Get(b, "FullDpsSkills"), Get(calcs, "FullDpsSkills"), rows);
            if (Get(spec, "positive").ValueKind == JsonValueKind.String)
            {
                var metric = spec.GetProperty("positive").GetString()!;
                var value = Get(raw, metric);
                var passed = value.ValueKind == JsonValueKind.Number && value.GetDouble() > 0;
                rows.Add(new(id, "Fixture.Positive." + metric, "Fixture intent", "LuaJIT MAIN", ">0", Value(value),
                    null, null, null, passed ? "PASS" : "FAIL", passed ? null : "Fixture does not exercise its named metric."));
            }
        }
        var options = new JsonSerializerOptions { WriteIndented = true };
        var counts = rows.GroupBy(row => row.Status).ToDictionary(group => group.Key, group => group.Count());
        var summary = new { Fixtures = fixtures.Length, Results = rows.Count, DurationMs = duration.Elapsed.TotalMilliseconds, Counts = counts };
        File.WriteAllText(Path.Combine(work, "parity-summary.json"), JsonSerializer.Serialize(summary, options));
        using (var output = File.CreateText(Path.Combine(work, "parity-results.jsonl")))
            foreach (var row in rows) output.WriteLine(JsonSerializer.Serialize(row));
        File.WriteAllText(Path.Combine(work, "parity-differences.json"),
            JsonSerializer.Serialize(rows.Where(row => row.Status is "FAIL" or "ERROR" or "BLOCKED"), options));
        Console.WriteLine(JsonSerializer.Serialize(summary));
        return rows.Any(row => row.Status is "FAIL" or "ERROR" or "BLOCKED") ? 1 : 0;
    }

    private static System.Diagnostics.Stopwatch StopwatchForRun() => System.Diagnostics.Stopwatch.StartNew();

    private static void CompareBreakdown(string id, JsonElement expected, JsonElement actor, List<Row> rows)
    {
        var details = Get(actor, "Details");
        var modifiers = details.EnumerateObject().Where(entry => entry.Name.StartsWith("Attributes/", StringComparison.Ordinal))
            .SelectMany(entry => entry.Value.EnumerateArray()).SelectMany(part => Get(part, "Rows").EnumerateArray())
            .Where(row => Get(row, "ModName").GetString() is "Str" or "Dex" or "Int")
            .Select(row => new
            {
                Name = Get(row, "ModName").GetString(), Source = Get(row, "SourceId").GetString(),
                Type = Get(row, "ModType").GetString(), Value = row.GetProperty("Value"),
            });
        Compare(id, "CALCS.Player.AttributeBreakdown.SourceMods", "LuaJIT", "ExileDock Calcs",
            Get(expected, "SourceMods"), JsonSerializer.SerializeToElement(modifiers), rows);
        var cells = Get(actor, "Sections").EnumerateArray().SelectMany(section => Get(section, "Subsections").EnumerateArray())
            .SelectMany(sub => Get(sub, "Rows").EnumerateArray()).SelectMany(row => Get(row, "Cells").EnumerateArray()).ToArray();
        foreach (var metric in Get(expected, "Lines").EnumerateObject().Where(metric => metric.Name is "TotalEHP" or "PhysicalMaximumHitTaken"))
        {
            var values = cells.Where(cell => Get(cell, "OutputPaths").EnumerateArray().Any(p => p.GetString() == metric.Name))
                .Select(cell => Get(details, Get(cell, "Id").GetString()!)).Where(value => value.ValueKind == JsonValueKind.Array)
                .SelectMany(value => value.EnumerateArray()).SelectMany(part => Get(part, "Lines").EnumerateArray())
                .Select(line => line.GetString()).ToHashSet(StringComparer.Ordinal);
            var absent = metric.Value.EnumerateArray().Select(line => line.GetString()).Where(line => !values.Contains(line)).ToArray();
            rows.Add(new(id, "CALCS.Player.Breakdown." + metric.Name, "LuaJIT", "ExileDock Calcs",
                $"All {metric.Value.GetArrayLength()} original lines", absent.Length == 0 ? "All present" : string.Join(" | ", absent),
                null, null, null, absent.Length == 0 ? "PASS" : "FAIL", null));
        }
    }

    private static JsonElement Read(string source, string path, string id, List<Row> rows)
    {
        if (!File.Exists(path))
        {
            rows.Add(new(id, "Reference", source, "", "Report", "Missing", null, null, null, "BLOCKED", path));
            return default;
        }
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var value = document.RootElement;
            if (value.ValueKind == JsonValueKind.Object && !value.TryGetProperty("Error", out _)) return value.Clone();
            rows.Add(new(id, "Reference", source, "", "Report", Value(Get(value, "Error")), null, null, null, "ERROR", path));
        }
        catch (JsonException ex)
        {
            rows.Add(new(id, "Reference", source, "", "Report", ex.Message, null, null, null, "ERROR", path));
        }
        return default;
    }

    private static void Compare(string id, string path, string reference, string subject, JsonElement expected,
        JsonElement actual, List<Row> rows, bool mainOutput = false, bool allowExtra = false, bool formatted = false)
    {
        if (expected.ValueKind == JsonValueKind.Object && actual.ValueKind == JsonValueKind.Object)
        {
            var keys = expected.EnumerateObject().Select(p => p.Name);
            if (!allowExtra) keys = keys.Union(actual.EnumerateObject().Select(p => p.Name), StringComparer.Ordinal);
            foreach (var key in keys.Order(StringComparer.Ordinal))
                Compare(id, path.Length == 0 ? key : path + "." + key, reference, subject,
                    Get(expected, key), Get(actual, key), rows, mainOutput, allowExtra);
            return;
        }
        if (expected.ValueKind == JsonValueKind.Array && actual.ValueKind == JsonValueKind.Array)
        {
            var x = expected.EnumerateArray().ToArray();
            var y = actual.EnumerateArray().ToArray();
            if (path.EndsWith(".SourceMods", StringComparison.Ordinal))
            {
                x = x.OrderBy(ModifierId, StringComparer.Ordinal).ToArray();
                y = y.OrderBy(ModifierId, StringComparer.Ordinal).ToArray();
            }
            for (var i = 0; i < Math.Max(x.Length, y.Length); i++)
                Compare(id, path + "[" + i + "]", reference, subject, i < x.Length ? x[i] : default, i < y.Length ? y[i] : default, rows);
            return;
        }
        if (mainOutput && actual.ValueKind == JsonValueKind.Undefined && expected.ValueKind == JsonValueKind.String &&
            expected.GetString() is "NaN" or "+Infinity" or "-Infinity")
        {
            rows.Add(new(id, path, reference, subject, Value(expected), "Missing", null, null, null, "UNSUPPORTED",
                "ExileDock Overview adapter skips non-finite metrics; native CALCS tested separately."));
            return;
        }
        var numeric = expected.ValueKind == JsonValueKind.Number && (actual.ValueKind == JsonValueKind.Number ||
            formatted && double.TryParse(Value(actual), NumberStyles.Float, CultureInfo.InvariantCulture, out _));
        if (numeric)
        {
            var x = expected.GetDouble();
            var y = actual.ValueKind == JsonValueKind.Number ? actual.GetDouble() : double.Parse(Value(actual), CultureInfo.InvariantCulture);
            var delta = Math.Abs(x - y);
            var scale = Math.Max(Math.Abs(x), Math.Abs(y));
            var tolerance = path.Contains(".Context.", StringComparison.Ordinal) && double.IsInteger(x) ? 0 :
                Math.Max(Tolerance, Tolerance * scale);
            rows.Add(new(id, path, reference, subject, Value(expected), Value(actual), delta, scale == 0 ? 0 : delta / scale,
                tolerance, delta <= tolerance ? "PASS" : "FAIL", null));
            return;
        }
        var equal = expected.ValueKind == actual.ValueKind && Value(expected) == Value(actual);
        if (!equal && path.EndsWith("Config.customMods", StringComparison.Ordinal) &&
            expected.ValueKind == JsonValueKind.String && actual.ValueKind == JsonValueKind.String)
            equal = expected.GetString()!.ReplaceLineEndings("\n") == actual.GetString()!.ReplaceLineEndings("\n");
        var status = equal && expected.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? "NOT APPLICABLE" : equal ? "PASS" : "FAIL";
        rows.Add(new(id, path, reference, subject, Value(expected), Value(actual), null, null, null, status, null));
    }

    private static string ModifierId(JsonElement row) =>
        string.Join("|", new[] { "Name", "Source", "Type", "Value" }.Select(key => Value(Get(row, key))));

    private static JsonElement Get(JsonElement value, string key) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var field) ? field : default;

    private static string Value(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Undefined => "Missing",
        JsonValueKind.Null => "Null",
        JsonValueKind.String => value.GetString()!,
        _ => value.GetRawText(),
    };
}
