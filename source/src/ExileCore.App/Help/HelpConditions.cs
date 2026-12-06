namespace ExileCore.App.Help;

/// <summary>
/// HelpContextResolver: named facts about the application state that help texts and tutorial steps depend on.
/// Views register a cheap read-only probe; a probe never calculates, loads or changes anything.
/// </summary>
public static class HelpConditions
{
    /// <summary>Every condition content may use, with what it means (shown in the coverage report).</summary>
    public static readonly IReadOnlyDictionary<string, string> Known = new Dictionary<string, string>
    {
        ["build.loaded"] = "открыт билд",
        ["build.calculated"] = "у открытого билда есть результат расчёта PoB2",
        ["build.hasItems"] = "в билде есть хотя бы один предмет",
        ["build.hasSkills"] = "в билде есть группы умений",
        ["build.hasPassives"] = "в билде распределены пассивы",
        ["build.multipleItemSets"] = "в билде несколько наборов экипировки",
        ["tree.ready"] = "дерево пассивов загружено",
        ["tree.gpu"] = "дерево рисует аппаратный рендерер Direct3D 11",
        ["trade.hasQueue"] = "в очереди умного поиска есть предметы",
        ["trade.hasResults"] = "умный поиск уже рассчитал предложения",
        ["gear.hasCandidates"] = "в Gear Optimizer добавлены кандидаты",
        ["gear.hasPlans"] = "Gear Optimizer нашёл варианты",
        ["optimizer.hasResults"] = "оптимизатор пассивов и атрибутов вернул кандидатов",
        ["craft.ready"] = "данные крафта загружены",
        ["advisor.hasRecord"] = "Советник уже выполнил анализ",
        ["updates.checked"] = "каталог обновлений уже проверялся",
        ["diagnostics.loaded"] = "открыт файл результатов проверки",
        ["price.hasItem"] = "в прайс-чеке есть проверенный предмет",
        ["log.found"] = "файл Client.txt найден"
    };

    private static readonly Dictionary<string, Func<bool>> Probes = new(StringComparer.Ordinal);

    public static bool IsKnown(string expression) => Known.ContainsKey(expression.TrimStart('!'));

    /// <summary>Registers (or replaces) the probe of a condition. Probes must be cheap and side-effect free.</summary>
    public static void Register(string name, Func<bool> probe)
    {
        if (!Known.ContainsKey(name)) throw new ArgumentException("Unknown help condition " + name, nameof(name));
        Probes[name] = probe;
    }

    /// <summary>Registers a probe on a view without keeping the view alive (the probe reports "unknown" once it is gone).</summary>
    public static void Register<T>(string name, T owner, Func<T, bool> probe) where T : class
    {
        var reference = new WeakReference<T>(owner);
        Register(name, () => reference.TryGetTarget(out var target) ? probe(target) : throw new InvalidOperationException("gone"));
    }

    /// <summary>Evaluates "name" or "!name". Null means the state is unknown (its view was never opened).</summary>
    public static bool? Evaluate(string? expression)
    {
        if (string.IsNullOrWhiteSpace(expression)) return true;
        var negate = expression.StartsWith('!');
        var name = negate ? expression[1..] : expression;
        if (!Probes.TryGetValue(name, out var probe)) return null;
        bool value;
        try { value = probe(); }
        catch (InvalidOperationException) { return null; }
        return negate ? !value : value;
    }

    /// <summary>True unless the condition is known to be false.</summary>
    public static bool Holds(string? expression) => Evaluate(expression) != false;
}
