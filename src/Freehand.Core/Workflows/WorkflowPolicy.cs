using System.Text.Json;

namespace Freehand.Core.Workflows;

public record WorkflowStage(int Number, string Name, string Role, int Author);

public static class StagePolicy
{
    private static readonly WorkflowStage[] Sequence =
    [
        new(1, "Предварительный план", "planner", 1),
        new(2, "Интервью", "interviewer", 2),
        new(3, "Исследование", "researcher", 3),
        new(4, "Спецификация", "specifier", 4),
        new(5, "Проверка спецификации", "verifier", 4),
        new(6, "Подробный план", "planner", 6),
        new(7, "Проверка плана", "verifier", 6),
        new(8, "Реализация", "coder", 8),
        new(9, "Проверка результата", "verifier", 8)
    ];

    public static WorkflowStage At(int number) => number is >= 1 and <= 9
        ? Sequence[number - 1] : throw new ArgumentOutOfRangeException(nameof(number));

    public static int Advance(int number, bool approved, bool passed)
    {
        if (!approved || !passed)
            throw new InvalidOperationException("Нужно решение пользователя по проверенной версии.");
        return At(number).Number + 1;
    }

    public static void RequireRole(int stage, string role)
    {
        if (At(stage).Role != role && role != "researcher")
            throw new InvalidOperationException($"Роль {role} недоступна на этапе {stage}.");
    }
}

public record Requirement(string Id, string Decision, string Expected, string Implementation, string Check, string Evidence);
public record Specification(Requirement[] Requirements);
public record WorkItem(string Id, string[] Requirements, string[] DependsOn, string[] Files, string Action,
    string Check, string Expected, string OnFailure);
public record ImplementationPlan(WorkItem[] Tasks);
public record Verification(string Id, string Status, string Expected, string Actual, string Evidence);
public record VerificationReport(Verification[] Checks);
public record FileChange(string Path, string Content);
public record WorkResult(string Summary, FileChange[] Changes);
public record Claim(string Statement, string Version, Source[] Sources, string Limits);
public record Source(string Url, string Origin, string Date, string Version, string Finding, bool Contradicts = false);
public record ResearchReport(Claim[] Claims);

public static class WorkflowDocument
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };

    public static string Encode<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T Parse<T>(string text)
    {
        int start = text.IndexOf('{'), end = text.LastIndexOf('}');
        if (start < 0 || end <= start)
            throw new InvalidDataException("Модель не вернула документ JSON. Повторите этап.");
        return JsonSerializer.Deserialize<T>(text[start..(end + 1)], Options)
            ?? throw new InvalidDataException("Документ пуст.");
    }
}

public static class TraceabilityValidator
{
    public static void Validate(Specification spec)
    {
        Require(spec.Requirements.Length > 0, "Нет требований.");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in spec.Requirements)
        {
            Require(r is not null && Filled(r.Id, r.Decision, r.Expected, r.Implementation, r.Check, r.Evidence)
                && seen.Add(r.Id), "Для каждого требования нужны уникальный номер, решение, результат, реализация и проверка.");
        }
    }

    public static void Validate(ImplementationPlan plan, Specification spec)
    {
        Validate(spec);
        var required = spec.Requirements.Select(r => r.Id).ToHashSet();
        var ids = new HashSet<string>();
        foreach (var item in plan.Tasks)
        {
            Require(item is not null && Filled(item.Id, item.Action, item.Check, item.Expected, item.OnFailure)
                && ids.Add(item.Id) && item.Requirements.Length > 0 && item.Requirements.All(required.Contains)
                && item.Files.All(p => !string.IsNullOrWhiteSpace(p)) && item.DependsOn.All(d => !string.IsNullOrWhiteSpace(d)),
                "Для каждого шага нужны уникальный номер, реальные требования, действие, проверка, результат и реакция на сбой.");
        }
        Require(required.SetEquals(plan.Tasks.SelectMany(t => t.Requirements)), "Есть требования без шагов реализации.");
        var done = new HashSet<string>();
        while (done.Count != ids.Count)
        {
            var ready = plan.Tasks.Where(t => !done.Contains(t.Id) && t.DependsOn.All(done.Contains)).ToList();
            Require(ready.Count > 0, "Цикл или неизвестная зависимость в плане.");
            done.UnionWith(ready.Select(t => t.Id));
        }
    }

    public static bool Passed(VerificationReport report, Specification spec)
    {
        var checks = report.Checks;
        Require(checks.All(c => c is not null && Filled(c.Id, c.Status, c.Expected, c.Actual, c.Evidence)
            && c.Status is "Пройдено" or "Нарушено" or "Не проверено"), "В отчёте отсутствуют статус или доказательства.");
        return spec.Requirements.All(r => checks.Any(c => c.Id == r.Id)) && checks.All(c => c.Status == "Пройдено");
    }

    private static bool Filled(params string[] fields) => !fields.Any(string.IsNullOrWhiteSpace);
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }
}

/// <summary>Храним отдельно от вывода поиска только прочитанные материалы.</summary>
public static class EvidenceLedger
{
    // Fragments and tracking parameters do not make another publication independent.
    private static string Canonical(string key)
    {
        if (!Uri.TryCreate(key, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https"))
            return key.Trim().TrimEnd('/');
        var query = url.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => !p.StartsWith("utm_", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal);
        var host = url.IdnHost.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? url.IdnHost[4..] : url.IdnHost;
        return host + url.AbsolutePath.TrimEnd('/') + "?" + string.Join("&", query);
    }

    public static string Describe(Claim claim, IReadOnlySet<string> read)
    {
        var sources = claim.Sources.Where(s => read.Contains(s.Url) && !string.IsNullOrWhiteSpace(s.Origin)
            && !string.IsNullOrWhiteSpace(s.Finding) && !string.IsNullOrWhiteSpace(s.Date)
            && s.Version.Equals(claim.Version, StringComparison.OrdinalIgnoreCase)).ToList();
        var distinct = sources.Where(s => !s.Contradicts).DistinctBy(s => Canonical(s.Url), StringComparer.OrdinalIgnoreCase)
            .DistinctBy(s => Canonical(s.Origin), StringComparer.OrdinalIgnoreCase).Count();
        var label = sources.Any(s => s.Contradicts) ? "противоречие" : distinct switch
        {
            >= 3 => "цель достигнута",
            >= 1 => "частичное подтверждение",
            _ => "нет подтверждений"
        };
        return $"{claim.Statement} ({claim.Version}) — {label}. Независимых источников: {distinct}. " +
               $"Отброшено непрочитанных или неприменимых: {claim.Sources.Length - sources.Count}. {claim.Limits}\n" +
            string.Join('\n', sources.Select(s => $"{(s.Contradicts ? "Противоречие · " : "")}{s.Url} · {s.Origin} · {s.Date} · {s.Finding}"));
    }
}
