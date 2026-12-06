using System.Text;
using System.Text.Json;
using ExileCore.Core.Localization;

// Developer tool for the game language packs.
//   request  <request.json>                                       what extract_game_files.py has to extract
//   build    <extraction> <schema.min.json> <pack> [treeVersion]  build, verify and install a ru-RU pack
//   validate <pack>                                               checksums, schema, completeness
//   coverage <pack> <report folder>                               coverage and missing translation reports
//   compare  <old pack> <new pack> <report.md>                    new, removed and changed texts between two builds
//   translate <pack> <scope.csd> <line>...                        translate English stat lines

Console.OutputEncoding = Encoding.UTF8;
try
{
    switch (args)
    {
        case ["request", var target]:
            File.WriteAllText(target, LanguagePackBuilder.ExtractionRequest());
            return 0;
        case ["build", var extraction, var schema, var output, .. var rest]:
        {
            var report = LanguagePackBuilder.Build(extraction, schema, output, rest.Length > 0 ? rest[0] : "0_5");
            Console.WriteLine($"{report.Folder}: {report.Manifest.GameVersion}, content {report.Manifest.ContentVersion}");
            foreach (var (name, c) in report.Manifest.Coverage)
                Console.WriteLine($"  {name,-18} {c.Total,7}  official {c.Official,7}  same {c.SameAsEnglish,6}  missing {c.Missing,6}  {c.Percent,6:0.00}%");
            foreach (var warning in report.Manifest.Warnings) Console.WriteLine("warning: " + warning);
            Reports.Write(report.Folder + ".reports", report.Manifest, report.Missing);
            return 0;
        }
        case ["validate", var folder]:
        {
            var pack = LanguagePack.TryLoad(folder, out var problem);
            if (pack is null) { Console.WriteLine("INVALID: " + problem); return 1; }
            foreach (var category in GameCategory.All) _ = pack.Entries(category).Count;
            Console.WriteLine($"VALID {pack.Manifest.Language} {pack.Manifest.GameVersion} content {pack.Manifest.ContentVersion}, stat files {pack.StatFiles.Count}");
            return 0;
        }
        case ["coverage", var folder, var output]:
        {
            var pack = LanguagePack.TryLoad(folder, out var problem) ?? throw new InvalidDataException(problem);
            var missing = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var category in GameCategory.All)
                missing[category] = pack.Entries(category)
                    .Where(e => category == GameCategory.Flavour ? e.TextEn is not null && e.TextRu is null : e.En.Length > 0 && e.Ru.Length == 0)
                    .Select(e => $"{e.Id}: {(category == GameCategory.Flavour ? e.TextEn : e.En)}").ToList();
            Reports.Write(output, pack.Manifest, missing);
            return 0;
        }
        case ["compare", var before, var after, var output]:
            Reports.Compare(LanguagePack.TryLoad(before, out var p1) ?? throw new InvalidDataException(p1),
                LanguagePack.TryLoad(after, out var p2) ?? throw new InvalidDataException(p2), output);
            return 0;
        // Translates every English text of the official trade stat catalogue and compares it with the official Russian one.
        case ["audit-trade", var folder, var english, var russian, var output]:
        {
            var pack = LanguagePack.TryLoad(folder, out var problem) ?? throw new InvalidDataException(problem);
            TradeAudit.Run(pack, english, russian, output);
            return 0;
        }
        // Every node of a passive tree export: translated names, exact client descriptions, lines left in English.
        case ["audit-tree", var folder, var tree, var output]:
        {
            var pack = LanguagePack.TryLoad(folder, out var problem) ?? throw new InvalidDataException(problem);
            TreeAudit.Run(pack, tree, output);
            return 0;
        }
        case ["translate", var folder, var file, .. var lines]:
        {
            var pack = LanguagePack.TryLoad(folder, out var problem) ?? throw new InvalidDataException(problem);
            // "item": an item modifier exactly as the application shows it, with its fallback wording files.
            if (file == "item")
            {
                var game = new GameText(pack);
                foreach (var line in lines)
                {
                    var asked = line.Replace("\\n", "\n");
                    var single = asked.Contains('\n') ? null : game.Line(asked, StatContext.Item);
                    var text = single?.Text ?? game.Block(asked, StatContext.Item);
                    // A block counts as translated only when none of its lines stayed in English.
                    var done = single?.Translated ?? !text.Split('\n').Intersect(asked.Split('\n')).Any();
                    var status = done ? "Translated" : single?.Ambiguous == true ? "Ambiguous" : "NotFound";
                    Console.WriteLine($"{line}  →  {status} {(done ? text : "")}  []");
                }
                return 0;
            }
            var translator = new StatTranslator(StatScope.Of("data/statdescriptions/" + file, pack.StatFiles));
            foreach (var line in lines)
            {
                var result = translator.Translate(line.Replace("\\n", "\n"));
                Console.WriteLine($"{line}  →  {result.Status} {result.Text}{string.Join(" | ", result.Alternatives)}  [{string.Join(",", result.Stats)}]");
                if (result.Status == LineStatus.Ambiguous)
                    foreach (var (text, stats) in translator.Candidates(line.Replace("\\n", "\n"))) Console.WriteLine($"      {text}  [{string.Join(",", stats)}]");
            }
            return 0;
        }
        default:
            Console.WriteLine("request | build | validate | coverage | compare | translate (see the source header)");
            return 2;
    }
}
catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
{
    Console.Error.WriteLine("ERROR: " + ex.Message);
    return 1;
}

internal static class TradeAudit
{
    internal static void Run(LanguagePack pack, string english, string russian, string output)
    {
        static Dictionary<string, (string Group, string Text)> Read(string path)
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(path));
            var result = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
            foreach (var group in document.RootElement.GetProperty("result").EnumerateArray())
                foreach (var entry in group.GetProperty("entries").EnumerateArray())
                    result.TryAdd(entry.GetProperty("id").GetString()!, (group.GetProperty("id").GetString()!, entry.GetProperty("text").GetString()!));
            return result;
        }
        static string Normal(string text) => System.Text.RegularExpressions.Regex.Replace(
            GameMarkup.Plain(text).ToLowerInvariant().Replace('ё', 'е').Replace("+#", "#").Replace("(local)", "").Replace("(на предмете)", ""), @"\s+", " ").Trim().TrimEnd('.');
        var en = Read(english);
        var ru = Read(russian);
        var text_ = new GameText(pack);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        text_.Line("+1 to maximum Life");
        var first = clock.ElapsedMilliseconds;
        var counts = new SortedDictionary<string, int[]>(StringComparer.Ordinal);
        var rows = new List<string>();
        foreach (var (id, (group, text)) in en)
        {
            if (group is "pseudo" or "skill" || !ru.TryGetValue(id, out var official)) continue;
            if (!counts.TryGetValue(group, out var c)) counts[group] = c = new int[5];
            c[0]++;
            var local = text.EndsWith("(Local)", StringComparison.OrdinalIgnoreCase);
            var line = System.Text.RegularExpressions.Regex.Replace(GameMarkup.Plain(text), @"\s*\(Local\)$", "");
            var result = text_.Line(line, StatContext.Item, local);
            if (result.Ambiguous) { c[3]++; rows.Add($"ambiguous\t{group}\t{line}\t\t{official.Text}"); }
            else if (!result.Translated) { c[4]++; rows.Add($"notfound\t{group}\t{line}\t\t{official.Text}"); }
            else if (Normal(result.Text) == Normal(official.Text)) c[1]++;
            else { c[2]++; rows.Add($"differs\t{group}\t{line}\t{result.Text}\t{official.Text}"); }
        }
        var report = new StringBuilder("# Сверка переводчика строк с официальным русским каталогом торговой площадки\n\n")
            .Append($"Клиент: {pack.Manifest.GameVersion}. Английский текст каталога переводится по описаниям из клиента и сравнивается с русским текстом того же id.\n\n")
            .Append("| Группа | Строк | Совпало | Отличается | Неоднозначно | Не найдено |\n|---|---:|---:|---:|---:|---:|\n");
        foreach (var (group, c) in counts) report.Append($"| {group} | {c[0]} | {c[1]} | {c[2]} | {c[3]} | {c[4]} |\n");
        var total = Enumerable.Range(0, 5).Select(i => counts.Values.Sum(c => c[i])).ToArray();
        report.Append($"| **всего** | {total[0]} | {total[1]} | {total[2]} | {total[3]} | {total[4]} |\n");
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "trade-audit.md"), report.ToString());
        File.WriteAllText(Path.Combine(output, "trade-audit-rows.tsv"), string.Join("\n", rows));
        Console.WriteLine(report.ToString());
        Console.WriteLine($"first line (templates built): {first} ms; all {total[0]} lines: {clock.ElapsedMilliseconds} ms");
    }
}

internal static class TreeAudit
{
    internal static void Run(LanguagePack pack, string tree, string output)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(tree));
        var text = new GameText(pack);
        int nodes = 0, named = 0, exact = 0, complete = 0, lines = 0, left = 0, withStats = 0;
        var gaps = new List<string>();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        foreach (var property in document.RootElement.GetProperty("nodes").EnumerateObject())
        {
            if (!int.TryParse(property.Name, out var id)) continue;
            var node = property.Value;
            var name = node.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            var stats = node.TryGetProperty("stats", out var st) ? st.EnumerateArray().Select(x => x.GetString() ?? "").ToList() : [];
            if (name.Length == 0 && stats.Count == 0) continue;
            nodes++;
            var result = text.PassiveNode(id, name, stats);
            if (result.NameTranslated || name.Length == 0) named++; else gaps.Add($"name\t{id}\t{name}");
            var shown = stats.SelectMany(s => GameMarkup.Plain(s).Split('\n')).Count(l => l.Length > 0);
            if (shown > 0) withStats++;
            lines += shown;
            left += result.Untranslated;
            if (result.Exact) exact++;
            if (shown > 0 && result.Untranslated == 0) complete++;
            if (result.Untranslated > 0) gaps.Add($"stats\t{id}\t{name}\t{string.Join(" / ", stats.Select(GameMarkup.Plain)).Replace("\n", " / ")}\t=>\t{string.Join(" / ", result.Lines)}");
        }
        var report = $"""
            # Покрытие дерева пассивов

            Клиент: {pack.Manifest.GameVersion} · дерево: {Path.GetFileName(tree)}

            | Показатель | Значение |
            |---|---:|
            | Узлов с названием или свойствами | {nodes} |
            | Названия переведены | {named} ({100.0 * named / Math.Max(1, nodes):0.00}%) |
            | Узлов со свойствами | {withStats} |
            | Описание полностью на русском | {complete} ({100.0 * complete / Math.Max(1, withStats):0.00}%) |
            | из них по строке клиента для этого узла | {exact} |
            | Строк свойств | {lines} |
            | Строк без перевода | {left} |
            """;
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "tree-audit.md"), report);
        File.WriteAllText(Path.Combine(output, "tree-audit-gaps.tsv"), string.Join("\n", gaps));
        Console.WriteLine(report);
        Console.WriteLine($"{clock.ElapsedMilliseconds} ms");
    }
}

internal static class Reports
{
    internal static void Write(string folder, PackManifest manifest, IReadOnlyDictionary<string, List<string>> missing)
    {
        Directory.CreateDirectory(folder);
        var table = new StringBuilder("# Покрытие языкового пакета ru-RU\n\n")
            .Append($"Клиент: {manifest.GameVersion} · дерево: {manifest.TreeVersion} · версия содержимого: {manifest.ContentVersion} · создан: {manifest.GeneratedAt:yyyy-MM-dd HH:mm} UTC\n\n")
            .Append("«Официально» — русский текст из таблиц клиента, отличающийся от английского. «Как в английской» — клиент сам повторяет английский текст.\n\n")
            .Append("| Категория | Записей | Официально | Как в английской | Нет перевода | Покрытие, % |\n|---|---:|---:|---:|---:|---:|\n");
        foreach (var (name, c) in manifest.Coverage)
            table.Append($"| {name} | {c.Total} | {c.Official} | {c.SameAsEnglish} | {c.Missing} | {c.Percent:0.00} |\n");
        if (manifest.Warnings.Count > 0) table.Append("\n## Предупреждения\n\n").Append(string.Join("\n", manifest.Warnings.Select(w => "* " + w))).Append('\n');
        File.WriteAllText(Path.Combine(folder, "coverage.md"), table.ToString());
        var gaps = new StringBuilder("# Нет русского текста в клиенте\n");
        foreach (var (name, list) in missing.Where(m => m.Value.Count > 0))
            gaps.Append($"\n## {name} ({list.Count})\n\n").Append(string.Join("\n", list.Take(2000).Select(l => "* " + l.Replace("\n", " ")))).Append('\n');
        File.WriteAllText(Path.Combine(folder, "missing-translations.md"), gaps.ToString());
    }

    internal static void Compare(LanguagePack before, LanguagePack after, string output)
    {
        var report = new StringBuilder($"# Изменения пакета\n\n{before.Manifest.GameVersion} ({before.Manifest.ContentVersion}) → {after.Manifest.GameVersion} ({after.Manifest.ContentVersion})\n");
        foreach (var category in GameCategory.All)
        {
            static string Content(GameEntry e) => string.Join("\u0001", e.En, e.Ru, e.TextEn, e.TextRu, e.NoteEn, e.NoteRu,
                e.Stats is null ? "" : string.Join(",", e.Stats.Select(s => s.Stat + "=" + s.Value)));
            var old = before.Entries(category).GroupBy(e => e.Id).ToDictionary(g => g.Key, g => g.First());
            var now = after.Entries(category).GroupBy(e => e.Id).ToDictionary(g => g.Key, g => g.First());
            var added = now.Keys.Except(old.Keys).ToList();
            var removed = old.Keys.Except(now.Keys).ToList();
            var changed = now.Keys.Intersect(old.Keys).Where(k => Content(old[k]) != Content(now[k])).ToList();
            if (added.Count + removed.Count + changed.Count == 0) continue;
            report.Append($"\n## {category}: +{added.Count} −{removed.Count} изменено {changed.Count}\n\n");
            foreach (var id in added.Take(500)) report.Append($"* новое `{id}`: {now[id].En} — {now[id].Ru}\n");
            foreach (var id in removed.Take(500)) report.Append($"* удалено `{id}`: {old[id].En}\n");
            foreach (var id in changed.Take(500)) report.Append($"* изменено `{id}`: {old[id].En} — {old[id].Ru} → {now[id].En} — {now[id].Ru}\n");
        }
        File.WriteAllText(output, report.ToString());
        Console.WriteLine("report: " + output);
    }
}
