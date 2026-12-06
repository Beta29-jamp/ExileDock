using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using ExileCore.Core;

namespace ExileCore.App.Help;

/// <summary>
/// The centralized help repository. Texts live in Help/Content/<culture>/*.json (ru-RU and en-US, embedded into the assembly),
/// never in XAML. Both cultures share the ids, anchors, targets and tutorial ids; only the texts differ.
/// Nothing is read at startup: the files are parsed on the first hover, tutorial or learning-centre visit.
/// </summary>
public sealed class HelpContent
{
    public const string Culture = "ru-RU";
    public const string EnglishCulture = "en-US";
    private static readonly Dictionary<string, Lazy<HelpContent>> Shared = new()
    {
        [Culture] = new(() => Load(typeof(HelpContent).Assembly, Culture)),
        [EnglishCulture] = new(() => Load(typeof(HelpContent).Assembly, EnglishCulture))
    };
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true
    };

    /// <summary>The content of the interface language that is current now.</summary>
    public static HelpContent Instance => For(ExileCore.Core.Localization.UiLanguage.Current);
    public static HelpContent For(string culture) => Shared[Shared.ContainsKey(culture) ? culture : Culture].Value;
    public static bool IsLoaded => Shared.Values.Any(v => v.IsValueCreated);

    /// <summary>The culture of this content: ru-RU or en-US.</summary>
    public string Language { get; private set; } = Culture;

    public IReadOnlyDictionary<string, HelpTopic> Topics { get; }
    public IReadOnlyDictionary<string, Tutorial> Tutorials { get; }
    public IReadOnlyList<GlossaryTerm> Glossary { get; }
    /// <summary>Content files by name, kept for validation and reports.</summary>
    public IReadOnlyDictionary<string, HelpFile> Files { get; }
    /// <summary>Problems found while reading (duplicate ids, unreadable files); empty for valid content.</summary>
    public IReadOnlyList<string> LoadErrors { get; }

    private HelpContent(Dictionary<string, HelpFile> files, List<string> errors, string language = Culture)
    {
        Language = language;
        Files = files;
        var topics = new Dictionary<string, HelpTopic>(StringComparer.Ordinal);
        var tutorials = new Dictionary<string, Tutorial>(StringComparer.Ordinal);
        var glossary = new List<GlossaryTerm>();
        foreach (var (name, file) in files.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            foreach (var topic in file.Topics)
            {
                if (string.IsNullOrEmpty(topic.Section)) topic.Section = file.Section;
                topic.Anchor ??= topic.Id;
                if (!topics.TryAdd(topic.Id, topic)) errors.Add($"{name}: повтор подсказки {topic.Id}");
            }
            foreach (var tutorial in file.Tutorials)
                if (!tutorials.TryAdd(tutorial.Id, tutorial)) errors.Add($"{name}: повтор сценария {tutorial.Id}");
            glossary.AddRange(file.Terms);
        }
        Topics = topics;
        Tutorials = tutorials;
        Glossary = glossary;
        LoadErrors = errors;
    }

    public static HelpContent Load(Assembly assembly, string culture = Culture)
    {
        var prefix = "ExileCore.Help." + culture + ".";
        var files = new Dictionary<string, HelpFile>(StringComparer.Ordinal);
        var errors = new List<string>();
        foreach (var resource in assembly.GetManifestResourceNames().Where(n => n.StartsWith(prefix, StringComparison.Ordinal)))
        {
            var name = resource[prefix.Length..^".json".Length];
            try
            {
                using var stream = assembly.GetManifestResourceStream(resource)!;
                files[name] = JsonSerializer.Deserialize<HelpFile>(stream, Options) ?? new HelpFile();
            }
            catch (JsonException ex)
            {
                errors.Add($"{name}: {ex.Message}");
                AppPaths.Log($"help content {name}: {ex.Message}");
            }
        }
        return new HelpContent(files, errors, culture);
    }

    /// <summary>Reads content files straight from a folder (tests and the content report).</summary>
    public static HelpContent LoadFolder(string folder, string culture = Culture)
    {
        var files = new Dictionary<string, HelpFile>(StringComparer.Ordinal);
        var errors = new List<string>();
        foreach (var path in Directory.EnumerateFiles(folder, "*.json"))
        {
            try { files[Path.GetFileNameWithoutExtension(path)] = JsonSerializer.Deserialize<HelpFile>(File.ReadAllText(path), Options) ?? new(); }
            catch (JsonException ex) { errors.Add($"{Path.GetFileName(path)}: {ex.Message}"); }
        }
        return new HelpContent(files, errors, culture);
    }

    public HelpTopic? Topic(string? id) => id is not null && Topics.TryGetValue(id, out var topic) ? topic : null;
    public Tutorial? Tutorial(string? id) => id is not null && Tutorials.TryGetValue(id, out var tutorial) ? tutorial : null;

    /// <summary>The welcome presentation of a navigation target, if the content defines one.</summary>
    public Tutorial? Welcome(string target) =>
        Tutorials.Values.FirstOrDefault(t => t.Kind == TutorialKind.Welcome && t.Target == target);

    /// <summary>The tutorials that run on a navigation target: the welcome first, then the tours.</summary>
    public IEnumerable<Tutorial> ForTarget(string target) =>
        Tutorials.Values.Where(t => t.Target == target).OrderBy(t => t.Kind).ThenBy(t => t.Id, StringComparer.Ordinal);

    /// <summary>Russian and English search over the glossary: name, aliases and text.</summary>
    public IEnumerable<GlossaryTerm> SearchGlossary(string? query)
    {
        var text = query?.Trim() ?? "";
        string Name(GlossaryTerm t) => Language == EnglishCulture ? t.En : t.Ru;
        if (text.Length == 0) return Glossary.OrderBy(Name, StringComparer.CurrentCultureIgnoreCase);
        bool Has(string? value) => value?.Contains(text, StringComparison.CurrentCultureIgnoreCase) == true;
        return Glossary
            .Select(t => (Term: t, Rank: Has(t.Ru) || Has(t.En) || t.Aliases.Any(Has) ? 0 : Has(t.Text) ? 1 : 2))
            .Where(x => x.Rank < 2)
            .OrderBy(x => x.Rank).ThenBy(x => Name(x.Term), StringComparer.CurrentCultureIgnoreCase)
            .Select(x => x.Term);
    }

    // ---- Validation (HelpCoverageValidator) -----------------------------------------------------------------

    private static readonly Regex Cyrillic = new(@"\p{IsCyrillic}", RegexOptions.Compiled);
    // "Русский" — the name of a language is written in its own words in every language.
    private static readonly Regex AllowedRussianNames = new(@"^[^\p{IsCyrillic}]*(?:Русский[^\p{IsCyrillic}]*)+$", RegexOptions.Compiled);
    // Formal "вы" imperatives: the tutorials talk to the user as "ты" everywhere.
    private static readonly Regex Formal = new(
        @"(?<![\p{L}])(Нажмите|Выберите|Введите|Вставьте|Укажите|Откройте|Скопируйте|Проверьте|Перейдите|Используйте|Добавьте|Дождитесь|Сохраните|Посмотрите|Запустите|Включите|Выключите|Наведите|вам|Вам|ваш[а-я]*|Ваш[а-я]*)(?![\p{L}])",
        RegexOptions.Compiled);

    /// <summary>Checks ids, references, empty texts, Russian text and the "ты" form. Returns human-readable problems.</summary>
    public List<string> Validate(ISet<string>? knownAnchors = null, ISet<string>? knownTargets = null)
    {
        var problems = new List<string>(LoadErrors);
        void Text(string where, string? value, bool required, bool russian = true)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                if (required) problems.Add($"{where}: пустой текст");
                return;
            }
            var english = Language == EnglishCulture;
            if (english)
            {
                // The English content must be English: Russian words are allowed only in quotes of Russian names of the interface.
                if (Cyrillic.IsMatch(value) && !AllowedRussianNames.IsMatch(value)) problems.Add($"{where}: Russian text in the English content");
            }
            else
            {
                if (russian && !Cyrillic.IsMatch(value)) problems.Add($"{where}: нет русского текста");
                if (Formal.Match(value) is { Success: true } formal) problems.Add($"{where}: обращение на «вы» («{formal.Value}»)");
            }
            if (value.Contains("TODO", StringComparison.OrdinalIgnoreCase) || value.Contains("TBD", StringComparison.Ordinal))
                problems.Add($"{where}: заглушка в тексте");
        }

        foreach (var topic in Topics.Values)
        {
            var where = "подсказка " + topic.Id;
            Text(where + ".title", topic.Title, true, russian: false);
            Text(where + ".what", topic.What, true);
            Text(where + ".example", topic.Example, false, russian: false);
            foreach (var (part, value) in new[] { ("do", topic.Do), ("result", topic.Result),
                         ("mistakes", topic.Mistakes), ("warning", topic.Warning), ("otherwise", topic.Otherwise) })
                Text(where + "." + part, value, false);
            foreach (var related in topic.Related.Where(r => !Topics.ContainsKey(r)))
                problems.Add($"{where}: ссылка на несуществующую подсказку {related}");
            if (topic.Tutorial is { } tutorial && !Tutorials.ContainsKey(tutorial))
                problems.Add($"{where}: ссылка на несуществующий сценарий {tutorial}");
            if (topic.When is { } when && !HelpConditions.IsKnown(when)) problems.Add($"{where}: неизвестное условие {when}");
            if (knownTargets is not null && !knownTargets.Contains(topic.Section)) problems.Add($"{where}: неизвестный раздел {topic.Section}");
        }

        foreach (var tutorial in Tutorials.Values)
        {
            var where = "сценарий " + tutorial.Id;
            Text(where + ".title", tutorial.Title, true, russian: false);
            if (tutorial.Steps.Count == 0) problems.Add($"{where}: нет шагов");
            if (tutorial.Kind == TutorialKind.Welcome && tutorial.Steps.Count > 7) problems.Add($"{where}: больше 7 слайдов");
            if (tutorial.Next is { } next && !Tutorials.ContainsKey(next)) problems.Add($"{where}: следующий сценарий {next} не найден");
            if (tutorial.Requires is { } requires && !HelpConditions.IsKnown(requires)) problems.Add($"{where}: неизвестное условие {requires}");
            if (tutorial.Requires is not null) Text(where + ".requiresText", tutorial.RequiresText, true);
            if (knownTargets is not null && !knownTargets.Contains(tutorial.Target)) problems.Add($"{where}: неизвестный раздел {tutorial.Target}");
            for (var i = 0; i < tutorial.Steps.Count; i++)
            {
                var step = tutorial.Steps[i];
                var stepWhere = $"{where} шаг {i + 1}";
                Text(stepWhere + ".title", step.Title, true, russian: false);
                Text(stepWhere + ".text", step.Text, true);
                Text(stepWhere + ".example", step.Example, false, russian: false);
                Text(stepWhere + ".result", step.Result, false);
                Text(stepWhere + ".tip", step.Tip, false);
                Text(stepWhere + ".otherwise", step.Otherwise, step.When is not null);
                if (step.When is { } when && !HelpConditions.IsKnown(when)) problems.Add($"{stepWhere}: неизвестное условие {when}");
                if (step.Anchor is { } anchor && knownAnchors is not null && !knownAnchors.Contains(anchor))
                    problems.Add($"{stepWhere}: якорь {anchor} не найден в интерфейсе");
                if (step.Target is { } target && knownTargets is not null && !knownTargets.Contains(target))
                    problems.Add($"{stepWhere}: неизвестный раздел {target}");
                if (step.Type is StepType.Click or StepType.Input or StepType.Select && step.Anchor is null)
                    problems.Add($"{stepWhere}: интерактивный шаг без якоря");
            }
        }

        var names = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
        foreach (var term in Glossary)
        {
            Text("термин " + term.Id, term.Text, true);
            if (string.IsNullOrWhiteSpace(term.Ru)) problems.Add($"термин {term.Id}: нет русского названия");
            if (Language == EnglishCulture && string.IsNullOrWhiteSpace(term.En)) problems.Add($"term {term.Id}: no English name");
            if (!names.Add(term.Id)) problems.Add($"термин {term.Id}: повтор");
            if (term.Topic is { } topic && !Topics.ContainsKey(topic)) problems.Add($"термин {term.Id}: подсказка {topic} не найдена");
        }
        return problems;
    }
}
