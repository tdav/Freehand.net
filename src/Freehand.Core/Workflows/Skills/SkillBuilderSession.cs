using System.Text;
using System.Text.Json;

namespace Freehand.Core.Workflows;

/// <summary>Независимый от интерфейса диалог. Сохраняется отдельно от интервью текущей задачи.</summary>
public sealed class SkillBuilderSession
{
    private sealed record Draft(Guid Id, DirectionEntry? Original, DecisionEngine Tree,
        IReadOnlyDictionary<string, TopicAnswer>? Previous = null, string? Editing = null);

    private readonly DirectionCatalog catalog;
    private Draft? draft;
    private string? completion;
    private readonly DirectionEntry[] entries;

    private sealed record State(DirectionEntry[] Entries, Draft? Draft, string? Completion);

    public SkillBuilderSession(DirectionCatalog catalog, string? savedState = null)
    {
        this.catalog = catalog;
        if (string.IsNullOrEmpty(savedState))
        {
            this.entries = [.. catalog.List()];
            return;
        }
        var state = JsonSerializer.Deserialize<State>(savedState) ?? throw new InvalidDataException("Черновик направления недоступен.");
        this.entries = state.Entries;
        this.draft = state.Draft;
        this.completion = state.Completion;
    }

    public bool IsFinished => this.completion is not null;
    public bool IsMenu => this.draft is null && !this.IsFinished;
    public IReadOnlyList<DirectionEntry> Entries => this.entries;

    public string SaveState() => JsonSerializer.Serialize(new State(this.entries, this.draft, this.completion));

    public QuestionNode? Current => this.draft?.Editing is { } key
        ? this.draft.Tree.Graph.Nodes.Single(x => x.Key == key)
        : this.draft?.Tree.Next;

    public string Prompt => Describe(true);
    public string DisplayText => Describe(false);

    private string Describe(bool commands)
    {
        if (this.completion is not null) return this.completion;
        if (this.draft is null)
        {
            var menu = new StringBuilder("Введите «новое» или название нового направления.");
            foreach (var (index, entry) in this.entries.Index())
            {
                var d = entry.Direction;
                menu.AppendLine().Append($"{index + 1}. {d.Name} · {d.Scope} · {d.Author} · v{d.Version} · {(entry.Enabled ? "включено" : "выключено")}");
            }
            if (!commands) return menu.ToString();
            if (this.entries.Length != 0) menu.AppendLine().Append("Команды «изменить 1», «включить 1», «выключить 1».");
            return menu.AppendLine().Append("«роли» — показать пять встроенных навыков. /cancel — закрыть конструктор.").ToString();
        }
        if (this.Current is not { } current) return Preview(this.draft, commands);
        var previous = this.draft.Tree.Value(current.Key);
        return $"{current.Format()}\n{(previous is null ? "" : $"Сейчас — {previous}\n")}" +
            (commands ? "Для изменения ответа введите /edit ключ. Назад — «назад». Отмена — /cancel." : "");
    }

    public string Submit(string input)
    {
        if (this.IsFinished) return this.Prompt;
        var value = input.Trim();
        try
        {
            if (value.ToLowerInvariant() is "/cancel" or "отмена" or "cancel")
            {
                this.completion = "Конструктор закрыт. Изменения отменены.";
            }
            else if (this.draft is null)
            {
                this.Open(value);
            }
            else
            {
                this.Update(value);
            }
            return this.Prompt;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return $"{ex.Message}\n{this.Prompt}";
        }
    }

    private void Open(string input)
    {
        var tokens = input.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0) return;
        var verb = tokens[0].ToLowerInvariant();
        if (verb is "изменить" or "edit" or "/edit" or "включить" or "выключить" or "on" or "off")
        {
            if (tokens.Length != 2 || !int.TryParse(tokens[1], out int index) || index < 1 || index > this.entries.Length)
                throw new ArgumentException("Укажите номер существующего направления.");
            var old = this.entries[index - 1];
            if (verb is "изменить" or "edit" or "/edit")
            {
                var tree = this.catalog.LoadTree(old.Direction);
                this.draft = new(old.Direction.Id, old, tree, new Dictionary<string, TopicAnswer>(tree.Answers));
                return;
            }
            var entry = this.catalog.SetEnabled(old, verb is "включить" or "on");
            this.completion = $"Направление «{entry.Direction.Name}» {(entry.Enabled ? "включено" : "выключено")} для следующих задач.";
            return;
        }
        if (input.StartsWith('/')) throw new ArgumentException("Неизвестная команда конструктора.");
        this.draft = new(Guid.NewGuid(), null, new DecisionEngine(CreateGraph()));
        string? name = verb is "новое" or "создать" or "new" ? tokens.ElementAtOrDefault(1) : input;
        if (!string.IsNullOrWhiteSpace(name)) this.Update(name);
    }

    private void Update(string input)
    {
        var draft = this.draft!;
        var tree = draft.Tree;
        var command = input.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (command.Length == 0) return;
        var verb = command[0].ToLowerInvariant();
        if (command.Length == 1 && verb is "назад" or "back")
        {
            var previous = tree.Graph.Nodes.TakeWhile(n => n.Key != this.Current?.Key)
                .LastOrDefault(n => tree.Answers.ContainsKey(n.Key));
            if (previous is not null) this.draft = draft with { Editing = previous.Key };
            return;
        }
        if (verb == "/edit" || this.Current is null && verb is "изменить" or "edit")
        {
            if (command.Length < 2 || !tree.IsActive(command[1]))
                throw new ArgumentException("Введите /edit и активный ключ из квадратных скобок.");
            this.draft = draft = draft with { Editing = command[1] };
            if (command.Length < 3) return;
            input = command[2];
        }
        if (this.Current is not { } current)
        {
            if (command.Length != 1 || verb is not ("сохранить" or "save" or "/save"))
                throw new ArgumentException("Проверьте результат и выберите действие.");
            var saved = this.catalog.Save(AsDirection(draft), tree, draft.Original?.Revision ?? 0, draft.Original?.Enabled ?? true);
            this.completion = $"Сохранено «{saved.Direction.Name}» · {saved.Direction.Scope} · v{saved.Direction.Version}. " +
                "Уже принятые наборы навыков остаются прежними.";
            return;
        }
        if (input.StartsWith('/')) throw new ArgumentException("Неизвестная команда конструктора.");
        var answer = DecisionEngine.ExpandOptions(current, input);
        if (current.Key == "roles")
        {
            answer = answer.ToLowerInvariant();
            if (answer is "все" or "all" or "-") answer = string.Join(", ", RoleCatalog.Names);
            if (DecisionEngine.SplitValues(answer).Length == 0 || DecisionEngine.SplitValues(answer).Except(RoleCatalog.Names).Any())
                throw new ArgumentException("Выберите роли из списка или укажите «все».");
        }
        if (current.Key == "scope")
        {
            answer = answer.ToLowerInvariant() switch
            {
                "проект" or "project" or "-" => "проект",
                "все проекты" or "global" or "все" => "все проекты",
                _ => throw new ArgumentException("Выберите «проект» или «все проекты».")
            };
            if (draft.Original is not null && draft.Original.Direction.Scope != answer)
                throw new ArgumentException("Для другой области создайте новое направление.");
        }
        if (current.Key is "design" or "result" or "check" or "name" && answer == "-")
            throw new ArgumentException("Для этого шага нужен содержательный ответ.");
        tree.Set(current.Key, answer);
        this.draft = draft with { Editing = null };
    }

    private static string Preview(Draft draft, bool commands = true)
    {
        var d = AsDirection(draft);
        var previous = draft.Previous;
        var preview = new StringBuilder($"Предварительный просмотр · {d.Name} · {d.Scope}\n");
        foreach (var a in draft.Tree.Answers.Values)
        {
            var change = previous?.TryGetValue(a.Key, out var old) == true && old.Value != a.Value ? $"{old.Value} → " : "";
            preview.AppendLine($"[{a.Key}] {change}{a.Value}");
        }
        if (previous is not null)
            foreach (string key in previous.Keys.Except(draft.Tree.Answers.Keys))
                preview.AppendLine($"[{key}] исключено после изменения условий");
        foreach (string role in d.Roles)
        {
            var text = d.Instructions(role);
            preview.AppendLine().AppendLine(role).AppendLine(text[text.IndexOf("# ", StringComparison.Ordinal)..]);
        }
        return commands ? preview.AppendLine().Append("«Сохранить» — опубликовать. /edit ключ — изменить ответ. /cancel — отменить.").ToString()
            : preview.ToString();
    }

    private static Direction AsDirection(Draft draft)
    {
        string Get(string key) => draft.Tree.Value(key) ?? "";
        string[] Values(string key) => DecisionEngine.SplitValues(Get(key))
            .Where(x => x.ToLowerInvariant() is not ("-" or "любой" or "любая" or "не определён" or "не указан" or "нет"))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        string[] questions = Get("questions").Split([';', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(x => x is not ("-" or "нет")).ToArray();
        var design = Get("design");
        if (Get("avalonia") is { Length: > 0 } choice) design += " Подход Avalonia — " + choice + ".";
        return new(draft.Id, draft.Original?.Direction.Version ?? 0, Get("scope") == "все проекты",
            Get("name"), Environment.UserName, Values("language"), Values("architecture"), Values("task"), Values("roles"),
            questions, design, Get("limits") == "-" ? "Дополнительных ограничений нет." : Get("limits"), Get("result"), Get("check"));
    }

    private static QuestionGraph CreateGraph() => new([
        new("name", "Как назвать направление?"),
        new("language", "Для каких языков оно подходит? Можно указать свои через запятую или «-» для любого языка.")
            { Options = ["C#", "C++", "Rust", "Python", "любой"], Multiple = true },
        new("architecture", "Для какой архитектуры или технологии? Несколько через запятую, «-» для любой.")
            { When = [new("language", [])], Multiple = true, ResetWhenParentChanges = true },
        new("avalonia", "Как разделять представление и логику в Avalonia?")
            { When = [new("architecture", ["Avalonia", "AvaloniaUI"])], Options = ["MVVM", "Код представления"] },
        new("task", "Для каких задач? Укажите типы через запятую либо «-» для любых.")
            { Options = ["новая функция", "исправление ошибки", "рефакторинг", "тестирование", "интерфейс", "API"], Multiple = true },
        new("roles", "Каким ролям нужны дополнения? Введите номера через запятую, имена или «все».")
            { Options = [.. RoleCatalog.Names], Multiple = true },
        new("questions", "Какие вопросы задавать при интервью? Разделите вопросы точкой с запятой. «-» пропускает шаг.")
            { When = [new("roles", ["interviewer"])] },
        new("design", "Какое правило проектирования применять?"),
        new("limits", "Что нельзя менять? «-» означает отсутствие дополнительных ограничений."),
        new("result", "Какой результат должен увидеть пользователь?"),
        new("check", "Как проверить результат и отличить ошибку?"),
        new("scope", "Где сохранять направление? «-» оставляет его в этом проекте.")
            { Options = ["проект", "все проекты"] }
    ]);
}
