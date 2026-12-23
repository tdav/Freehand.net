using System.Text;
using System.Text.RegularExpressions;

namespace Freehand.Core.Workflows;

public sealed record DirectionChoice(Direction Direction, bool Selected, string Reason, Dictionary<string, string> Rules);

/// <summary>Копия правил для конкретного плана. Восстановление из JSON не зависит от действующего каталога.</summary>
public sealed record SkillSetSnapshot(DirectionChoice[] Choices, Guid[] Included, Guid[] Excluded)
{
    public string Describe()
    {
        var result = new StringBuilder("Базовые навыки · " + string.Join(", ", RoleCatalog.Names));
        for (int i = 0; i < this.Choices.Length; i++)
        {
            var item = this.Choices[i];
            var d = item.Direction;
            result.AppendLine().Append($"{i + 1}. {(item.Selected ? "[+]" : "[-]")} {d.Name} · {d.Scope} · {d.Author} · v{d.Version}")
                .Append($" · {string.Join(", ", d.Roles)} — {item.Reason}");
        }
        return result.ToString();
    }

    public string ForRole(string role) => string.Join("\n\n", this.Choices
        .Where(x => x.Selected && x.Rules.ContainsKey(role)).Select(x => x.Rules[role]));

    public bool SelectionChanged(SkillSetSnapshot previous)
    {
        var old = previous.Choices.Where(c => c.Selected).ToDictionary(c => c.Direction.Id);
        var current = this.Choices.Where(c => c.Selected).ToArray();
        return current.Length != old.Count || current.Any(c => !old.TryGetValue(c.Direction.Id, out var before) ||
            c.Direction.Version != before.Direction.Version || c.Direction.Global != before.Direction.Global ||
            c.Rules.Count != before.Rules.Count || c.Rules.Any(rule => before.Rules.GetValueOrDefault(rule.Key) != rule.Value));
    }
}

public static class DirectionMatcher
{
    private static readonly Dictionary<string, string[]> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["C#"] = ["csharp", "c-sharp", ".cs", ".csproj"],
        ["C++"] = ["cpp", ".cpp", ".hpp", ".vcxproj"],
        ["Python"] = [".py", "pyproject.toml"],
        ["Rust"] = ["cargo.toml", ".rs"],
        ["TypeScript"] = [".ts", ".tsx", "tsconfig.json"],
        ["JavaScript"] = [".js", ".jsx"],
        ["Avalonia"] = [".axaml", "AvaloniaUI"],
        ["исправление ошибки"] = ["исправ", "почин", "ошиб", "дефект", "fix", "bug"],
        ["новая функция"] = ["добав", "созда", "реализ", "implement", "add"],
        ["рефакторинг"] = ["рефактор", "refactor"],
        ["тестирование"] = ["тест", "провер", "test"],
        ["интерфейс"] = ["экран", "форм", "окн", "вёрст", "верст", "UI"],
        ["API"] = ["rest", "http", "grpc", "эндпоинт"]
    };

    internal static SkillSetSnapshot Select(DirectionCatalog catalog, string project, string request,
        SkillSetSnapshot? previous, string? changes)
    {
        // Пересчёт в задаче работает с теми же кандидатами. Изменения каталога вступают в силу со следующей задачи.
        var prior = previous?.Choices.ToDictionary(c => c.Direction.Id);
        var entries = previous?.Choices.Select(c => c.Direction).ToArray()
            ?? catalog.List().Where(x => x.Enabled).Select(x => x.Direction).ToArray();
        var included = previous?.Included.ToHashSet() ?? [];
        var excluded = previous?.Excluded.ToHashSet() ?? [];
        if (!string.IsNullOrWhiteSpace(changes))
        {
            foreach (var change in changes.Split([' ', ',', '\t'], StringSplitOptions.RemoveEmptyEntries))
            {
                if (change.Length < 2 || change[0] is not ('+' or '-'))
                    throw new ArgumentException("Для изменения подбора укажите +номер или -номер.");
                if (!Guid.TryParse(change[1..], out Guid id))
                {
                    if (!int.TryParse(change[1..], out int index) || index <= 0 || index > entries.Length)
                        throw new ArgumentException("В подборе нет такого номера.");
                    id = entries[index - 1].Id;
                }
                if (!entries.Any(x => x.Id == id)) throw new ArgumentException("Дополнение удалено или выключено.");
                if (change[0] == '+') { included.Add(id); excluded.Remove(id); }
                else { excluded.Add(id); included.Remove(id); }
            }
        }

        var projectHints = entries.Length == 0 ? "" : ReadHints(project);
        var items = new List<DirectionChoice>();
        foreach (var meta in entries)
        {
            var (selected, reason) = excluded.Contains(meta.Id) ? (false, "исключено вручную")
                : included.Contains(meta.Id) ? (true, "добавлено вручную")
                : Match(meta, request, projectHints);
            var rules = prior?.GetValueOrDefault(meta.Id)?.Rules;
            if (selected && rules is not { Count: > 0 }) rules = catalog.LoadRules(meta);
            items.Add(new(meta, selected, reason, rules ?? []));
        }
        return new([.. items], [.. included], [.. excluded]);
    }

    private static (bool, string) Match(Direction meta, string request, string hints)
    {
        var matched = new List<string>();
        bool explicitLanguage = new[] { "C#", "C++", "Rust", "Python", "TypeScript", "JavaScript", "Go", "Java", "Kotlin", "Swift" }
            .Any(lang => Mentions(request, lang));
        foreach (var (label, conditions, allowProject) in new[]
        {
            ("язык", meta.Languages, !explicitLanguage),
            ("архитектура", meta.Architectures, true),
            ("задача", meta.Tasks, false)
        })
        {
            if (conditions.Length == 0) continue;
            var term = conditions.FirstOrDefault(term => Mentions(request, term));
            if (term is not null) matched.Add($"{term} в запросе");
            else if (allowProject && conditions.FirstOrDefault(term =>
                !term.Equals("API", StringComparison.OrdinalIgnoreCase) && Mentions(hints, term)) is { } fromProject)
                matched.Add($"{fromProject} в проекте");
            else return (false, $"{label} не совпадает ({string.Join(", ", conditions)})");
        }
        return matched.Count == 0
            ? (true, "любая задача")
            : (true, string.Join(", ", matched));
    }

    private static bool Mentions(string text, string term)
    {
        bool Contains(string word, bool prefix = false) => Regex.IsMatch(text,
            (word.StartsWith('.') ? "" : @"(?<![\p{L}\p{N}])") + Regex.Escape(word) + (prefix ? "" : @"(?![\p{L}\p{N}+#])"),
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
        if (Contains(term)) return true;
        return Aliases.TryGetValue(term, out var aliases) && aliases.Any(alias => Contains(alias, alias[0] is >= 'а' and <= 'я'));
    }

    private static string ReadHints(string root)
    {
        if (!Directory.Exists(root)) return "";
        var hints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = true,
            MaxRecursionDepth = 3,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.ReparsePoint
        };
        foreach (var file in Directory.EnumerateFiles(root, "*", options).Take(2000))
        {
            var path = Path.GetRelativePath(root, file);
            if (path.Split(Path.DirectorySeparatorChar).Any(x => x.StartsWith('.') || x is "bin" or "obj" or "node_modules")) continue;
            string ext = Path.GetExtension(file);
            if (ext.Length > 0) hints.Add(ext);
            var name = Path.GetFileName(file);
            if (name is "Cargo.toml" or "pyproject.toml" or "tsconfig.json") hints.Add(name);
            if (name.EndsWith("ViewModel.cs", StringComparison.OrdinalIgnoreCase)) hints.Add("MVVM");
        }
        return string.Join(" ", hints);
    }
}
