using System.Runtime.CompilerServices;
using Freehand.Core;
using Freehand.Core.Designer;
using Microsoft.Extensions.AI;

namespace Freehand.Agents.Host;

/// <summary>Узел в вопросе о доверии: что за агент и что ему разрешено.</summary>
/// <param name="NodeId">Id узла.</param>
/// <param name="Agent">Агент узла со всеми его разрешениями.</param>
/// <param name="ToolNames">Имена инструментов, которые агент получит на деле.</param>
/// <param name="Model">Модель, которой уйдут задача и прочитанные агентом файлы.</param>
public sealed record GraphTrustNode(string NodeId, AgentDefinition Agent, IReadOnlyList<string> ToolNames, ModelSelection Model);

/// <summary>Вопрос о доверии к графу из рабочей папки.</summary>
/// <param name="Graph">Граф, который просят запустить.</param>
/// <param name="Nodes">Все его узлы.</param>
/// <param name="ProjectSkills">Скиллы из рабочей папки, которыми пользуются агенты графа.</param>
/// <param name="ChatModel">Модель чата на момент запуска: с ней человек сверяет модели узлов.</param>
public sealed record GraphTrustPrompt(
    WorkflowGraph Graph, IReadOnlyList<GraphTrustNode> Nodes, IReadOnlyList<SkillDefinition> ProjectSkills, ModelSelection ChatModel);

/// <summary>
/// Один запуск графа приложением. Здесь стоят все проверки до первого узла — схема, наличие скиллов, MCP-серверов, папок и
/// моделей, доверие к файлам проекта: и кнопка «Запустить», и команда <c>/имя</c> проходят через них.
/// </summary>
/// <param name="settings">Настройки приложения.</param>
/// <param name="workingDirectory">Рабочая папка.</param>
/// <param name="freehandHome">Домашняя папка: в ней хранятся согласия.</param>
/// <param name="skills">Скиллы приложения.</param>
/// <param name="mcpStatuses">Состояние MCP-серверов.</param>
/// <param name="mcpTools">Инструменты подключённых MCP-серверов.</param>
/// <param name="selectModel">Модель по значению <see cref="AgentDefinition.Model"/>; <see langword="null"/> — модель чата.</param>
/// <param name="clientFactory">Клиент модели без обёртки координатора.</param>
/// <param name="coordinator">Общий с приложением координатор.</param>
/// <param name="hooks">Хуки приложения.</param>
/// <param name="shellTimeoutSeconds">Таймаут команды оболочки.</param>
public sealed class GraphRunHost(
    FreehandSettings settings,
    string workingDirectory,
    string freehandHome,
    SkillRegistry skills,
    IReadOnlyList<McpServerStatus> mcpStatuses,
    IReadOnlyList<AIFunction> mcpTools,
    Func<string?, ModelSelection> selectModel,
    Func<ModelSelection, IChatClient> clientFactory,
    AgentCoordinator coordinator,
    FreehandHooks? hooks = null,
    int shellTimeoutSeconds = 120)
{
    /// <summary>
    /// Проверяет и исполняет граф. Поток всегда кончается ровно одним <see cref="RunFinished"/>; отказ до запуска — тоже он.
    /// </summary>
    /// <param name="graph">Граф.</param>
    /// <param name="agents">Агенты на момент запуска.</param>
    /// <param name="task">Текст задачи.</param>
    /// <param name="approve">
    /// Кого спрашивать о действиях узлов. После отмены или остановки запуска ответа больше не ждут: действие отклонено.
    /// </param>
    /// <param name="askTrust">Кого спрашивать о доверии к файлам проекта; <see langword="null"/> — некого, значит, отказ.</param>
    /// <param name="ct">Отмена запуска.</param>
    public async IAsyncEnumerable<GraphRunEvent> RunAsync(
        WorkflowGraph graph,
        IReadOnlyList<AgentDefinition> agents,
        string task,
        NodeApprovalHandler approve,
        Func<GraphTrustPrompt, Task<bool>>? askTrust,
        [EnumeratorCancellation] CancellationToken ct)
    {
        // Встроенный провайдер и сервер из настроек могут называться одинаково, поэтому группировка, а не словарь по имени.
        var toolsByName = mcpTools.ToLookup(t => t.Name, StringComparer.Ordinal);
        var servers = mcpStatuses.Where(s => s.Connected).GroupBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(
            g => g.Key,
            IReadOnlyList<AIFunction> (g) => [.. g.SelectMany(s => s.ToolNames).Distinct(StringComparer.Ordinal).SelectMany(n => toolsByName[n])],
            StringComparer.OrdinalIgnoreCase);

        // Команды чата знает только интерфейс: занятое ими имя он не даёт сохранить, а разбор «/имя» находит команду раньше графа.
        var validation = new GraphValidationContext(settings.Hyperlight.Enabled,
            skills.Skills.Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase));

        using var runner = new NodeAgentRunner(settings, workingDirectory, skills, servers, selectModel, clientFactory, coordinator,
            async (node, agent, tool, arguments, token) =>
            {
                // Движок объявляет конец только после конца всех узлов. Поэтому ожидание человека обрывается здесь, даже если
                // обработчик токена не слушает: иначе «Стоп» и ошибка соседнего узла ждали бы ответа на ненужный вопрос.
                try
                {
                    token.ThrowIfCancellationRequested();
                    return await approve(node, agent, tool, arguments, token).WaitAsync(token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return false;
                }
            },
            hooks, shellTimeoutSeconds, freehandHome);

        // Проверка читает диск, а вызывают нас из потока интерфейса.
        var refusal = await Task.Run(() => this.CheckAsync(graph, agents, validation, servers, runner, askTrust, ct), CancellationToken.None);
        if (refusal is not null)
        {
            yield return refusal;
            yield break;
        }

        var limit = settings.Coordinator.ToCoordinatorOptions().SubagentResultMaxChars;
        await foreach (var e in new GraphRunner(runner.InvokeAsync, limit, validation).RunAsync(graph, agents, task, ct))
        {
            yield return e;
        }
    }

    /// <summary>Почему граф запускать нельзя; <see langword="null"/> — можно.</summary>
    private async Task<RunFinished?> CheckAsync(
        WorkflowGraph graph,
        IReadOnlyList<AgentDefinition> agents,
        GraphValidationContext validation,
        IReadOnlyDictionary<string, IReadOnlyList<AIFunction>> servers,
        NodeAgentRunner runner,
        Func<GraphTrustPrompt, Task<bool>>? askTrust,
        CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            var issues = GraphValidator.Validate(graph, agents, validation).Select(i => i.Message).ToList();
            var nodes = new List<GraphTrustNode>();

            // Чего схема не видит: иначе узел упал бы, когда предыдущие уже отработали.
            foreach (var node in issues.Count > 0 ? [] : graph.Nodes)
            {
                var agent = agents.First(a => a.Name == node.Agent);
                var problems = agent.Skills.Where(s => !skills.TryGet(s, out _)).Select(s => $"скилл «{s}» не найден").ToList();
                foreach (var server in agent.Tools.Where(t => t.StartsWith(AgentTools.McpPrefix, StringComparison.Ordinal)).Select(t => t[AgentTools.McpPrefix.Length..]))
                {
                    if (!servers.ContainsKey(server))
                    {
                        var status = mcpStatuses.FirstOrDefault(s => s.Name.Equals(server, StringComparison.OrdinalIgnoreCase));
                        problems.Add($"MCP-сервер «{server}» не подключён" + (status?.Error is { } error ? $" ({error})" : ""));
                    }
                }

                try
                {
                    var folders = new FolderLimitedFileStore(workingDirectory, agent.Folders).Folders;
                    if (agent.Tools.Contains(AgentTools.Sandbox) && !Directory.Exists(folders[0]))
                    {
                        problems.Add($"папки песочницы «{folders[0]}» нет на диске");
                    }

                    var model = selectModel(agent.Model);
                    var toolNames = runner.ToolNamesFor(agent);
                    if (toolNames.GroupBy(n => n, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } twice)
                    {
                        problems.Add($"инструмент «{twice.Key}» приходит из двух источников — уберите один из них");
                    }

                    nodes.Add(new GraphTrustNode(node.Id, agent, toolNames, model));
                }
                catch (Exception e) when (e is InvalidOperationException or ArgumentException)
                {
                    problems.Add(e.Message);
                }

                issues.AddRange(problems.Select(p => $"узел {agent.Name} ({node.Id}): {p}"));
            }

            if (issues.Count > 0)
            {
                return new RunFinished(GraphRunStatus.NodeFailed, "Граф не запущен: " + string.Join("; ", issues), []);
            }

            // У корня диска разделитель уже есть; второй не совпал бы ни с одним путём.
            var root = Path.GetFullPath(workingDirectory);
            root = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;

            // Скилл ищем тем же TryGet, что и запуск узла: иначе имя с пробелом нашлось бы там, а в вопрос не попало.
            var projectSkills = nodes.SelectMany(n => n.Agent.Skills)
                .Select(name => skills.TryGet(name, out var skill) ? skill : null).OfType<SkillDefinition>().Distinct()
                .Where(s => Path.GetFullPath(s.FilePath).StartsWith(root,
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)).ToList();

            // Проектный скилл перекрывает одноимённый домашний и исполняется как промпт, поэтому тоже требует согласия.
            if (!graph.IsProject && !nodes.Any(n => n.Agent.IsProject) && projectSkills.Count == 0)
            {
                return null;
            }

            var fingerprint = GraphTrust.Fingerprint(graph, agents, projectSkills);
            if (GraphTrust.IsTrusted(freehandHome, fingerprint))
            {
                return null;
            }

            if (askTrust is null || !await askTrust(new GraphTrustPrompt(graph, nodes, projectSkills, selectModel(null))).WaitAsync(ct))
            {
                return new RunFinished(GraphRunStatus.Cancelled, "Граф не запущен: нет согласия на запуск агентов из папки проекта", []);
            }

            // Скиллы читаются с диска при загрузке: согласие дано тому, что было до вопроса.
            if (GraphTrust.Fingerprint(graph, agents, projectSkills) != fingerprint)
            {
                return new RunFinished(GraphRunStatus.NodeFailed, "Граф не запущен: пока вы отвечали, скиллы проекта изменились — запустите ещё раз", []);
            }

            GraphTrust.Trust(freehandHome, fingerprint);
            return null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new RunFinished(GraphRunStatus.Cancelled, "Запуск графа отменён", []);
        }
        catch (Exception e)
        {
            return new RunFinished(GraphRunStatus.NodeFailed, $"Граф не запущен: {e.Message}", []);
        }
    }
}
