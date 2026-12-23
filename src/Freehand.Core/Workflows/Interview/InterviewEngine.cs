using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Freehand.Core.Workflows;

/// <summary>Диалог без обращений к модели и клиенту. Предложение модели применяется целиком либо отклоняется.</summary>
public sealed class InterviewEngine
{
    private sealed record State(int Version, string Request, string? Plan, DecisionEngine Tree,
        QuestionNode? Selected = null, string? Unclear = null);

    private sealed record Proposal(string? Next, string? Text, bool Done,
        Dictionary<string, string>? Known, Dictionary<string, string>? Optional, QuestionNode[]? Questions);

    private State state;

    private InterviewEngine(State state) => this.state = state;

    public static InterviewEngine Start(string request, SkillSetSnapshot? skills = null, string? plan = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(request);
        return new(new(1, request, plan, InterviewTopics.Create(request, skills)));
    }

    public string SaveState() => JsonSerializer.Serialize(this.state);

    public static InterviewEngine Restore(string state)
    {
        var saved = JsonSerializer.Deserialize<State>(state);
        if (saved is not { Version: 1, Tree: not null } || string.IsNullOrWhiteSpace(saved.Request) ||
            (saved.Selected is not null && !saved.Tree.Open.Any(n => n.Key == saved.Selected.Key)))
            throw new InvalidDataException("Не удалось восстановить версию интервью или ожидаемый вопрос.");
        return new(saved);
    }

    public QuestionNode? Current => this.state.Selected ?? this.state.Tree.Next;
    public DecisionEngine Decisions => this.state.Tree;

    public string MatchingText => string.Join("\n", this.Decisions.Answers.Values
        .Where(a => !a.Proposal).Select(a => a.Value).Prepend(this.Decisions.Value("goal") ?? this.state.Request)
        .Distinct(StringComparer.OrdinalIgnoreCase));

    /// <summary>Применять только после повторного утверждения плана. Сохраняет независимые ответы и историю.</summary>
    public void UpdateSkills(SkillSetSnapshot skills, string? plan = null)
    {
        var topics = InterviewTopics.Create(this.state.Request, skills).Graph.Nodes;
        var nodes = this.Decisions.Graph.Nodes.Where(n => !n.Key.StartsWith("skill_", StringComparison.Ordinal))
            .Concat(topics.Where(n => n.Key.StartsWith("skill_", StringComparison.Ordinal))).ToList();
        // Вопросы, порождённые только исключённым дополнением, теряют входящие связи.
        while (true)
        {
            var active = nodes.Select(n => n.Key).ToHashSet();
            for (int i = nodes.Count - 1; i >= 0; i--)
            {
                if (nodes[i].When.Length == 0) continue;
                var retained = nodes[i].When.Where(x => active.Contains(x.Key)).ToArray();
                if (retained.Length == 0) nodes.RemoveAt(i);
                else nodes[i] = nodes[i] with { When = retained };
            }
            if (nodes.Count == active.Count) break;
        }
        this.state = this.state with
        {
            Plan = plan ?? this.state.Plan,
            Tree = new(new([.. nodes]), [.. this.Decisions.History]),
            Selected = null,
            Unclear = null
        };
    }

    public string Prompt => this.Current is { } current
        ? current.Format() + (current.Multiple ? "\nМожно выбрать несколько вариантов через запятую." : "") +
          "\nОтветьте своими словами без команды."
        : this.Summary();

    public string Summary()
    {
        var result = new StringBuilder("Решения интервью");
        foreach (bool proposals in new[] { false, true })
        {
            var group = this.Decisions.Answers.Values.Where(a => a.Proposal == proposals).ToArray();
            if (proposals && group.Length > 0) result.AppendLine().Append("Предложения по второстепенным деталям");
            foreach (var answer in group)
            {
                var topic = this.Decisions.Graph.Nodes.Single(x => x.Key == answer.Key);
                result.AppendLine().Append($"[{answer.Key}] {topic.Text} — {answer.Value} ({answer.Source})");
            }
        }
        if (this.Current is not null) result.AppendLine().Append($"Открытый вопрос · {this.Current.Text}");
        return result.ToString();
    }

    public void Answer(string input)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(input);
        var value = input.Trim();
        var current = this.Current;
        if (value.StartsWith("/edit ", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("/edit", StringComparison.OrdinalIgnoreCase))
        {
            // Older Desktop cards inserted the command into the answer field, sometimes twice.
            value = Regex.Replace(value, @"\A(?:/edit(?:\s+|$))+", "", RegexOptions.IgnoreCase);
            if (value.Length == 0 || value.StartsWith('/'))
                throw new ArgumentException(current == null
                    ? "Для исправления укажите ключ и новый ответ после /edit."
                    : "Введите сам ответ на открытый вопрос без команды.");
            var parts = value.Split((char[]?)null, 2, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            var key = parts[0].Trim('[', ']');
            var target = this.Decisions.Graph.Nodes.FirstOrDefault(n => n.Key == key);
            if (target != null && (target.Key == current?.Key || this.Decisions.Answers.ContainsKey(key)))
            {
                if (parts.Length < 2) throw new ArgumentException($"Укажите новый ответ для [{key}].");
                if (key != current?.Key) current = target;
                value = parts[1];
            }
            else if (current == null || target != null || parts[0].StartsWith('['))
                throw new ArgumentException($"Тема «{key}» недоступна для исправления. Выберите ключ прежнего ответа.");
            // Free text without a topic belongs to the open question. Never infer a previous answer.
        }
        else if (value.StartsWith('/')) throw new ArgumentException("Для исправления используйте /edit ключ новый ответ.");
        if (current is null) throw new ArgumentException("Нет открытого вопроса. Можно изменить прежний ответ через /edit.");

        // Один ответ может закрыть дополнительные темы явно (например, «оба; recipients: сотрудники»).
        var partsByTopic = Regex.Split(value, @"[;\n]\s*(?=[\w.-]+\s*[:=])");
        var primary = Normalize(current, DecisionEngine.ExpandOptions(current, partsByTopic[0]));
        if (Ambiguous(current, primary))
        {
            if (this.Decisions.Answers.ContainsKey(current.Key))
                throw new ArgumentException($"Уточните новое значение «{current.Key}». Прежний ответ сохранён.");
            var original = this.Decisions.Graph.Nodes.Single(x => x.Key == current.Key);
            this.state = this.state with
            {
                Unclear = primary,
                Selected = original with { Text = $"Уточните, что означает «{primary}». {original.Text}" }
            };
            return;
        }

        var answered = this.Decisions.Graph.Nodes.Select(n => n.Key == current.Key && this.state.Unclear is null ? current : n);
        var updated = new DecisionEngine(new QuestionGraph([.. answered]), [.. this.Decisions.History]);
        updated.Set(current.Key, primary);
        foreach (var extra in partsByTopic.Skip(1))
        {
            var pair = extra.Split([':', '='], 2, StringSplitOptions.TrimEntries);
            var node = updated.Open.FirstOrDefault(x => x.Key == pair[0]);
            if (node is null) throw new ArgumentException($"Тема «{pair[0]}» недоступна. Для исправления используйте /edit.");
            var answer = Normalize(node, DecisionEngine.ExpandOptions(node, pair[1]));
            if (Ambiguous(node, answer)) throw new ArgumentException($"Уточните ответ для темы «{node.Key}».");
            updated.Set(node.Key, answer);
        }
        this.state = this.state with { Tree = updated, Selected = null, Unclear = null };
    }

    public string ModelPrompt() => """
        Выбери один существенный вопрос и адаптируй его к задаче. Верни только JSON.
        {"next":"ключ открытой темы","text":"Один конкретный вопрос?","done":false}
        Если все существенные ответы получены, верни {"done":true}. Не предлагай переход к новому этапу.
        К любому варианту можно добавить три необязательных поля.
        "known" — объект вида {"ключ":"дословная выдержка из запроса или действующего ответа"} для уже решённых тем.
        "optional" — объект вида {"ключ":"предложение"} для второстепенных тем. Цель, приёмку и обязательные вопросы навыков решает пользователь.
        "questions" — новые темы для конкретной задачи, если их ещё нет. Пример [{"key":"format","text":"Какой формат нужен?","options":["PDF","CSV"],"when":[{"key":"action","anyOf":["экспорт"]}]}].
        Условие when можно опустить для независимой темы. Не дублируй закрытые или исключённые ветви.
        Для неизвестного типа задачи определи новые темы из цели и ограничений. Пользователь может сообщить несколько решений одним ответом.
        В теме goal хранится исходный запрос. При необходимости уточни границы отдельным вопросом.
        Если спорный ответ требует уточнения, сохрани текущий ключ вопроса. Не принимай предложения плана за ответы пользователя.
        """ + "\n" + WorkflowDocument.Encode(new
    {
        this.state.Request,
        this.state.Plan,
        answers = this.Decisions.Answers.Values,
        open = this.Decisions.Open,
        inactive = this.Decisions.Graph.Nodes.Where(n => !this.Decisions.IsActive(n.Key)),
        current = this.Current?.Key,
        this.state.Unclear
    });

    public bool ApplyModel(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return false;
        try
        {
            int start = json.IndexOf('{'), end = json.LastIndexOf('}');
            if (start < 0 || end <= start) return false;
            var proposal = JsonSerializer.Deserialize<Proposal>(json[start..(end + 1)], JsonSerializerOptions.Web);
            if (proposal is null) return false;
            var nodes = this.Decisions.Graph.Nodes;
            var additions = proposal.Questions ?? [];
            if (nodes.Length + additions.Length > 256 || additions.Any(q => q is null || string.IsNullOrWhiteSpace(q.Text) ||
                q.Key is null || q.Key.StartsWith("skill_", StringComparison.Ordinal) ||
                nodes.Any(n => SameQuestion(q.Text, n.Text)))) return false;

            var next = new DecisionEngine(new QuestionGraph([.. nodes, .. additions]), [.. this.Decisions.History]);
            foreach (var (key, quote) in proposal.Known ?? [])
            {
                if (string.IsNullOrWhiteSpace(quote) || !next.Open.Any(n => n.Key == key)) return false;
                if (!this.state.Request.Contains(quote, StringComparison.OrdinalIgnoreCase) &&
                    !this.Decisions.Answers.Values.Any(a => !a.Proposal && a.Value.Contains(quote, StringComparison.OrdinalIgnoreCase)))
                    return false;
                var topic = next.Open.Single(n => n.Key == key);
                var answer = Normalize(topic, quote);
                if (Ambiguous(topic, answer)) return false;
                next.Set(key, answer, "из сообщения пользователя");
            }
            foreach (var (key, suggestion) in proposal.Optional ?? [])
            {
                if (key is "goal" or "acceptance" or "channels" || key.StartsWith("skill_", StringComparison.Ordinal) ||
                    !next.Open.Any(n => n.Key == key) || string.IsNullOrWhiteSpace(suggestion)) return false;
                next.Set(key, suggestion, "предложение интервьюера", proposal: true);
            }

            QuestionNode? selected = null;
            if (proposal.Done)
            {
                if (next.Next is not null || proposal.Next is not null || this.state.Unclear is not null) return false;
            }
            else
            {
                selected = next.Open.FirstOrDefault(x => x.Key == proposal.Next);
                if (selected is null || this.state.Unclear is not null && selected.Key != this.Current?.Key) return false;
                if (!string.IsNullOrWhiteSpace(proposal.Text))
                {
                    if (next.Graph.Nodes.Any(n => n.Key != selected.Key && SameQuestion(proposal.Text, n.Text))) return false;
                    selected = selected with { Text = proposal.Text.Trim() };
                }
            }
            this.state = this.state with { Tree = next, Selected = selected };
            return true;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            return false;
        }
    }

    private static bool SameQuestion(string a, string b) =>
        a.Trim().TrimEnd('?', '.', '!').Equals(b.Trim().TrimEnd('?', '.', '!'), StringComparison.OrdinalIgnoreCase);

    private static bool Ambiguous(QuestionNode node, string answer)
    {
        string text = answer.Trim().TrimEnd('?', '.').ToLowerInvariant();
        return text is "" or "не знаю" or "возможно" or "может быть" or "не уверен" or "не уверена" ||
            text is "да" or "нет" && node.Options.Length > 1 && !node.Options.Contains(text) ||
            node.Options.Count(option => text.Contains(option, StringComparison.OrdinalIgnoreCase)) > 1 && text.Contains(" или ");
    }

    private static string Normalize(QuestionNode node, string text)
    {
        var value = text.Trim().ToLowerInvariant();
        if (node.Key == "channels")
        {
            if (value is "оба" or "оба канала" or "все" or "везде") return "приложение, почта";
            if (!value.Contains(" или "))
            {
                bool app = value.Contains("приложен");
                bool mail = value.Contains("почт") || value.Contains("email") || value.Contains("письм");
                if (app || mail)
                {
                    if (app && mail && (value.Contains("без почт") || value.Contains("исключить почт"))) return "приложение";
                    if (value is "только приложение" or "только в приложении" or "в приложении") return "приложение";
                    if (value is "только почта" or "только по почте" or "по почте" or "email") return "почта";
                    // Не терять дополнительную информацию из свободного ответа.
                    var choices = DecisionEngine.SplitValues(value);
                    if (mail && !choices.Contains("почта")) return text + ", почта";
                }
            }
        }
        if (node.Key == "operations" && value.Contains("только чтени")) return "чтение";
        if (node.Key == "operations" && value.Contains("запис") && !DecisionEngine.SplitValues(value).Contains("запись"))
            return text + ", запись";
        if (node.Key == "devices" && value is "только здесь" or "здесь") return "на одном компьютере";
        return text;
    }
}
