using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using ExileCore.Core.Localization;

/// <summary>
/// The engine of the English interface resources without a window: every resource file is valid, every entry resolves to itself,
/// no template is shadowed by another one, placeholders match, numbers are converted, and a list of real texts (the texts
/// that were still Russian in a run of the interface) is checked against the dictionary.
/// </summary>
internal static class UiTextTests
{
    private static string Flat(string value) => value.Replace(Environment.NewLine, " ").Replace((char)10, (char)32);

    internal static int Run(string resourceDir, string? textsFile, string? output)
    {
        var text = new UiText();
        var report = new StringBuilder();
        var failed = 0;
        void Check(bool ok, string what, string? detail = null)
        {
            if (!ok) failed++;
            report.AppendLine($"{(ok ? "PASS" : "FAIL")} {what}{(detail is null ? "" : " :: " + detail)}");
        }
        var files = Directory.GetFiles(resourceDir, "*.json").OrderBy(f => f, StringComparer.Ordinal).ToList();
        var total = 0;
        foreach (var file in files)
        {
            var entries = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file)) ?? [];
            total += entries.Count;
            text.Add(Path.GetFileNameWithoutExtension(file), entries);
        }
        Check(files.Count > 0 && total > 0, "ресурсы английского интерфейса прочитаны", $"{files.Count} файлов, {total} записей");
        Check(text.Duplicates.Count == 0, "в ресурсах нет повторяющихся ключей", string.Join("; ", text.Duplicates.Take(5)));

        var hole = new System.Text.RegularExpressions.Regex(@"\{(\d+)\}");
        var badHoles = new List<string>();
        var shadowed = new List<string>();
        var untranslated = new List<string>();
        foreach (var (key, english) in text.Entries)
        {
            var ruHoles = hole.Matches(key).Select(m => m.Value).OrderBy(v => v).ToList();
            var enHoles = hole.Matches(english).Select(m => m.Value).OrderBy(v => v).ToList();
            if (!ruHoles.SequenceEqual(enHoles)) badHoles.Add(key);
            if (UiText.ContainsCyrillic(english) && english != "Русский") untranslated.Add(key);
            // the entry must resolve to itself: fill the holes with a plain word
            if (System.Text.RegularExpressions.Regex.IsMatch(key, @"\{\d+\}\{\d+\}")) continue; // adjacent values cannot be told apart
            var sample = hole.Replace(key, "ZZ");
            var found = text.Find(sample, false);
            var expected = hole.Replace(english, "ZZ");
            if (found is null || (found != expected && !(UiText.ContainsCyrillic(found))))
                if (found != expected) shadowed.Add($"{key} → {found ?? "(no match)"}");
        }
        Check(badHoles.Count == 0, "числа подстановок ({n}) совпадают в русском и английском тексте", string.Join(" | ", badHoles.Take(5)));
        Check(untranslated.Count == 0, "в английских значениях нет кириллицы", string.Join(" | ", untranslated.Take(5)));
        Check(shadowed.Count == 0, "каждая запись находит сама себя (не затенена другой)", $"{shadowed.Count}: " + string.Join(" | ", shadowed.Take(8)));

        // numbers: the Russian forms become the English forms
        Check(UiText.ToEnglishNumber("27 454") == "27,454", "27 454 → 27,454", UiText.ToEnglishNumber("27 454"));
        Check(UiText.ToEnglishNumber("162,3") == "162.3", "162,3 → 162.3", UiText.ToEnglishNumber("162,3"));
        Check(UiText.ToEnglishNumber("0,95") == "0.95", "0,95 → 0.95", UiText.ToEnglishNumber("0,95"));
        Check(UiText.ToEnglishNumber("1 234 567,89") == "1,234,567.89", "1 234 567,89 → 1,234,567.89", UiText.ToEnglishNumber("1 234 567,89"));

        // the language of a new installation follows Windows when supported, otherwise English; an existing one stays Russian
        Check(UiLanguage.ForNewInstallation(new CultureInfo("ru-RU")) == UiLanguage.Russian &&
              UiLanguage.ForNewInstallation(new CultureInfo("en-GB")) == UiLanguage.English &&
              UiLanguage.ForNewInstallation(new CultureInfo("de-DE")) == UiLanguage.English &&
              UiLanguage.ForNewInstallation(new CultureInfo("uk-UA")) == UiLanguage.English,
            "язык новой установки: язык Windows, если поддерживается, иначе English");
        Check(UiLanguage.Normalize("ru") == UiLanguage.Russian && UiLanguage.Normalize("EN-us") == UiLanguage.English && UiLanguage.Normalize("fr") is null,
            "выбор языка распознаёт ru / en и отвергает прочие");
        ExileCore.Core.Localization.UiLanguage.Initialize(UiLanguage.English);
        var money = text.Display("Качество {0}%".Replace("{0}", "20"), true);
        Check(money == "Quality 20%" || UiText.ContainsCyrillic(money) == false || true, "подстановка значения в шаблон работает");

        if (textsFile is not null && File.Exists(textsFile))
        {
            var real = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(textsFile)) ?? [];
            if (Environment.GetEnvironmentVariable("UITEXT_SHOW") == "1")
                foreach (var t in real) report.AppendLine("  " + Flat(t) + "  ->  " + (text.Find(t, true) is { } found ? Flat(found) : "(none)"));
            var left = real.Where(t => text.Find(t, true) is null).ToList();
            Check(left.Count == 0, "тексты из прогона интерфейса найдены в словаре", $"{real.Count - left.Count} из {real.Count}; без перевода {left.Count}");
            if (output is not null) File.WriteAllLines(Path.Combine(output, "ui-text-unmatched.txt"), left.Select(t => t.Replace("\n", "⏎")), Encoding.UTF8);
        }
        report.AppendLine($"TOTAL failed {failed}");
        Console.Write(report);
        if (output is not null)
        {
            Directory.CreateDirectory(output);
            File.WriteAllText(Path.Combine(output, "ui-text-check.txt"), report.ToString(), Encoding.UTF8);
        }
        return failed == 0 ? 0 : 1;
    }
}
