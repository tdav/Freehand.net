using System.Text.Json.Serialization;

namespace Freehand.Core.Workflows;

/// <summary>Любое из указанных значений родительского ответа включает ветвь. Пустой список означает зависимость от самого ответа.</summary>
public sealed record QuestionCondition(string Key, string[] AnyOf);

public sealed record QuestionNode(string Key, string Text)
{
    public string[] Options { get; init; } = [];
    public QuestionCondition[] When { get; init; } = [];
    public bool Required { get; init; } = true;
    public int Priority { get; init; }
    public bool Multiple { get; init; }
    public bool ResetWhenParentChanges { get; init; }

    public string Format()
    {
        var options = Options.Length == 0 ? "" : "\n" + string.Join("\n", Options.Select((value, i) => $"{i + 1}. {value}"));
        return $"[{Key}] {Text}{options}";
    }
}

/// <summary>Условные рёбра выражают альтернативные пути к общей теме. Каждый ключ уникален.</summary>
public sealed class QuestionGraph
{
    public QuestionNode[] Nodes { get; }

    [JsonIgnore]
    internal IReadOnlyList<QuestionNode> Ordered { get; }

    public QuestionGraph(QuestionNode[] nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        this.Nodes = nodes;
        var byKey = new Dictionary<string, QuestionNode>(StringComparer.Ordinal);
        foreach (var node in nodes)
        {
            if (node is null || string.IsNullOrWhiteSpace(node.Key) || node.Key.Length > 100 ||
                !node.Key.All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.') ||
                string.IsNullOrWhiteSpace(node.Text) || node.Options is null || node.Options.Any(string.IsNullOrWhiteSpace) ||
                node.When is null || !byKey.TryAdd(node.Key, node))
            {
                throw new ArgumentException("Проверьте ключи, варианты и уникальность вопросов.");
            }
        }

        var ordered = new List<QuestionNode>();
        var visiting = new HashSet<string>();
        var complete = new HashSet<string>();
        foreach (var node in nodes)
        {
            Visit(node);
        }
        this.Ordered = ordered;

        void Visit(QuestionNode node)
        {
            if (complete.Contains(node.Key)) return;
            if (!visiting.Add(node.Key)) throw new ArgumentException($"Циклическая зависимость темы «{node.Key}».");
            foreach (var edge in node.When)
            {
                if (edge is null || edge.AnyOf is null || edge.AnyOf.Any(string.IsNullOrWhiteSpace) ||
                    string.IsNullOrWhiteSpace(edge.Key) || !byKey.TryGetValue(edge.Key, out var parent))
                {
                    throw new ArgumentException($"У темы «{node.Key}» неизвестное условие.");
                }
                Visit(parent);
            }
            visiting.Remove(node.Key);
            complete.Add(node.Key);
            ordered.Add(node);
        }
    }
}

public sealed record TopicAnswer(string Key, string Value, string Source, string Basis, bool Proposal = false);

/// <summary>Хранятся все редакции. Действуют только ответы на доступном пути с тем же основанием.</summary>
public sealed class DecisionEngine
{
    public QuestionGraph Graph { get; }
    public List<TopicAnswer> History { get; }

    private readonly Dictionary<string, string> basis = [];
    private readonly Dictionary<string, TopicAnswer> answers = [];

    [JsonIgnore]
    public IReadOnlyDictionary<string, TopicAnswer> Answers => this.answers;

    [JsonIgnore]
    public IEnumerable<QuestionNode> Open => this.Graph.Nodes
        .Where(n => this.IsActive(n.Key) && !this.answers.ContainsKey(n.Key))
        .OrderByDescending(n => n.Priority);

    [JsonIgnore]
    public QuestionNode? Next => this.Open.FirstOrDefault(n => n.Required);

    public DecisionEngine(QuestionGraph graph, List<TopicAnswer>? history = null)
    {
        this.Graph = graph ?? throw new ArgumentNullException(nameof(graph));
        this.History = history ?? [];
        this.Recalculate();
    }

    public bool IsActive(string key) => this.basis.ContainsKey(key);

    public string? Value(string key) => this.answers.GetValueOrDefault(key)?.Value;

    public void Set(string key, string value, string source = "пользователь", bool proposal = false)
    {
        if (!this.basis.TryGetValue(key, out var reason)) throw new ArgumentException($"Тема «{key}» сейчас недоступна.");
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        this.History.Add(new(key, value.Trim(), source, reason, proposal));
        this.Recalculate();
    }

    public static string ExpandOptions(QuestionNode node, string input)
    {
        var value = input.Trim();
        if (node.Options.Length == 0) return value;
        var parts = node.Multiple ? SplitValues(value) : [value];
        if (parts.Length == 0 || !parts.All(x => int.TryParse(x, out _))) return value;
        return string.Join(", ", parts.Select(part =>
        {
            var index = int.Parse(part);
            if (index < 1 || index > node.Options.Length) throw new ArgumentException("Выберите номер из списка или введите свой ответ.");
            return node.Options[index - 1];
        }).Distinct(StringComparer.OrdinalIgnoreCase));
    }

    internal static string[] SplitValues(string value) =>
        value.Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private void Recalculate()
    {
        this.basis.Clear();
        this.answers.Clear();
        foreach (var node in this.Graph.Ordered)
        {
            string? reason = node.When.Length == 0 ? "" : null;
            foreach (var edge in node.When)
            {
                if (!this.answers.TryGetValue(edge.Key, out var parent) || parent.Proposal) continue;
                if (edge.AnyOf.Length == 0 || SplitValues(parent.Value).Intersect(edge.AnyOf, StringComparer.OrdinalIgnoreCase).Any())
                {
                    // У получателей сохраняется ответ при смене канала. Архитектуру выбирают для конкретного языка.
                    reason = node.ResetWhenParentChanges ? $"{edge.Key}={parent.Value}" : "selected";
                    break;
                }
            }
            if (reason is null) continue;
            this.basis.Add(node.Key, reason);
            var latest = this.History.FindLast(x => x.Key == node.Key && x.Basis == reason);
            if (latest is not null) this.answers.Add(node.Key, latest);
        }
    }
}
