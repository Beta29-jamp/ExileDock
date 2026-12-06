using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using ExileCore.Core.Gear;

namespace ExileCore.Core.Advisor;

public enum TrackingState { New, Planned, Done, Rejected }

public sealed record TrackedRecommendation(Recommendation Recommendation, TrackingState State = TrackingState.New);

public sealed record ScenarioRow(string Name, string Description, double? Dps, double? Ehp, string? Note);

/// <summary>One calculated option for the skills, passive or equipment section.</summary>
public sealed record TrialRow(string Section, string Title, string Detail, string Status, Modification? Change);

public static class TrialSections
{
    public const string Skills = "skills";
    public const string Passives = "passives";
    public const string Equipment = "equipment";
}

/// <summary>A saved analysis: what was shown, with the versions it depends on.</summary>
public sealed record AdvisorRecord(string Id, string BuildId, string BuildName, string BaselineHash, string Runtime,
    string DataVersion, DateTimeOffset Created, AdvisorMode Mode, string DpsMetric, string? Skill, AdvisorGoals Goals,
    double? Score, IReadOnlyList<ScorePart> ScoreParts, IReadOnlyList<ArchetypeTag> Archetype,
    IReadOnlyList<BuildIssue> Issues, IReadOnlyList<ScenarioRow> Scenarios, IReadOnlyList<ConfigEffect> ConfigEffects,
    IReadOnlyList<SensitivityProbe> Sensitivity, IReadOnlyList<string> Supports,
    IReadOnlyList<TrackedRecommendation> Recommendations, IReadOnlyList<Roadmap> Roadmaps,
    IReadOnlyList<string> Notes, IReadOnlyList<StageStatus> Stages, AnalysisStats? Stats, string? Title = null)
{
    public IReadOnlyList<TrialRow> Trials { get; init; } = [];
    /// <summary>Key values of the analysed state, as PoB2 calculated them.</summary>
    public IReadOnlyDictionary<string, double> Current { get; init; } = new Dictionary<string, double>();
    public PointFact? Points { get; init; }
    public const int SchemaVersion = 1;
    public int Schema { get; init; } = SchemaVersion;

    public static AdvisorRecord From(AdvisorReport report, string buildId, string buildName, string dataVersion)
    {
        var dps = AdvisorRules.DpsMetric(report.Facts, report.Goals);
        var supports = new List<string>();
        if (report.Supports is { } s)
        {
            supports.Add($"Группа {s.Group}: гнёзд {s.Sockets}, сейчас {(s.Current.Count == 0 ? "нет" : string.Join(", ", s.Current))}. " +
                $"Совместимых по PoB2: {s.Compatible}, проверено сочетаний: {s.SetsChecked}" +
                (s.Exhaustive ? " (все сочетания отобранных камней)." : " (эвристический поиск)."));
            supports.AddRange(s.Sets.Select(x => $"Набор: {string.Join(", ", x.Names)} · {dps} " +
                $"{x.Result.Metric(dps)?.ToString("#,0.##", CultureInfo.CurrentCulture) ?? "—"}" +
                (x.Result.Feasible ? "" : " · нарушает ограничения")));
            supports.AddRange(s.Notes);
        }
        var goals = report.Goals with
        {
            Floors = GearConstraints.Safe(report.Goals.Floors), Retain = GearConstraints.Safe(report.Goals.Retain),
            Ceilings = GearConstraints.Safe(report.Goals.Ceilings)
        };
        var record = new AdvisorRecord(Guid.NewGuid().ToString("N"), buildId, buildName, report.Facts.BaselineHash, report.Facts.Runtime,
            dataVersion, report.Created, report.Mode, dps, report.Facts.Skill, goals, report.Score.Total, report.Score.Parts,
            report.Archetype, report.Issues,
            report.Scenarios.Select(x => new ScenarioRow(x.Scenario.Name, x.Scenario.Description, x.Result?.Metric(dps),
                x.Result?.Metric("TotalEHP"), x.Unsupported ?? x.Result?.Error)).ToArray(),
            report.ConfigEffects, report.Sensitivity, supports,
            report.Recommendations.Take(30).Select(r => new TrackedRecommendation(r)).ToArray(), report.Roadmaps,
            report.Notes, report.Stages, report.Stats);
        string[] shown =
        [
            dps, "CombinedDPS", "TotalDPS", "FullDPS", "TotalDotDPS", "AverageHit", "Speed", "HitChance", "CritChance",
            "CritMultiplier", "TotalEHP", "Life", "EnergyShield", "Armour", "Evasion", "FireResist", "ColdResist",
            "LightningResist", "ChaosResist", "PhysicalMaximumHitTaken", "FireMaximumHitTaken", "ColdMaximumHitTaken",
            "LightningMaximumHitTaken", "ChaosMaximumHitTaken", "Mana", "ManaCost", "ManaPerSecondCost",
            "ManaRegenRecovery", "ManaUnreserved", "SpiritUnreserved", "Str", "Dex", "Int"
        ];
        return record with
        {
            Trials = Rows(report, dps), Points = report.Facts.Profile.Progress,
            Current = shown.Distinct().Where(k => report.Facts.Metric(k).HasValue)
                .ToDictionary(k => k, k => report.Facts.Metric(k)!.Value, StringComparer.Ordinal)
        };
    }

    private static IReadOnlyList<TrialRow> Rows(AdvisorReport report, string dps)
    {
        var rows = new List<TrialRow>();
        string Numbers(EvaluatedCombination result)
        {
            if (result.Evaluation.Error is { } error) return error;
            string Part(string key, string name)
            {
                if (result.Metric(key) is not double after) return $"{name} —";
                var before = report.Facts.Metric(key);
                var percent = before is double b && b != 0 ? $" ({(after - b) / Math.Abs(b) * 100:+0.#;-0.#;0}%)" : "";
                return $"{name} {after.ToString("#,0.##", CultureInfo.CurrentCulture)}{percent}";
            }
            return string.Join(" · ", Part(dps, "Урон"), Part("TotalEHP", "EHP"), Part("ManaCost", "Мана за применение"));
        }
        var supports = report.Supports?.Trials ?? [];
        rows.AddRange(supports.Take(60).Select(t => new TrialRow(TrialSections.Skills,
            $"{t.Option.Name} вместо «{t.Replaces}»", t.Result is { } r ? Numbers(r) : "нет расчёта",
            t.Status switch
            {
                SupportStatus.Effective => "Действует и помогает",
                SupportStatus.NoBenefit => "Совместим, пользы не видно",
                SupportStatus.NotApplied => "PoB2 не применяет",
                _ => "Не поддерживается"
            }, t.Change)));
        rows.AddRange(report.Passives.Take(60).Select(t => new TrialRow(TrialSections.Passives,
            (t.Removal ? "Снять: " : "Взять: ") + t.Name,
            Numbers(t.Result) + (t.Removal ? $" · снимается узлов {-t.Points}" : $" · очков {t.Points}") +
            (t.Limits.Count > 0 ? " · " + string.Join(" ", t.Limits) : ""),
            (t.Ascendancy ? "Восхождение · " : "") + (t.Kind == "Keystone" ? "Ключевой узел" : t.Removal ? "Перераспределение" :
                t.Kind == "Attribute" ? "Характеристика" : "Узел") + (t.Verified ? " · проверен" : ""), t.Change)));
        rows.AddRange(report.Equipment.Take(60).Select(t => new TrialRow(TrialSections.Equipment,
            $"{t.Slot}: {t.Name}", Numbers(t.Result) + (t.Result.Violations.Count > 0
                ? " · " + string.Join(" ", t.Result.Violations) : ""),
            t.Ownership == Ownership.Owned ? "Ваш предмет" : t.Cost is decimal cost ? $"{cost:0.########} бож. сф." : "Без цены",
            AdvisorCombinationEvaluator.Merge(t.Result.Combination))));
        return rows;
    }

    /// <summary>A saved result is current only for the same build state, engine and game data.</summary>
    public IReadOnlyList<string> Staleness(string baselineHash, string runtime, string dataVersion, DateTimeOffset now)
    {
        var reasons = new List<string>();
        if (Schema != SchemaVersion) reasons.Add("Сохранено другой версией формата.");
        if (baselineHash != BaselineHash) reasons.Add("Билд изменился после анализа.");
        if (runtime != Runtime) reasons.Add("Анализ выполнен другой версией PoB2.");
        if (dataVersion != DataVersion) reasons.Add("Изменилась версия игровых данных.");
        if (now - Created > TimeSpan.FromHours(24) && Recommendations.Any(r => r.Recommendation.Cost > 0))
            reasons.Add("Цены старше 24 ч.");
        return reasons;
    }
}

public static class AdvisorExport
{
    public static readonly string[] Formats = ["md", "txt", "json", "csv", "html"];

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string Write(AdvisorRecord record, string format) => format.ToLowerInvariant() switch
    {
        "json" => JsonSerializer.Serialize(record, Json),
        "csv" => Csv(record),
        "html" => Html(record),
        "md" => Markdown(record),
        "txt" => Markdown(record).Replace("### ", "").Replace("## ", "").Replace("# ", "").Replace("**", ""),
        _ => throw new ArgumentException("Неизвестный формат: " + format)
    };

    public static string Markdown(AdvisorRecord record)
    {
        var text = new StringBuilder();
        void Line(string value = "") => text.Append(value).Append('\n');
        Line($"# Build Advisor · {Clean(record.BuildName)}");
        Line();
        Line($"{record.Created:yyyy-MM-dd HH:mm} · режим {record.Mode} · {record.Runtime}");
        Line($"Основное умение: {record.Skill ?? "не определено"} · метрика урона: {record.DpsMetric}");
        Line($"Оценка по вашим целям: {(record.Score is double score ? score.ToString("0") + " / 100" : "N/A")}");
        Line();
        Line("## Архетип");
        foreach (var tag in record.Archetype) Line($"- **{Clean(tag.Name)}** — {Clean(tag.Evidence)}");
        Line();
        Line("## Проблемы");
        if (record.Issues.Count == 0) Line("Не найдены по доступным данным.");
        foreach (var issue in record.Issues)
            Line($"- **{AdvisorNames.Level(issue.Severity)}** {Clean(issue.Title)}. {Clean(issue.Evidence)} " +
                 $"{Clean(issue.Action)} _{AdvisorNames.Status(issue.Status)}_");
        Line();
        Line("## Рекомендации");
        if (record.Recommendations.Count == 0) Line("Расчёт не нашёл изменений, улучшающих билд в заданных пределах.");
        foreach (var tracked in record.Recommendations)
        {
            var r = tracked.Recommendation;
            Line($"### {r.Id} · {Clean(r.Title)}");
            Line($"{r.Category} · {AdvisorNames.Status(r.Status)} · {tracked.State}");
            Line($"Что сделать: {Clean(string.Join("; ", r.Actions))}");
            Line($"Почему: {Clean(r.Reason)}");
            foreach (var delta in r.Deltas) Line("- " + delta);
            Line($"Стоимость: {r.CostNote} Очки: {r.Points} обычных, {r.AscendancyPoints} восхождения, перераспределение {r.Respec}.");
            if (r.Violations.Count > 0) Line("Нарушения: " + Clean(string.Join("; ", r.Violations)));
            if (r.Downsides.Count > 0) Line("Ухудшается: " + string.Join("; ", r.Downsides));
            if (r.Dependencies.Count > 0) Line("Зависимости: " + Clean(string.Join(" ", r.Dependencies)));
            Line($"Риск: {Clean(r.Risk)}. Контекст: {Clean(r.Context)}.");
            Line($"Проверка: {r.StatusReason} {r.HowToVerify}");
            Line();
        }
        Line("## План развития");
        foreach (var plan in record.Roadmaps)
        {
            Line($"### {Clean(plan.Name)}" + (plan.SafeEveryStep ? "" : " · есть небезопасные промежуточные шаги"));
            foreach (var step in plan.Steps)
                Line($"{step.Number}. {Clean(step.Title)}" + (step.Cost > 0 ? $" · {step.Cost:0.########} бож. сф." : "") +
                     (step.Safe ? "" : " · временно нарушает: " + Clean(string.Join("; ", step.Violations))));
            foreach (var warning in plan.Warnings) Line("- " + Clean(warning));
        }
        Line();
        Line("## Сценарии");
        foreach (var s in record.Scenarios)
            Line($"- {Clean(s.Name)}: " + (s.Note ?? $"{record.DpsMetric} {Number(s.Dps)}, EHP {Number(s.Ehp)}") + $" · {Clean(s.Description)}");
        Line();
        Line("## Влияние настроек боя");
        foreach (var c in record.ConfigEffects)
            Line($"- {Clean(c.Label)} = {Clean(c.Value)}: без него {record.DpsMetric} {Number(c.DpsWithout)}, EHP {Number(c.EhpWithout)}. " +
                 "Это не улучшение билда, а зависимость расчёта от условия.");
        Line();
        Line("## Чувствительность (теоретические модификаторы)");
        foreach (var probe in record.Sensitivity)
            Line($"- {probe.Modifier}: урон {Percent(probe.DpsPercent)}, EHP {Percent(probe.EhpPercent)}" +
                 (probe.Note is null ? "" : " · " + probe.Note));
        Line();
        Line("## Камни поддержки");
        foreach (var line in record.Supports) Line("- " + Clean(line));
        Line();
        Line("## Этапы анализа");
        foreach (var stage in record.Stages) Line($"- {stage.Stage}: {stage.State}" + (stage.Message is null ? "" : " — " + Clean(stage.Message)));
        if (record.Stats is { } stats)
            Line($"Расчётов {stats.Calculations} (пакетных {stats.Screened}, общий поиск {stats.GlobalCalculations}), {stats.Seconds:0.0} с.");
        foreach (var note in record.Notes) Line("- " + Clean(note));
        Line();
        Line("Все значения — расчёты PoB2 для указанного состояния билда. Это не гарантия результата в игре.");
        return text.ToString();
    }

    private static string Csv(AdvisorRecord record)
    {
        var text = new StringBuilder("Id;Category;Title;Status;Tracking;CostDivine;Points;Ascendancy;Respec;Score;Metric;Before;After;Violations\r\n");
        foreach (var tracked in record.Recommendations)
        {
            var r = tracked.Recommendation;
            var deltas = r.Deltas.Count == 0 ? [new MetricDelta("", null, null)] : r.Deltas;
            foreach (var delta in deltas)
                text.AppendJoin(';', new[]
                {
                    r.Id, r.Category, r.Title, r.Status.ToString(), tracked.State.ToString(), Invariant((double?)r.Cost),
                    r.Points.ToString(), r.AscendancyPoints.ToString(), r.Respec.ToString(), Invariant(r.Score), delta.Metric,
                    Invariant(delta.Before), Invariant(delta.After), string.Join(" | ", r.Violations)
                }.Select(Cell)).Append("\r\n");
        }
        return text.ToString();

        static string Invariant(double? value) => value?.ToString("0.########", CultureInfo.InvariantCulture) ?? "";
        // Spreadsheet programs execute cells that start with these characters.
        static string Cell(string value) => "\"" + ((value.Length > 0 && "=+@\t\r".Contains(value[0]) ||
            value.StartsWith('-') && !double.TryParse(value, CultureInfo.InvariantCulture, out _) ? "'" : "") + value)
            .Replace("\"", "\"\"") + "\"";
    }

    private static string Html(AdvisorRecord record)
    {
        var body = new StringBuilder();
        var list = false;
        foreach (var line in Markdown(record).Split('\n'))
        {
            var bullet = line.StartsWith("- ", StringComparison.Ordinal);
            if (list && !bullet) { body.Append("</ul>"); list = false; }
            var heading = line.TakeWhile(c => c == '#').Count();
            // Everything is encoded, so build and item names cannot add markup.
            var content = WebUtility.HtmlEncode(line.TrimStart('#', ' ').Replace("**", ""));
            if (heading > 0) body.Append($"<h{heading}>{content}</h{heading}>");
            else if (bullet)
            {
                if (!list) { body.Append("<ul>"); list = true; }
                body.Append($"<li>{WebUtility.HtmlEncode(line[2..].Replace("**", ""))}</li>");
            }
            else if (content.Length > 0) body.Append($"<p>{content}</p>");
        }
        if (list) body.Append("</ul>");
        return "<!doctype html><html lang=\"ru\"><head><meta charset=\"utf-8\">" +
               "<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'\">" +
               "<title>Build Advisor</title><style>body{background:#14110e;color:#d9cbb0;font:15px/1.5 Segoe UI,sans-serif;" +
               "max-width:900px;margin:24px auto;padding:0 16px}h1,h2,h3{color:#d8a657}</style></head><body>" +
               body + "</body></html>";
    }

    private static string Clean(string value) => value.ReplaceLineEndings(" ");
    private static string Number(double? value) => value?.ToString("#,0.##", CultureInfo.CurrentCulture) ?? "—";
    private static string Percent(double? value) =>
        value is double v ? v.ToString("+0.##;-0.##;0", CultureInfo.CurrentCulture) + "%" : "—";
}
