#pragma warning disable MAAI001

using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Freehand.Core;
using Freehand.Core.Designer;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Hyperlight;
using Microsoft.Extensions.AI;

namespace Freehand.Agents.Host;

/// <summary>Запрос одобрения действия узла; true — выполнить.</summary>
public delegate Task<bool> NodeApprovalHandler(string nodeId, string agent, string toolName, string argumentsPreview, CancellationToken ct);

/// <summary>
/// Запуск агента узла дизайнера. Инструменты агента — ровно выданные в <see cref="AgentDefinition.Tools"/>: они собираются
/// здесь одним списком, и ни одного другого источника инструментов (память, todo, каталог приложения, <c>delegate_task</c>)
/// у агента нет.
/// </summary>
public sealed class NodeAgentRunner : IDisposable
{
    private static readonly string[] ReadTools =
        [FileAccessProvider.ReadFileToolName, FileAccessProvider.ReadLinesToolName, FileAccessProvider.LsToolName, FileAccessProvider.GrepToolName];

    private static readonly string[] WriteTools = [FileAccessProvider.WriteToolName, FileAccessProvider.DeleteFileToolName];

    // Правка на месте выдаёт содержимое: замена строки на саму себя отвечает, есть ли она в файле, и файл подбирается
    // посимвольно. Поэтому эти инструменты требуют обоих разрешений — и чтения, и записи.
    private static readonly string[] EditTools = [FileAccessProvider.ReplaceToolName, FileAccessProvider.ReplaceLinesToolName];

    private static readonly JsonSerializerOptions PreviewJson = new(AIJsonUtilities.DefaultOptions)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,   // одобряющий видит текст, а не \u0430
    };

    private readonly FreehandSettings settings;
    private readonly string workingDirectory;
    private readonly SkillRegistry skills;
    private readonly IReadOnlyDictionary<string, IReadOnlyList<AIFunction>> mcpTools;
    private readonly Func<string?, ModelSelection> selectModel;
    private readonly Func<ModelSelection, IChatClient> clientFactory;
    private readonly AgentCoordinator coordinator;
    private readonly NodeApprovalHandler approve;
    private readonly FreehandHooks? hooks;
    private readonly int shellTimeoutSeconds;
    private readonly string freehandHome;

    // Общие скиллы пользователя: тот же путь, что в SkillRegistry.Discover.
    private readonly string userSkills = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".agents", "skills");
    private readonly Lazy<Shell> shell = new(Shell.Detect);

    /// <summary>Создаёт запуск агентов узлов. Переданные объекты принадлежат вызывающему.</summary>
    /// <param name="settings">Настройки: Hyperlight, предел итераций harness, число скиллов в промпте.</param>
    /// <param name="workingDirectory">Рабочая папка: корень файловых инструментов и списка папок агента.</param>
    /// <param name="skills">Все скиллы приложения; агент увидит только отмеченные.</param>
    /// <param name="mcpTools">Инструменты подключённых MCP-серверов по имени сервера.</param>
    /// <param name="selectModel">Модель по значению <see cref="AgentDefinition.Model"/>; <see langword="null"/> — модель чата.</param>
    /// <param name="clientFactory">Клиент модели без обёртки координатора: её добавляет этот класс.</param>
    /// <param name="coordinator">Общий с приложением координатор: он ограничивает параллельные запросы к модели.</param>
    /// <param name="approve">Кого спрашивать об одобрении.</param>
    /// <param name="hooks">Хуки приложения; при принуждении их запреты действуют и на агентов узлов.</param>
    /// <param name="shellTimeoutSeconds">Таймаут команды оболочки, если модель не задала свой.</param>
    /// <param name="freehandHome">
    /// Домашняя папка Freehand; <see langword="null"/> — <see cref="FreehandPaths.Home"/>. Если она внутри рабочей, узлы в неё не пишут.
    /// </param>
    public NodeAgentRunner(
        FreehandSettings settings,
        string workingDirectory,
        SkillRegistry skills,
        IReadOnlyDictionary<string, IReadOnlyList<AIFunction>> mcpTools,
        Func<string?, ModelSelection> selectModel,
        Func<ModelSelection, IChatClient> clientFactory,
        AgentCoordinator coordinator,
        NodeApprovalHandler approve,
        FreehandHooks? hooks = null,
        int shellTimeoutSeconds = 120,
        string? freehandHome = null)
    {
        this.settings = settings;
        this.workingDirectory = Path.GetFullPath(workingDirectory);
        this.skills = skills;
        this.mcpTools = mcpTools;
        this.selectModel = selectModel;
        this.clientFactory = clientFactory;
        this.coordinator = coordinator;
        this.approve = approve;
        this.hooks = hooks;
        this.shellTimeoutSeconds = shellTimeoutSeconds;
        this.freehandHome = freehandHome ?? FreehandPaths.Home();
    }

    /// <summary>
    /// Имена инструментов, которые получит агент. Это и есть источник набора: <see cref="InvokeAsync"/> отказывается
    /// запускать агента, если собранный набор от него отличается. Неподключённый MCP-сервер имён не даёт.
    /// </summary>
    /// <exception cref="InvalidOperationException">Агенту выдана оболочка, а на компьютере нет ни bash, ни pwsh.</exception>
    public IReadOnlyList<string> ToolNamesFor(AgentDefinition agent)
    {
        var names = new List<string>();
        foreach (var tool in agent.Tools.Distinct(StringComparer.Ordinal))
        {
            names.AddRange(tool switch
            {
                AgentTools.FileRead => ReadTools,
                AgentTools.FileWrite => agent.Tools.Contains(AgentTools.FileRead) ? [.. WriteTools, .. EditTools] : WriteTools,
                AgentTools.Shell => [this.shell.Value.Name],
                AgentTools.Sandbox => ["execute_code"],
                AgentTools.WebSearch => [new HostedWebSearchTool().Name],
                _ when tool.StartsWith(AgentTools.McpPrefix, StringComparison.Ordinal)
                    && this.mcpTools.TryGetValue(tool[AgentTools.McpPrefix.Length..], out var server) => server.Select(t => t.Name),
                _ => [],
            });
        }

        if (agent.Skills.Count > 0)
        {
            names.AddRange(["load_skill", "search_skills"]);
        }

        return names;
    }

    /// <summary>Запускает агента узла с чистым контекстом и возвращает его итоговый ответ.</summary>
    /// <exception cref="InvalidOperationException">
    /// Разрешения агента неисполнимы, выданного инструмента или скилла нет, либо агент не дал ответа.
    /// </exception>
    public async Task<string> InvokeAsync(GraphNode node, AgentDefinition agent, string input, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        // Интерфейс — не единственная защита: граф из одного узла даёт ровно правила разрешений этого агента.
        var issues = GraphValidator.Validate(
            new WorkflowGraph("node", [new GraphNode(node.Id, agent.Name, 0, 0)], []),
            [agent],
            new GraphValidationContext(this.settings.Hyperlight.Enabled, new HashSet<string>()));
        if (issues.Count > 0)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine, issues.Select(i => i.Message)));
        }

        // Список папок проверяется всегда, даже если файловых инструментов нет: неверная папка — не повод работать без неё.
        var files = new FolderLimitedFileStore(this.workingDirectory, agent.Folders,
            [
                .. this.settings.SkillDirectories, this.userSkills, this.freehandHome,
                Path.Combine(this.freehandHome, "skills"), AgentStore.HomeRoot(this.freehandHome),
            ]);
        var granted = agent.Tools.ToHashSet(StringComparer.Ordinal);
        var names = this.ToolNamesFor(agent);
        if (names.GroupBy(n => n, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } twice)
        {
            throw new InvalidOperationException($"Агент «{agent.Name}»: инструмент «{twice.Key}» приходит из двух источников — уберите один из них");
        }

        var selected = this.selectModel(agent.Model);
        using var client = this.coordinator.WrapClient(this.clientFactory(selected), selected.ToEndpointProfile,
            flowId: Guid.NewGuid().ToString("N"), agentRole: agent.Name);

        // Действия, о которых спрашивают, и чтение собираются порознь: спрашивать решает источник инструмента, а не его имя.
        var reading = new List<AIFunction>();
        var actions = new List<AIFunction>();
        using var fileProvider = new FileAccessProvider(files, new FileAccessProviderOptions
        {
            DisableReadOnlyToolApproval = true,
            DisableWriteToolApproval = true,
        });
        if (granted.Contains(AgentTools.FileRead) || granted.Contains(AgentTools.FileWrite))
        {
            // Провайдер отдаёт инструменты только через контекст вызова; агент в нём не используется, но обязателен.
            var context = await fileProvider.InvokingAsync(
                new AIContextProvider.InvokingContext(new ChatClientAgent(client), null, new AIContext()), ct);
            var all = context.Tools!.OfType<AIFunction>().Select(AIFunction (t) => new RefusalAsText(t)).ToList();
            reading.AddRange(all.Where(t => granted.Contains(AgentTools.FileRead) && ReadTools.Contains(t.Name)));
            actions.AddRange(all.Where(t => granted.Contains(AgentTools.FileWrite)
                && (WriteTools.Contains(t.Name) || (granted.Contains(AgentTools.FileRead) && EditTools.Contains(t.Name)))));
        }

        if (granted.Contains(AgentTools.Shell))
        {
            actions.Add(this.CreateShellTool());
        }

        using var sandbox = granted.Contains(AgentTools.Sandbox) ? this.CreateSandbox(agent, files.Folders[0]) : null;
        if (sandbox is not null)
        {
            actions.Add(sandbox);
        }

        foreach (var server in granted.Where(t => t.StartsWith(AgentTools.McpPrefix, StringComparison.Ordinal)).Select(t => t[AgentTools.McpPrefix.Length..]))
        {
            actions.AddRange(this.mcpTools.TryGetValue(server, out var tools)
                ? tools
                : throw new InvalidOperationException($"Агент «{agent.Name}»: MCP-сервер «{server}» не подключён"));
        }

        var instructions = agent.Prompt.Trim();
        if (agent.Skills.Count > 0)
        {
            // Отдельный реестр только из отмеченных скиллов: остальных для агента не существует.
            var allowed = new SkillRegistry(agent.Skills.Select(name => this.skills.TryGet(name, out var skill) && skill is not null
                ? skill
                : throw new InvalidOperationException($"Агент «{agent.Name}»: скилл «{name}» не найден")));
            reading.AddRange([allowed.CreateLoadTool(), allowed.CreateSearchTool()]);
            instructions += "\n\n" + allowed.BuildSystemPromptSection(this.settings.Coordinator.MaxInlineSkills);
        }

        var webSearch = granted.Contains(AgentTools.WebSearch);
        string[] webNames = webSearch ? [new HostedWebSearchTool().Name] : [];
        var ask = agent.Approval == AgentApproval.Ask;
        // Hyperlight:RequireApproval — требование пользователя ко всему приложению; «Выполнять сразу» у агента его не снимает.
        var asking = actions.Where(t => ask || (t == sandbox && this.settings.Hyperlight.RequireApproval)).ToHashSet();
        List<AIFunction> toolset = [.. reading, .. actions.Select(t => asking.Contains(t) ? new ApprovalRequiredAIFunction(t) : t)];
        if (!names.ToHashSet(StringComparer.Ordinal).SetEquals(toolset.Select(t => t.Name).Concat(webNames)))
        {
            throw new InvalidOperationException($"Агент «{agent.Name}»: собранный набор инструментов не совпал с выданным");
        }

        // Поиск исполняет провайдер модели внутри своего ответа, остановить отдельный запрос нельзя. Поэтому «спрашивать
        // меня» для него — один вопрос до запуска; отказ — агент работает без поиска.
        if (webSearch && ask)
        {
            webSearch = await this.approve(node.Id, agent.Name, webNames[0],
                "Поиск в сети на весь запуск узла: его выполняет провайдер модели, отдельных вопросов не будет", ct);
        }

        using var harness = new FreehandHarnessAgent(client, new FreehandHarnessOptions
        {
            ExplicitOnly = true,
            WorkingDirectory = this.workingDirectory,
            Instructions = instructions,
            AdditionalTools = toolset,
            EnableWebSearch = webSearch,
            EnableFileAccess = false,
            EnableTodoProvider = false,
            ContextWindow = selected.ContextLimit,
            MaxOutputTokens = selected.OutputLimit,
            Reasoning = selected.Reasoning,
            Pricing = selected.Pricing,
            MaximumIterationsPerRequest = this.settings.Harness.MaximumIterationsPerRequest > 0
                ? this.settings.Harness.MaximumIterationsPerRequest
                : null,
            Hooks = this.hooks,
        });

        // Запрос одобрения заканчивает поток; ответ уходит следующим запуском той же сессии.
        var session = await harness.CreateSessionAsync(ct);
        List<ChatMessage> next = [new(ChatRole.User, input)];
        while (true)
        {
            var updates = new List<AgentResponseUpdate>();
            await foreach (var update in harness.RunStreamingAsync(next, session, cancellationToken: ct))
            {
                updates.Add(update);
            }

            ct.ThrowIfCancellationRequested();
            var requests = updates.SelectMany(u => u.Contents).OfType<ToolApprovalRequestContent>().ToList();
            if (requests.Count == 0)
            {
                var text = HumanInputBridge.FinalText(updates.ToAgentResponse());
                return text.Length > 0 ? text : throw new InvalidOperationException($"Агент «{agent.Name}» вернул пустой ответ.");
            }

            var responses = new List<AIContent>();
            foreach (var request in requests)
            {
                // «Выполнять сразу» одобряет только выданное: запрос возможен, если одобрения требует сам MCP-инструмент.
                // Невидимые символы и смена направления письма показали бы одобряющему не ту команду, что выполнится, —
                // в вопросе они видны кодами.
                var preview = request.ToolCall is FunctionCallContent { Arguments: { } arguments }
                    ? string.Concat(JsonSerializer.Serialize(arguments, PreviewJson).EnumerateRunes().Select(r =>
                        Rune.GetUnicodeCategory(r) == UnicodeCategory.Format
                            ? string.Concat(r.ToString().Select(c => $"\\u{(int)c:x4}"))
                            : r.ToString()))
                    : "{}";
                var approved = request.ToolCall is FunctionCallContent call
                    && names.Contains(call.Name, StringComparer.Ordinal)
                    && (!asking.Any(t => t.Name == call.Name) || await this.approve(node.Id, agent.Name, call.Name, preview, ct));
                ct.ThrowIfCancellationRequested();
                responses.Add(request.CreateResponse(approved, approved ? null : "Пользователь не разрешил это действие."));
            }

            next = [new ChatMessage(ChatRole.User, responses)];
        }
    }

    /// <summary>Своих ресурсов нет: координатор, MCP-инструменты и хуки принадлежат вызывающему, остальное живёт один запуск.</summary>
    public void Dispose()
    {
    }

    private AIFunction CreateShellTool()
    {
        var shell = this.shell.Value;
        return AIFunctionFactory.Create(
            async (
                [Description("Command to run.")] string command,
                [Description("A clear, concise description of what this command does, in active voice and in the person's language.")] string description,
                [Description("Seconds before the command is killed, 1 to 86400.")] int? timeout_s = null,
                CancellationToken ct = default) =>
            {
                var timeout = timeout_s ?? this.shellTimeoutSeconds;
                if (string.IsNullOrWhiteSpace(command) || timeout is < 1 or > 86_400)
                {
                    return $"{shell.Name}: command must not be empty and timeout_s must be between 1 and 86400; nothing was run";
                }

                var result = await shell.RunAsync(command, timeout, this.workingDirectory, ct);
                const int Limit = 40_000;   // как AgentOptions.ToolOutputMaxChars
                var output = result.Output.Length <= Limit
                    ? result.Output.TrimEnd('\n', '\r')
                    : result.Output[..(Limit / 2)] + $"\n…[{result.Output.Length - Limit} chars truncated]…\n" + result.Output[^(Limit / 2)..];
                return output + "\n" + (result.TimedOut
                    ? $"[killed after {timeout}s timeout]"
                    : $"[exit {result.ExitCode}, {result.Duration.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)}s]");
            },
            name: shell.Name,
            description: $"Run a {shell.Name} command in {this.workingDirectory}. Returns combined stdout+stderr and the exit code; "
                + $"the process tree is killed after timeout_s seconds (default {this.shellTimeoutSeconds}).");
    }

    private HyperlightExecuteCodeFunction CreateSandbox(AgentDefinition agent, string folder)
    {
        if (!Directory.Exists(folder))
        {
            throw new InvalidOperationException($"Агент «{agent.Name}»: папки песочницы «{folder}» нет на диске");
        }

        // Песочница принимает только адреса со схемой; на голом домене она не запускается вовсе. Перенаправления она не
        // выполняет, поддомены не разрешает, без списка сайтов сети в ней нет.
        var sites = agent.Sites.Select(site =>
            Uri.TryCreate(site.Contains("://", StringComparison.Ordinal) ? site : "https://" + site, UriKind.Absolute, out var uri)
                && uri.Scheme is "http" or "https"
                ? new AllowedDomain(uri.AbsoluteUri)
                : throw new InvalidOperationException($"Агент «{agent.Name}»: «{site}» — не адрес сайта; нужен домен вида learn.microsoft.com"));

        // Из настроек приложения берётся только устройство песочницы. Монтирования, домены и инструменты приложения
        // агенту не передаются: их в его разрешениях нет.
        var app = this.settings.Hyperlight.ToFreehandOptions();
        return new HyperlightExecuteCodeFunction(new FreehandHyperlightOptions
        {
            Enabled = true,
            Backend = app.Backend,
            ModulePath = app.ModulePath,
            HeapSize = app.HeapSize,
            StackSize = app.StackSize,
            ExecutionTimeout = app.ExecutionTimeout,
            AllowedDomains = [.. sites],
        }.ToProviderOptions(folder));
    }

    /// <summary>Отказ файлового хранилища модель получает текстом: иначе она увидит безымянное «Function failed».</summary>
    private sealed class RefusalAsText(AIFunction inner) : DelegatingAIFunction(inner)
    {
        protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
        {
            try
            {
                return await base.InvokeCoreAsync(arguments, cancellationToken);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or ArgumentException or IOException)
            {
                return $"Отказ: {ex.Message}";
            }
        }
    }
}
