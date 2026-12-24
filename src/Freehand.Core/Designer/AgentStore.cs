using System.Text;

namespace Freehand.Core.Designer;

/// <summary>
/// Агенты дизайнера на диске: <c>&lt;рабочая папка&gt;/.freehand/agents/&lt;имя&gt;/AGENT.md</c> и
/// <c>&lt;FREEHAND_HOME&gt;/agents/&lt;имя&gt;/AGENT.md</c>. Проектный агент перекрывает одноимённый общий.
/// Рабочая папка может быть чужим репозиторием, поэтому ссылки на месте её папок не читаются и не пишутся.
/// </summary>
public static class AgentStore
{
    /// <summary>Папка агентов проекта: <c>&lt;рабочая папка&gt;/.freehand/agents</c>.</summary>
    public static string ProjectRoot(string workingDirectory) => Path.Combine(workingDirectory, ".freehand", "agents");

    /// <summary>Папка общих агентов: <c>&lt;FREEHAND_HOME&gt;/agents</c>.</summary>
    public static string HomeRoot(string freehandHome) => Path.Combine(freehandHome, "agents");

    /// <summary>
    /// Все агенты проекта и домашней папки по именам. Испорченный файл не пропускается, а возвращается с
    /// <see cref="AgentDefinition.Error"/>. Проектная папка-ссылка не читается вовсе.
    /// </summary>
    public static IReadOnlyList<AgentDefinition> Discover(string workingDirectory, string freehandHome)
    {
        var found = new Dictionary<string, AgentDefinition>(StringComparer.Ordinal);
        foreach (var (root, isProject) in new[] { (ProjectRoot(workingDirectory), true), (HomeRoot(freehandHome), false) })
        {
            // Папку самого пользователя ссылкой переносят намеренно, поэтому проверяется только проектная.
            if (!Directory.Exists(root) || (isProject && IsLinked(root)))
            {
                continue;
            }

            string[] directories;
            try
            {
                directories = Directory.GetDirectories(root);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var directory in directories.Order(StringComparer.OrdinalIgnoreCase))
            {
                var file = Path.Combine(directory, "AGENT.md");
                if (!File.Exists(file) || (isProject && (new DirectoryInfo(directory).LinkTarget is not null || new FileInfo(file).LinkTarget is not null)))
                {
                    continue;
                }

                AgentDefinition agent;
                try
                {
                    agent = Parse(File.ReadAllText(file, Encoding.UTF8), file, isProject);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    agent = Parse(string.Empty, file, isProject) with { Error = $"Файл не прочитан: {ex.Message}" };
                }

                // Проектные идут первыми, поэтому одноимённый общий не добавится.
                found.TryAdd(agent.Name, agent);
            }
        }

        return [.. found.Values.OrderBy(a => a.Name, StringComparer.Ordinal)];
    }

    /// <summary>
    /// Разбирает <c>AGENT.md</c>. Не бросает на испорченном содержимом: возвращает запись с <see cref="AgentDefinition.Error"/>
    /// и именем из пути. Неизвестный ключ заголовка и неизвестное значение <c>tools</c> — тоже ошибка, а не пропуск:
    /// иначе опечатка молча меняет права агента.
    /// </summary>
    public static AgentDefinition Parse(string text, string? filePath = null, bool isProject = false)
    {
        var folder = filePath is null ? string.Empty : Path.GetFileName(Path.GetDirectoryName(Path.GetFullPath(filePath))) ?? string.Empty;
        var fallback = NormalizeName(folder) is { Length: > 0 } normalized ? normalized : folder;
        var name = fallback;
        var description = string.Empty;
        var prompt = string.Empty;
        string? model = null;
        var approval = AgentApproval.Ask;
        IReadOnlyList<string> skills = [], tools = [], folders = [], sites = [];
        string? error = null;

        var lines = text.TrimStart('\uFEFF').ReplaceLineEndings("\n").Split('\n');
        var end = Array.FindIndex(lines, 1, l => l.TrimEnd() == "---");
        if (string.IsNullOrWhiteSpace(text))
        {
            error = "Файл пуст: нужен заголовок между строками «---» и текст промпта";
        }
        else if (lines[0].TrimEnd() != "---" || end < 0)
        {
            error = "Нет заголовка: файл начинается строкой «---», заголовок заканчивается такой же строкой";
        }
        else
        {
            prompt = string.Join('\n', lines[(end + 1)..]).Trim();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 1; i < end && error is null; i++)
            {
                var line = lines[i];
                if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#'))
                {
                    continue;
                }

                var colon = line.IndexOf(':');
                if (colon <= 0 || char.IsWhiteSpace(line[0]))
                {
                    error = $"Строка {i + 1} заголовка не разобрана: «{line.Trim()}». Ожидается «ключ: значение», список — в виде [a, b]";
                    break;
                }

                var key = line[..colon].Trim();
                var raw = line[(colon + 1)..].Trim();
                if (!seen.Add(key))
                {
                    error = $"Ключ «{key}» задан дважды";
                    break;
                }

                // Значение: скаляр или список [a, b]; кавычки снимаются, « #…» вне кавычек — комментарий.
                var items = new List<string>();
                var current = new StringBuilder();
                var isList = raw.StartsWith('[');
                var closed = !isList;
                var quote = '\0';
                var quoted = false;
                for (var p = isList ? 1 : 0; p < raw.Length && error is null; p++)
                {
                    var ch = raw[p];
                    if (quote != '\0')
                    {
                        if (ch == '\\' && quote == '"' && p + 1 < raw.Length)
                        {
                            current.Append(raw[++p]);
                        }
                        else if (ch == quote)
                        {
                            quote = '\0';
                        }
                        else
                        {
                            current.Append(ch);
                        }
                    }
                    else if (ch == '#' && (p == 0 || char.IsWhiteSpace(raw[p - 1])))
                    {
                        break;
                    }
                    else if (isList && !closed && ch is ',' or ']')
                    {
                        var item = quoted ? current.ToString() : current.ToString().Trim();
                        if (quoted || item.Length > 0)
                        {
                            items.Add(item);
                        }

                        current.Clear();
                        quoted = false;
                        closed = ch == ']';
                    }
                    else if (char.IsWhiteSpace(ch) && (quoted || (isList && closed)))
                    {
                        // Пробелы после закрывающей кавычки или скобки.
                    }
                    else if (quoted || (isList && closed))
                    {
                        error = $"Лишний текст в значении ключа «{key}»: «{raw[p..]}»";
                    }
                    else if (ch is '"' or '\'' && current.ToString().Trim().Length == 0)
                    {
                        quote = ch;
                        quoted = true;
                        current.Clear();
                    }
                    else
                    {
                        current.Append(ch);
                    }
                }

                if (error is null && (quote != '\0' || !closed))
                {
                    error = $"Значение ключа «{key}» не закрыто: не хватает {(quote != '\0' ? "кавычки" : "скобки ]")}";
                }

                if (error is not null)
                {
                    break;
                }

                if (!isList)
                {
                    var scalar = quoted ? current.ToString() : current.ToString().Trim();
                    if (quoted || scalar.Length > 0)
                    {
                        items.Add(scalar);
                    }

                    // Список столбиком: «ключ:» и строки «- значение» под ним.
                    var block = items.Count == 0;
                    while (block && i + 1 < end && lines[i + 1].TrimStart() is ['-', ..] next && (next.Length == 1 || next[1] == ' '))
                    {
                        i++;
                        var item = next[1..].Trim();
                        items.Add(item.Length >= 2 && item[0] == item[^1] && item[0] is '"' or '\'' ? item[1..^1] : item);
                    }
                }

                var value = items.Count > 0 ? items[0] : string.Empty;
                switch (key)
                {
                    case "name":
                        name = NormalizeName(value);
                        error = name.Length == 0 ? $"Имя агента «{value}» должно содержать латинские буквы или цифры" : null;
                        name = name.Length == 0 ? fallback : name;
                        break;
                    case "description":
                        description = value;
                        break;
                    case "model":
                        model = value.Length == 0 ? null : value;
                        break;
                    case "approval" when value is "ask" or "":
                        approval = AgentApproval.Ask;
                        break;
                    case "approval" when value is "auto":
                        approval = AgentApproval.Auto;
                        break;
                    case "approval":
                        error = $"Неизвестное значение approval «{value}». Допустимы: ask, auto";
                        break;
                    case "skills":
                        skills = items;
                        break;
                    case "tools":
                        tools = items;
                        error = items.Find(t => !AgentTools.IsKnown(t)) is { } unknown
                            ? $"Неизвестное значение tools «{unknown}». Допустимы: file-read, file-write, shell, sandbox, web-search, mcp:<сервер>"
                            : null;
                        break;
                    case "folders":
                        folders = items;
                        break;
                    case "sites":
                        sites = items;
                        break;
                    default:
                        error = $"Неизвестный ключ заголовка «{key}». Допустимы: name, description, skills, model, tools, approval, folders, sites";
                        break;
                }
            }
        }

        // Файл с ошибкой прав не даёт: разобранная до ошибки часть заголовка наружу не выходит.
        var path = filePath is null ? null : Path.GetFullPath(filePath);
        if (error is null && filePath is not null && name != fallback)
        {
            error = $"Имя агента «{name}» не совпадает с именем папки «{folder}»: переименуйте одно из них";
            name = fallback;
        }

        return error is null
            ? new AgentDefinition(name, description, prompt, skills, model, tools, approval, folders, sites, path, isProject)
            : new AgentDefinition(name, description, prompt, [], null, [], AgentApproval.Ask, [], [], path, isProject, error);
    }

    /// <summary>Текст <c>AGENT.md</c>: ключи в порядке примера спецификации, переводы строк — <c>\n</c>.</summary>
    public static string Format(AgentDefinition agent)
    {
        // Кавычки — всему, что разбор иначе прочёл бы как разделитель, комментарий или пробел по краям.
        static string Quote(string value) =>
            value.Length > 0 && value.All(c => char.IsLetterOrDigit(c) || c is '_' or '.' or '/' or '\\' or ':' or '@' or '~' or '-')
                ? value
                : $"\"{value.ReplaceLineEndings(" ").Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)}\"";

        return new StringBuilder()
            .Append("---\n")
            .Append("name: ").Append(agent.Name).Append('\n')
            .Append("description: ").Append(Quote(agent.Description)).Append('\n')
            .Append("skills: [").AppendJoin(", ", agent.Skills.Select(Quote)).Append("]\n")
            .Append("model: ").Append(string.IsNullOrEmpty(agent.Model) ? string.Empty : Quote(agent.Model)).Append('\n')
            .Append("tools: [").AppendJoin(", ", agent.Tools.Select(Quote)).Append("]\n")
            .Append("approval: ").Append(agent.Approval == AgentApproval.Auto ? "auto" : "ask").Append('\n')
            .Append("folders: [").AppendJoin(", ", agent.Folders.Select(Quote)).Append("]\n")
            .Append("sites: [").AppendJoin(", ", agent.Sites.Select(Quote)).Append("]\n")
            .Append("---\n")
            .Append(agent.Prompt.ReplaceLineEndings("\n").Trim()).Append('\n')
            .ToString();
    }

    /// <summary>
    /// Записывает агента в <c>&lt;корень&gt;/&lt;имя&gt;/AGENT.md</c> и возвращает его таким, каким он читается с диска.
    /// Корень выбирает <see cref="AgentDefinition.IsProject"/>: папка проекта либо домашняя — поэтому проверка ссылок
    /// не может разойтись с местом записи. Имя приводится <see cref="NormalizeName"/>. Запись в проект через ссылку — отказ. Агент с <see cref="AgentDefinition.Error"/> не сохраняется: запись стёрла бы
    /// файл, который человек ещё может исправить.
    /// </summary>
    public static AgentDefinition Save(AgentDefinition agent, string workingDirectory, string freehandHome)
    {
        var name = NormalizeName(agent.Name);
        if (name.Length == 0)
        {
            throw new ArgumentException("Имя агента должно содержать латинские буквы или цифры.", nameof(agent));
        }

        if (agent.Error is not null)
        {
            throw new InvalidOperationException($"Агент «{name}» прочитан с ошибкой и не сохраняется: исправьте файл. {agent.Error}");
        }

        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(agent.IsProject ? ProjectRoot(workingDirectory) : HomeRoot(freehandHome)));
        var directory = Path.Combine(fullRoot, name);
        var file = Path.Combine(directory, "AGENT.md");
        if (agent.IsProject
            && (IsLinked(fullRoot) || new DirectoryInfo(directory).LinkTarget is not null || new FileInfo(file).LinkTarget is not null))
        {
            throw new InvalidOperationException("Папка агентов проекта — ссылка: сохраните агента там, куда она ведёт");
        }

        // Запись во временный файл и переименование: ссылка на месте AGENT.md заменяется, а не разыменовывается.
        Directory.CreateDirectory(directory);
        var text = Format(agent with { Name = name });
        File.Delete(file + ".tmp");
        File.WriteAllText(file + ".tmp", text, new UTF8Encoding(false));
        File.Move(file + ".tmp", file, overwrite: true);
        return Parse(text, file, agent.IsProject);
    }

    /// <summary>
    /// Удаляет папку агента. Только если его <c>AGENT.md</c> лежит ровно в <c>&lt;корень&gt;/&lt;имя&gt;/</c> одного из двух
    /// корней; в проекте — только если на пути нет ссылки. Иначе <see cref="InvalidOperationException"/> с причиной.
    /// </summary>
    public static void Delete(AgentDefinition agent, string workingDirectory, string freehandHome)
    {
        if (agent.FilePath is null)
        {
            throw new InvalidOperationException("У агента нет файла — удалять нечего");
        }

        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var file = Path.GetFullPath(agent.FilePath);
        var directory = Path.GetDirectoryName(file) ?? string.Empty;
        var parent = Path.GetDirectoryName(directory) ?? string.Empty;
        var project = Path.TrimEndingDirectorySeparator(Path.GetFullPath(ProjectRoot(workingDirectory)));
        var home = Path.TrimEndingDirectorySeparator(Path.GetFullPath(HomeRoot(freehandHome)));
        var inProject = parent.Equals(project, comparison);
        if (!Path.GetFileName(file).Equals("AGENT.md", comparison) || (!inProject && !parent.Equals(home, comparison)))
        {
            throw new InvalidOperationException("Агент лежит вне папок агентов — удалите его там");
        }

        if (inProject && (IsLinked(project) || new DirectoryInfo(directory).LinkTarget is not null))
        {
            throw new InvalidOperationException("Папка агентов проекта — ссылка: удалите агента там, куда она ведёт");
        }

        Directory.Delete(directory, recursive: true);
    }

    /// <summary>Приводит имя к виду <c>[a-z0-9-]</c> тем же правилом, что имена скиллов; пустая строка — имя непригодно.</summary>
    public static string NormalizeName(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(raw.Length);
        var prevDash = false;
        foreach (var ch in raw.Trim().ToLowerInvariant())
        {
            if (ch is (>= 'a' and <= 'z') or (>= '0' and <= '9'))
            {
                sb.Append(ch);
                prevDash = false;
            }
            else if (ch is '-' or '_' or ' ' or '.' or '/' && sb.Length > 0 && !prevDash)
            {
                sb.Append('-');
                prevDash = true;
            }
        }

        return sb.ToString().Trim('-');
    }

    /// <summary>Готовые агенты для пустого состояния дизайнера: <c>researcher</c>, <c>coder</c>, <c>tester</c>, <c>reviewer</c>.</summary>
    public static IReadOnlyList<AgentDefinition> Templates { get; } =
    [
        .. new[] { "researcher", "coder", "tester", "reviewer" }.Select(name =>
        {
            using var stream = typeof(AgentStore).Assembly.GetManifestResourceStream($"Freehand.Core.Designer.Templates.{name}.AGENT.md")
                ?? throw new InvalidOperationException($"Нет встроенного шаблона агента «{name}».");
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return Parse(reader.ReadToEnd());
        }),
    ];

    /// <summary>
    /// Папка проекта или её родитель (<c>.freehand</c>) — ссылка. Проектной папке доверять нельзя: через ссылку чтение,
    /// запись и удаление ушли бы за пределы проекта.
    /// </summary>
    internal static bool IsLinked(string root) =>
        new DirectoryInfo(root).LinkTarget is not null || new DirectoryInfo(root).Parent?.LinkTarget is not null;
}
