using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Freehand.Core.Designer;

/// <summary>
/// Графы дизайнера на диске: <c>&lt;рабочая папка&gt;/.freehand/workflows/&lt;имя&gt;.json</c> и
/// <c>&lt;FREEHAND_HOME&gt;/workflows/&lt;имя&gt;.json</c>. Проектный граф перекрывает одноимённый общий.
/// В домашней папке <c>workflows</c> лежат и файлы девятиэтапного процесса (<c>*.lock</c>) — читаются только <c>*.json</c>.
/// </summary>
public static class WorkflowGraphStore
{
    // Строгий разбор: неизвестный ключ, пропущенное обязательное поле, null вместо списка и число вместо
    // вида условия — ошибка файла. Иначе опечатка молча превращается в значение по умолчанию.
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
    };

    /// <summary>Папка графов проекта: <c>&lt;рабочая папка&gt;/.freehand/workflows</c>.</summary>
    public static string ProjectRoot(string workingDirectory) => Path.Combine(workingDirectory, ".freehand", "workflows");

    /// <summary>Папка общих графов: <c>&lt;FREEHAND_HOME&gt;/workflows</c>.</summary>
    public static string HomeRoot(string freehandHome) => Path.Combine(freehandHome, "workflows");

    /// <summary>
    /// Все графы проекта и домашней папки по именам. Испорченный файл не пропускается, а возвращается с
    /// <see cref="WorkflowGraph.Error"/>. Проектная папка-ссылка не читается вовсе.
    /// </summary>
    public static IReadOnlyList<WorkflowGraph> Discover(string workingDirectory, string freehandHome)
    {
        var found = new Dictionary<string, WorkflowGraph>(StringComparer.Ordinal);
        foreach (var (root, isProject) in new[] { (ProjectRoot(workingDirectory), true), (HomeRoot(freehandHome), false) })
        {
            // Папку самого пользователя ссылкой переносят намеренно, поэтому проверяется только проектная.
            if (!Directory.Exists(root) || (isProject && AgentStore.IsLinked(root)))
            {
                continue;
            }

            string[] files;
            try
            {
                files = Directory.GetFiles(root, "*.json");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var file in files.Order(StringComparer.OrdinalIgnoreCase))
            {
                if (isProject && new FileInfo(file).LinkTarget is not null)
                {
                    continue;
                }

                WorkflowGraph graph;
                try
                {
                    graph = Parse(File.ReadAllText(file, Encoding.UTF8), file, isProject);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    graph = new WorkflowGraph(Path.GetFileNameWithoutExtension(file), [], [], file, isProject, $"Файл не прочитан: {ex.Message}");
                }

                // Проектные идут первыми, поэтому одноимённый общий не добавится.
                found.TryAdd(graph.Name, graph);
            }
        }

        return [.. found.Values.OrderBy(g => g.Name, StringComparer.Ordinal)];
    }

    /// <summary>
    /// Разбирает JSON графа. Не бросает на испорченном содержимом: возвращает запись с <see cref="WorkflowGraph.Error"/>
    /// и именем из пути. Проверяется только то, без чего граф нельзя показать: синтаксис, известные ключи и виды условий,
    /// уникальные id узлов, связи между существующими узлами. Остальное — дело <see cref="GraphValidator"/>.
    /// </summary>
    public static WorkflowGraph Parse(string json, string? filePath = null, bool isProject = false)
    {
        var path = filePath is null ? null : Path.GetFullPath(filePath);
        var fileName = path is null ? string.Empty : Path.GetFileNameWithoutExtension(path);
        try
        {
            var graph = JsonSerializer.Deserialize<WorkflowGraph>(json, JsonOptions) ?? throw new JsonException("в файле null вместо графа");
            if (graph.Nodes.Contains(null!) || graph.Edges.Contains(null!))
            {
                throw new JsonException("null вместо узла или связи");
            }

            var ids = new HashSet<string>(StringComparer.Ordinal);
            string? error = null;
            if (path is not null && !graph.Name.Equals(fileName, StringComparison.OrdinalIgnoreCase))
            {
                error = $"Имя графа «{graph.Name}» не совпадает с именем файла «{fileName}»: переименуйте одно из них";
            }
            else if (graph.Nodes.FirstOrDefault(n => string.IsNullOrWhiteSpace(n.Id) || string.IsNullOrWhiteSpace(n.Agent)) is { } blank)
            {
                error = $"У узла «{blank.Id}» пустой id или не указан агент";
            }
            else if (graph.Nodes.FirstOrDefault(n => !ids.Add(n.Id)) is { } duplicate)
            {
                error = $"Id узла «{duplicate.Id}» повторяется: id узлов должны различаться";
            }
            else if (graph.Edges.FirstOrDefault(e => !ids.Contains(e.From) || !ids.Contains(e.To)) is { } dangling)
            {
                error = $"Связь «{dangling.From}» → «{dangling.To}» ведёт к узлу, которого нет в графе";
            }

            // Файл с ошибкой не исполняется: его узлы и связи наружу не выходят.
            return error is null
                ? graph with { FilePath = path, IsProject = isProject }
                : new WorkflowGraph(path is null ? graph.Name : fileName, [], [], path, isProject, error);
        }
        catch (JsonException ex)
        {
            return new WorkflowGraph(fileName, [], [], path, isProject, $"Файл графа не разобран: {ex.Message}");
        }
    }

    /// <summary>JSON графа: ключи в порядке примера спецификации, переводы строк — <c>\n</c>, путь и ошибка не пишутся.</summary>
    public static string Format(WorkflowGraph graph) => JsonSerializer.Serialize(graph, JsonOptions) + "\n";

    /// <summary>
    /// Записывает граф в <c>&lt;корень&gt;/&lt;имя&gt;.json</c> и возвращает его таким, каким он читается с диска.
    /// Корень выбирает <see cref="WorkflowGraph.IsProject"/>: папка проекта либо домашняя — поэтому проверка ссылок
    /// не может разойтись с местом записи. Имя приводится <see cref="AgentStore.NormalizeName"/>. Запись в проект через ссылку — отказ. Граф с <see cref="WorkflowGraph.Error"/> не сохраняется: запись стёрла бы
    /// файл, который человек ещё может исправить.
    /// </summary>
    public static WorkflowGraph Save(WorkflowGraph graph, string workingDirectory, string freehandHome)
    {
        var name = AgentStore.NormalizeName(graph.Name);
        if (name.Length == 0)
        {
            throw new ArgumentException("Имя графа должно содержать латинские буквы или цифры.", nameof(graph));
        }

        if (graph.Error is not null)
        {
            throw new InvalidOperationException($"Граф «{name}» прочитан с ошибкой и не сохраняется: исправьте файл. {graph.Error}");
        }

        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(graph.IsProject ? ProjectRoot(workingDirectory) : HomeRoot(freehandHome)));
        var file = Path.Combine(fullRoot, name + ".json");
        if (graph.IsProject && (AgentStore.IsLinked(fullRoot) || new FileInfo(file).LinkTarget is not null))
        {
            throw new InvalidOperationException("Папка графов проекта — ссылка: сохраните граф там, куда она ведёт");
        }

        // Запись во временный файл и переименование: ссылка на месте файла заменяется, а не разыменовывается.
        Directory.CreateDirectory(fullRoot);
        var text = Format(graph with { Name = name });
        File.Delete(file + ".tmp");
        File.WriteAllText(file + ".tmp", text, new UTF8Encoding(false));
        File.Move(file + ".tmp", file, overwrite: true);
        return Parse(text, file, graph.IsProject);
    }

    /// <summary>
    /// Удаляет файл графа. Только если это <c>*.json</c> прямо в одном из двух корней; в проекте — только если на пути
    /// нет ссылки. Иначе <see cref="InvalidOperationException"/> с причиной.
    /// </summary>
    public static void Delete(WorkflowGraph graph, string workingDirectory, string freehandHome)
    {
        if (graph.FilePath is null)
        {
            throw new InvalidOperationException("У графа нет файла — удалять нечего");
        }

        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var file = Path.GetFullPath(graph.FilePath);
        var parent = Path.GetDirectoryName(file) ?? string.Empty;
        var project = Path.TrimEndingDirectorySeparator(Path.GetFullPath(ProjectRoot(workingDirectory)));
        var home = Path.TrimEndingDirectorySeparator(Path.GetFullPath(HomeRoot(freehandHome)));
        var inProject = parent.Equals(project, comparison);
        if (!Path.GetExtension(file).Equals(".json", comparison) || (!inProject && !parent.Equals(home, comparison)))
        {
            throw new InvalidOperationException("Граф лежит вне папок графов — удалите его там");
        }

        if (inProject && AgentStore.IsLinked(project))
        {
            throw new InvalidOperationException("Папка графов проекта — ссылка: удалите граф там, куда она ведёт");
        }

        File.Delete(file);
    }
}
