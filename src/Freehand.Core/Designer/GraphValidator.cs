namespace Freehand.Core.Designer;

/// <summary>Окружение проверки схемы: то, чего в графе и агентах нет.</summary>
/// <param name="HyperlightEnabled">Песочница Hyperlight включена в настройках приложения.</param>
/// <param name="ReservedNames">Имена скиллов и встроенных команд чата (с ведущим <c>/</c> или без), занятые для имени графа.</param>
/// <param name="SandboxNeedsFileWrite">Песочницу нельзя смонтировать только на чтение: «Код в песочнице» требует «Запись файлов».</param>
public sealed record GraphValidationContext(bool HyperlightEnabled, IReadOnlySet<string> ReservedNames,
    bool SandboxNeedsFileWrite = false);

/// <summary>Ошибка схемы. Любая ошибка запрещает запуск графа.</summary>
/// <param name="Code">Код из списка плана; на него опирается интерфейс.</param>
/// <param name="Message">Русский текст: что не так и что исправить.</param>
/// <param name="NodeId">Узел, к которому относится ошибка.</param>
/// <param name="EdgeIndex">Номер связи в <see cref="WorkflowGraph.Edges"/>, к которой относится ошибка.</param>
public sealed record GraphIssue(string Code, string Message, string? NodeId = null, int? EdgeIndex = null);

/// <summary>
/// Проверка схемы графа: исполнима ли она и можно ли обеспечить разрешения её агентов. Сочетание разрешений,
/// которое нельзя обеспечить, — ошибка, а не предупреждение.
/// </summary>
public static class GraphValidator
{
    /// <summary>Предел повторов связи возврата по умолчанию.</summary>
    public const int DefaultMaxRepeats = 3;

    /// <summary>Все ошибки схемы; пустой список — граф можно запускать.</summary>
    public static IReadOnlyList<GraphIssue> Validate(WorkflowGraph graph, IReadOnlyList<AgentDefinition> agents, GraphValidationContext context)
    {
        if (graph.Error is not null)
        {
            return [new GraphIssue("graph-file-error", $"Файл графа не разобран — исправьте его: {graph.Error}")];
        }

        var issues = new List<GraphIssue>();
        if (graph.Name.Length == 0 || AgentStore.NormalizeName(graph.Name) != graph.Name)
        {
            var suggestion = AgentStore.NormalizeName(graph.Name) is { Length: > 0 } s ? s : "dev-loop";
            issues.Add(new GraphIssue("bad-name",
                $"Имя графа «{graph.Name}» должно состоять из строчных латинских букв, цифр и дефисов — например «{suggestion}»"));
        }
        else if (context.ReservedNames.Any(n => n.TrimStart('/').Equals(graph.Name, StringComparison.OrdinalIgnoreCase)))
        {
            issues.Add(new GraphIssue("reserved-name",
                $"Имя графа «{graph.Name}» занято скиллом или командой чата /{graph.Name} — переименуйте граф"));
        }

        if (graph.Nodes.Count == 0)
        {
            issues.Add(new GraphIssue("no-nodes", "В графе нет узлов — добавьте агента на холст"));
            return issues;
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in graph.Nodes)
        {
            if (string.IsNullOrWhiteSpace(node.Id) || !ids.Add(node.Id))
            {
                issues.Add(new GraphIssue("graph-file-error", $"Id узла «{node.Id}» пуст или повторяется — id узлов должны различаться", node.Id));
            }
        }

        // Связи. В обход графа идут только пригодные: между существующими узлами, не петли и не дубли.
        var pairs = new HashSet<(string From, string To)>();
        var next = ids.ToDictionary(id => id, _ => new List<string>(), StringComparer.Ordinal);
        var free = ids.ToDictionary(id => id, _ => new List<string>(), StringComparer.Ordinal);
        var freeEdges = new List<int>();
        for (var i = 0; i < graph.Edges.Count; i++)
        {
            var edge = graph.Edges[i];
            if (!ids.Contains(edge.From) || !ids.Contains(edge.To))
            {
                issues.Add(new GraphIssue("graph-file-error", $"Связь «{edge.From}» → «{edge.To}» ведёт к узлу, которого нет в графе — удалите её", EdgeIndex: i));
                continue;
            }

            if (edge.From == edge.To)
            {
                issues.Add(new GraphIssue("self-edge", $"Связь узла «{edge.From}» с самим собой — удалите её; для повтора нужен возврат через другой узел", edge.From, i));
                continue;
            }

            if (!pairs.Add((edge.From, edge.To)))
            {
                issues.Add(new GraphIssue("duplicate-edge", $"Между «{edge.From}» и «{edge.To}» уже есть связь в этом направлении — удалите лишнюю", EdgeIndex: i));
                continue;
            }

            if (edge.Condition is { } condition && string.IsNullOrWhiteSpace(condition.Text))
            {
                // Пустой текст «содержится» в любом отчёте: условие молча стало бы «всегда» или «никогда».
                issues.Add(new GraphIssue("empty-condition", $"У условия связи «{edge.From}» → «{edge.To}» пустой текст — впишите текст или уберите условие", EdgeIndex: i));
            }

            if (edge.MaxRepeats is <= 0)
            {
                issues.Add(new GraphIssue("bad-max-repeats", $"Предел повторов связи «{edge.From}» → «{edge.To}» должен быть не меньше 1 (обычно {DefaultMaxRepeats})", EdgeIndex: i));
            }

            next[edge.From].Add(edge.To);
            if (edge.MaxRepeats is null)
            {
                free[edge.From].Add(edge.To);
                freeEdges.Add(i);
            }
        }

        // Начальный узел и достижимость из него (по всем связям, включая возвраты).
        var start = StartNodeId(graph);
        if (start is null)
        {
            var entered = graph.Edges.Where(e => e.MaxRepeats is null && e.From != e.To).Select(e => e.To).ToHashSet(StringComparer.Ordinal);
            var starts = ids.Where(id => !entered.Contains(id)).ToList();
            issues.Add(new GraphIssue("start-count", starts.Count == 0
                ? "Нет начального узла: в каждый узел входит связь без предела повторов. Уберите одну из них или задайте ей предел"
                : $"Начальных узлов несколько: {string.Join(", ", starts)}. Нужен ровно один узел без входящих связей — соедините остальные или удалите их"));
        }
        else
        {
            var reached = new HashSet<string>(StringComparer.Ordinal) { start };
            var queue = new Queue<string>([start]);
            while (queue.TryDequeue(out var id))
            {
                foreach (var to in next[id].Where(reached.Add))
                {
                    queue.Enqueue(to);
                }
            }

            foreach (var node in graph.Nodes.Where(n => ids.Contains(n.Id) && !reached.Contains(n.Id)).DistinctBy(n => n.Id))
            {
                issues.Add(new GraphIssue("unreachable", $"Узел «{node.Id}» ({node.Agent}) недостижим из начального узла «{start}» — протяните к нему связь или удалите его", node.Id));
            }
        }

        // Цикл, в котором ни у одной связи нет предела: связь лежит на таком цикле, если из её конца
        // по связям без предела можно вернуться в её начало. Обход с конца списка — чтобы назвать связь, нарисованную последней.
        var inReportedCycle = new HashSet<string>(StringComparer.Ordinal);
        foreach (var i in Enumerable.Reverse(freeEdges))
        {
            var edge = graph.Edges[i];
            if (inReportedCycle.Contains(edge.From))
            {
                continue;
            }

            var parent = new Dictionary<string, string?>(StringComparer.Ordinal) { [edge.To] = null };
            var queue = new Queue<string>([edge.To]);
            while (queue.TryDequeue(out var id) && !parent.ContainsKey(edge.From))
            {
                foreach (var to in free[id].Where(to => parent.TryAdd(to, id)))
                {
                    queue.Enqueue(to);
                }
            }

            if (!parent.ContainsKey(edge.From))
            {
                continue;
            }

            var path = new List<string>();
            for (string? id = edge.From; id is not null; id = parent[id])
            {
                path.Add(id);
            }

            path.Reverse();
            inReportedCycle.UnionWith(path);
            issues.Add(new GraphIssue("cycle-without-limit",
                $"Цикл без предела повторов: {string.Join(" → ", path)} → {edge.To}. Задайте предел повторов на одной из его связей", EdgeIndex: i));
        }

        // Агенты узлов и их разрешения.
        var byName = new Dictionary<string, AgentDefinition>(StringComparer.Ordinal);
        foreach (var agent in agents)
        {
            byName.TryAdd(agent.Name, agent);
        }

        foreach (var node in graph.Nodes)
        {
            if (!byName.TryGetValue(node.Agent, out var agent))
            {
                issues.Add(new GraphIssue("missing-agent", $"Узел «{node.Id}» ссылается на агента «{node.Agent}», которого нет — создайте агента или удалите узел", node.Id));
                continue;
            }

            if (agent.Error is not null)
            {
                issues.Add(new GraphIssue("agent-file-error", $"Файл агента «{agent.Name}» не разобран — исправьте его: {agent.Error}", node.Id));
                continue;
            }

            var has = agent.Tools.ToHashSet(StringComparer.Ordinal);
            var mcp = agent.Tools.Any(t => t.StartsWith(AgentTools.McpPrefix, StringComparison.Ordinal));
            var folders = agent.Folders.Count > 0;
            var sites = agent.Sites.Count > 0;
            foreach (var tool in agent.Tools.Where(t => !AgentTools.IsKnown(t)))
            {
                issues.Add(new GraphIssue("unknown-tool", $"У агента «{agent.Name}» неизвестный инструмент «{tool}» — допустимы file-read, file-write, shell, sandbox, web-search, mcp:<сервер>", node.Id));
            }

            // Рабочей папки здесь нет, и она не нужна: агент один на разные проекты, поэтому папка обязана быть относительной.
            foreach (var folder in agent.Folders)
            {
                var depth = 0;
                var escapes = string.IsNullOrWhiteSpace(folder) || Path.IsPathRooted(folder);
                foreach (var part in folder.Split('/', '\\'))
                {
                    depth += part.Trim() switch { "" or "." => 0, ".." => -1, _ => 1 };
                    escapes |= depth < 0;
                }

                if (escapes)
                {
                    issues.Add(new GraphIssue("folder-outside", $"Агент «{agent.Name}»: папка «{folder}» лежит вне рабочей папки или задана полным путём — укажите путь внутри рабочей папки, например src", node.Id));
                }
            }

            // Правило то же, по которому адрес разбирает запуск песочницы: домен без схемы — это https.
            foreach (var site in agent.Sites)
            {
                if (!Uri.TryCreate(site.Contains("://", StringComparison.Ordinal) ? site : "https://" + site, UriKind.Absolute, out var uri)
                    || uri.Scheme is not ("http" or "https"))
                {
                    issues.Add(new GraphIssue("bad-site", $"Агент «{agent.Name}»: «{site}» — не адрес сайта, маски не поддерживаются; укажите домен вида learn.microsoft.com", node.Id));
                }
            }

            if (has.Contains(AgentTools.Shell) && folders)
            {
                issues.Add(new GraphIssue("shell-with-folders", $"Агент «{agent.Name}»: оболочка без ограничений обходит список папок — уберите оболочку или очистите список папок", node.Id));
            }

            if (has.Contains(AgentTools.Shell) && sites)
            {
                issues.Add(new GraphIssue("shell-with-sites", $"Агент «{agent.Name}»: оболочка без ограничений обходит список сайтов — уберите оболочку или очистите список сайтов", node.Id));
            }

            if (sites && has.Contains(AgentTools.WebSearch))
            {
                issues.Add(new GraphIssue("sites-with-web-search", $"Агент «{agent.Name}»: поиск в сети ходит мимо списка сайтов — уберите поиск или очистите список сайтов", node.Id));
            }

            if (sites && mcp)
            {
                issues.Add(new GraphIssue("sites-with-mcp", $"Агент «{agent.Name}»: MCP-серверы ходят в сеть мимо списка сайтов — уберите MCP или очистите список сайтов", node.Id));
            }

            if (folders && mcp)
            {
                issues.Add(new GraphIssue("folders-with-mcp", $"Агент «{agent.Name}»: инструменты MCP работают вне списка папок — уберите MCP или очистите список папок", node.Id));
            }

            if (has.Contains(AgentTools.Sandbox) && !context.HyperlightEnabled)
            {
                issues.Add(new GraphIssue("sandbox-disabled", $"Агент «{agent.Name}»: «Код в песочнице» включён, а Hyperlight в настройках приложения выключен — включите его или снимите галочку", node.Id));
            }

            if (has.Contains(AgentTools.Sandbox) && agent.Folders.Count > 1)
            {
                issues.Add(new GraphIssue("sandbox-one-folder", $"Агент «{agent.Name}»: песочнице можно отдать только одну папку, а задано {agent.Folders.Count} — оставьте одну или уберите песочницу", node.Id));
            }

            if (context.SandboxNeedsFileWrite && has.Contains(AgentTools.Sandbox) && !has.Contains(AgentTools.FileWrite))
            {
                issues.Add(new GraphIssue("sandbox-needs-write", $"Агент «{agent.Name}»: песочница пишет в смонтированные папки, «только чтение» ей не обеспечить — добавьте «Запись файлов» или уберите песочницу", node.Id));
            }
        }

        return issues;
    }

    /// <summary>
    /// Начальный узел — единственный узел без входящих связей, не считая связей с пределом повторов и петель.
    /// <see langword="null"/> — таких узлов нет или их несколько.
    /// </summary>
    public static string? StartNodeId(WorkflowGraph graph)
    {
        var entered = graph.Edges.Where(e => e.MaxRepeats is null && e.From != e.To).Select(e => e.To).ToHashSet(StringComparer.Ordinal);
        var starts = graph.Nodes.Select(n => n.Id).Where(id => !entered.Contains(id)).Distinct(StringComparer.Ordinal).Take(2).ToList();
        return starts.Count == 1 ? starts[0] : null;
    }

    /// <summary>Строка для карточки узла: что агенту доступно и чем ограничено.</summary>
    public static string PermissionSummary(AgentDefinition agent)
    {
        // Оболочка пишет файлы и ходит в сеть сама, поэтому остальное уже неважно.
        if (agent.Tools.Contains(AgentTools.Shell))
        {
            return "полный доступ (оболочка)";
        }

        var access = agent.Tools is [AgentTools.FileRead]
            ? "только чтение"
            : agent.Tools.Count == 0
                ? "без инструментов"
                : string.Join(", ", agent.Tools.Select(t => t switch
                {
                    AgentTools.FileRead => "чтение",
                    AgentTools.FileWrite => "запись",
                    AgentTools.Sandbox => "песочница",
                    AgentTools.WebSearch => "поиск в сети",
                    _ when t.StartsWith(AgentTools.McpPrefix, StringComparison.Ordinal) => "MCP " + t[AgentTools.McpPrefix.Length..],
                    _ => t,
                }));
        return string.Join(" · ", new[] { access, string.Join(", ", agent.Folders), string.Join(", ", agent.Sites) }.Where(p => p.Length > 0));
    }
}
