using System.ComponentModel;
using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Extensions.AI;

namespace Freehand.Core;

/// <summary>Настройки координатора агентов и управления потоками к LLM.</summary>
public sealed class AgentCoordinatorOptions
{
    /// <summary>Включить ли координатор потоков и защиту контекста.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Максимум одновременных LLM-запросов к локальному серверу (oMLX, llama.cpp, Ollama — по умолчанию 1).</summary>
    public int MaxConcurrentLocalRequests { get; init; } = 1;

    /// <summary>Максимум одновременных LLM-запросов к облачному провайдеру (OpenAI, Anthropic).</summary>
    public int MaxConcurrentCloudRequests { get; init; } = 3;

    /// <summary>Максимум автоматических повторов после <c>prefill_memory_exceeded</c> / <c>context_length_exceeded</c>.</summary>
    public int MaxOverflowRetries { get; init; } = 2;

    /// <summary>Разрешить ли основному агенту делегировать подзадачи изолированным субагентам (<c>delegate_task</c>).</summary>
    public bool EnableSubagents { get; init; } = true;

    /// <summary>Максимум ходов одного субагента по умолчанию.</summary>
    public int MaxSubagentTurns { get; init; } = 12;

    /// <summary>Максимальный размер итогового отчёта субагента, возвращаемого в контекст основного агента.</summary>
    public int SubagentResultMaxChars { get; init; } = 8_000;

    /// <summary>Сохранять задание роли целиком и останавливать запрос, не помещающийся после сжатия.</summary>
    public bool EnforceRoleBudget { get; init; }

    /// <summary>Пороги управления бюджетом контекста и компактификации.</summary>
    public ContextBudgetOptions Budget { get; init; } = new();
}

/// <summary>Профиль целевого LLM-endpoint для координатора потоков и бюджета контекста.</summary>
public sealed record LlmEndpointProfile(
    string ProviderName,
    string ProviderType,
    string ModelId,
    Uri? BaseUrl,
    int? ContextLimit,
    int? OutputLimit,
    int? PrefillTokenLimit = null)
{
    /// <summary>Ключ группировки подключений для шлюза конкурентности и адаптивных лимитов.</summary>
    public string EndpointKey => this.BaseUrl is not null
        ? $"{this.BaseUrl.Scheme}://{this.BaseUrl.Authority}"
        : $"cloud:{this.ProviderType.ToLowerInvariant()}";

    /// <summary>Является ли endpoint локальным сервером (localhost / loopback / приватная сеть).</summary>
    public bool IsLocalEndpoint => IsLocalUri(this.BaseUrl);

    /// <summary>Определяет, указывает ли адрес на локальный или внутрисетевой LLM-сервер.</summary>
    public static bool IsLocalUri(Uri? uri)
    {
        if (uri is null)
        {
            return false;
        }

        if (uri.IsLoopback || uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (IPAddress.TryParse(uri.Host, out var ip))
        {
            if (IPAddress.IsLoopback(ip))
            {
                return true;
            }

            var bytes = ip.GetAddressBytes();
            if (bytes.Length == 4)
            {
                // 10.0.0.0/8, 172.16.0.0/12, 192.168.0.0/16
                return bytes[0] == 10
                    || (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31)
                    || (bytes[0] == 192 && bytes[1] == 168);
            }
        }

        return uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Текущее состояние потока запросов к LLM в координаторе.</summary>
public enum LlmFlowState
{
    Queued,
    Running,
    Retrying,
    Completed,
    Cancelled,
    Failed,
}

/// <summary>Снимок одного зарегистрированного потока (основного агента или субагента) в координаторе.</summary>
public sealed record LlmFlowSnapshot(
    string FlowId,
    string AgentRole,
    string? ParentFlowId,
    string ModelId,
    string ProviderName,
    bool IsLocalEndpoint,
    LlmFlowState State,
    DateTimeOffset StartedAt,
    DateTimeOffset? CompletedAt,
    int RequestsCount,
    int CompactionCount,
    int OverflowRetryCount,
    long TotalInputTokens,
    long TotalCachedTokens,
    long TotalOutputTokens,
    PromptBreakdown? LastBreakdown,
    string? LastNotice);

/// <summary>Событие координатора агентов для журнала, хуков и UI.</summary>
public abstract record CoordinatorEvent;

/// <summary>Предполётная (и постполётная) детализация отправленного в LLM промпта.</summary>
public sealed record CoordinatorPromptProfiledEvent(PromptBreakdown Breakdown, bool IsPostResponse = false) : CoordinatorEvent;

/// <summary>Адаптация контекста/лимита координатором (прунинг, компактификация, снижение prefill-лимита, retry).</summary>
public sealed record CoordinatorContextAdaptedEvent(string FlowId, string Message, bool IsWarning = false) : CoordinatorEvent;

/// <summary>Жизненный цикл изолированного субагента (запуск, завершение, ошибка).</summary>
public sealed record CoordinatorSubagentEvent(string FlowId, string Role, string Status, string Summary) : CoordinatorEvent;

/// <summary>
/// Параметры делегирования подзадачи субагенту через инструмент <c>delegate_task</c>.
/// </summary>
public sealed record SubagentTaskRequest(
    string Role,
    string Task,
    IReadOnlyList<string>? RequestedTools,
    int MaxTurns);

/// <summary>
/// Координатор агентов: единая точка управления всеми потоками к LLM, бюджетом контекстов,
/// динамическим каталогом инструментов и изолированными субагентами.
/// </summary>
public sealed class AgentCoordinator : IDisposable
{
    /// <summary>Имя инструмента делегирования подзадачи изолированному субагенту.</summary>
    public const string DelegateTaskToolName = "delegate_task";

    private const int MaxStoredFlows = 64;

    private readonly Lock gate = new();
    private readonly AgentCoordinatorOptions options;
    private readonly Dictionary<string, SemaphoreSlim> endpointGates = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, MutableFlowState> flows = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> flowOrder = [];
    private PromptBreakdown? lastPromptBreakdown;
    private bool disposed;

    /// <summary>Создаёт координатор с менеджером контекста и динамическим каталогом инструментов.</summary>
    public AgentCoordinator(
        DynamicToolCatalog? toolCatalog = null,
        AgentCoordinatorOptions? options = null)
    {
        this.options = options ?? new AgentCoordinatorOptions();
        this.ToolCatalog = toolCatalog ?? new DynamicToolCatalog();
        this.BudgetManager = new ContextBudgetManager(this.options.Budget);
    }

    /// <summary>Событие координатора (детализация промпта, адаптация контекста, жизненный цикл субагентов).</summary>
    public event Action<CoordinatorEvent>? Event;

    /// <summary>Настройки координатора.</summary>
    public AgentCoordinatorOptions Options => this.options;

    /// <summary>Менеджер бюджета контекста и адаптивных prefill-лимитов.</summary>
    public ContextBudgetManager BudgetManager { get; }

    /// <summary>Динамический каталог внешних MCP-инструментов.</summary>
    public DynamicToolCatalog ToolCatalog { get; }

    /// <summary>Последняя детализация отправленного промпта (для <c>/context</c> и отчётов об ошибках).</summary>
    public PromptBreakdown? LastPromptBreakdown
    {
        get
        {
            lock (this.gate)
            {
                return this.lastPromptBreakdown;
            }
        }
    }

    /// <summary>Возвращает снимки всех активных и недавних потоков LLM (новые сверху).</summary>
    public IReadOnlyList<LlmFlowSnapshot> GetFlows()
    {
        lock (this.gate)
        {
            var list = new List<LlmFlowSnapshot>(this.flowOrder.Count);
            for (var i = this.flowOrder.Count - 1; i >= 0; i--)
            {
                if (this.flows.TryGetValue(this.flowOrder[i], out var state))
                {
                    list.Add(state.ToSnapshot());
                }
            }

            return list;
        }
    }

    /// <summary>
    /// Оборачивает клиент <see cref="IChatClient"/> в координируемый шлюз: контроль конкурентности потоков,
    /// предполётная детализация промпта, санитация/прунинг/компакция контекста и авто-восстановление при переполнении.
    /// </summary>
    public IChatClient WrapClient(
        IChatClient inner,
        Func<LlmEndpointProfile> profileProvider,
        string flowId = "main",
        string agentRole = "primary",
        string? parentFlowId = null,
        Action<IReadOnlyList<ChatMessage>, string>? onContextCompacted = null,
        Func<IReadOnlyList<AITool>?>? refreshTools = null)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(profileProvider);
        return new CoordinatedChatClient(
            this,
            inner,
            profileProvider,
            flowId,
            agentRole,
            parentFlowId,
            onContextCompacted,
            refreshTools);
    }

    /// <summary>Создаёт инструмент <c>delegate_task</c> для запуска изолированного субагента с чистым контекстом.</summary>
    public AIFunction CreateDelegateTool(Func<SubagentTaskRequest, CancellationToken, Task<string>> executeSubagent)
    {
        ArgumentNullException.ThrowIfNull(executeSubagent);
        return AIFunctionFactory.Create(
            async (
                [Description("Specialist role: 'coder' (shell/files), 'tester' (tests/verification), 'reviewer' (code review), or 'researcher' (web/MCP lookup).")] string role,
                [Description("Clear, self-contained task description including all necessary paths, requirements, and expected output format.")] string task,
                [Description("Optional comma-separated exact MCP tool names to attach to this subagent (leave empty for role defaults).")] string? tools = null,
                [Description("Optional max turns for the subagent (1..20, default 10).")] int? maxTurns = null,
                CancellationToken cancellationToken = default) =>
            {
                if (string.IsNullOrWhiteSpace(task))
                {
                    return "[delegate_task error] Task description is required.";
                }

                var normalizedRole = NormalizeSubagentRole(role);
                var requestedTools = string.IsNullOrWhiteSpace(tools)
                    ? null
                    : tools.Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                var clampedTurns = Math.Clamp(maxTurns ?? this.options.MaxSubagentTurns, 1, 20);
                var request = new SubagentTaskRequest(normalizedRole, task.Trim(), requestedTools, clampedTurns);
                return await executeSubagent(request, cancellationToken);
            },
            name: DelegateTaskToolName,
            description: "Delegate a self-contained subtask to an isolated subagent with its own clean context and minimal tools to avoid bloating the main conversation context. Returns a concise result.");
    }

    /// <summary>
    /// Запускает изолированного субагента на базе ядра <see cref="Agent"/> со своей чистой папкой сессии,
    /// узким набором инструментов и единым шлюзом координатора к LLM.
    /// </summary>
    public async Task<string> RunSubagentAsync(
        SubagentTaskRequest request,
        IChatClient rawClient,
        LlmEndpointProfile profile,
        string workingDirectory,
        string parentSessionDirectory,
        Shell? shell,
        SkillRegistry? skills,
        int defaultTimeoutSeconds,
        ReasoningOptions? reasoning,
        CancellationToken cancellationToken = default)
    {
        var flowId = $"sub-{request.Role}-{Guid.NewGuid().ToString("N")[..6]}";
        var subSessionDir = Path.Combine(parentSessionDirectory, "subagents", flowId);
        Directory.CreateDirectory(subSessionDir);

        this.EmitEvent(new CoordinatorSubagentEvent(
            flowId,
            request.Role,
            "started",
            request.Task.Length > 140 ? request.Task[..140] + "…" : request.Task));

        // Подбираем минимально необходимый набор инструментов для выбранной роли субагента.
        var subTools = new List<AIFunction>();
        if (request.Role == "researcher")
        {
            if (skills is not null)
            {
                subTools.Add(skills.CreateSearchTool());
                subTools.Add(skills.CreateLoadTool());
            }

            subTools.AddRange(this.ToolCatalog.SelectToolsForSubagent(request.RequestedTools, request.Task, maxTools: 4));
        }
        else if (request.RequestedTools is { Count: > 0 })
        {
            subTools.AddRange(this.ToolCatalog.SelectToolsForSubagent(request.RequestedTools, searchQuery: null, maxTools: 4));
        }

        var roleInstructions = BuildSubagentInstructions(request.Role, request.MaxTurns);
        var subProfile = profile with
        {
            // Ограничиваем потолок контекста субагента, чтобы он оставался компактным и не перегружал oMLX.
            PrefillTokenLimit = profile.PrefillTokenLimit is { } pl
                ? Math.Min(pl, 24_000)
                : (profile.ContextLimit is > 32_000 ? 24_000 : profile.ContextLimit),
        };

        var managedClient = this.WrapClient(
            rawClient,
            () => subProfile,
            flowId: flowId,
            agentRole: $"subagent:{request.Role}",
            parentFlowId: "main");

        var subAgent = new Agent(managedClient, new AgentOptions
        {
            WorkingDirectory = workingDirectory,
            SessionDirectory = subSessionDir,
            Shell = shell,
            DefaultTimeoutSeconds = defaultTimeoutSeconds,
            ToolOutputMaxChars = 16_000,
            ContextWindow = subProfile.ContextLimit,
            ChatOptions = new ChatOptions
            {
                MaxOutputTokens = subProfile.OutputLimit,
                Reasoning = reasoning,
            },
            AdditionalTools = subTools,
            AdditionalSystemPrompt = roleInstructions,
            MaxTurns = request.MaxTurns,
        });

        try
        {
            var reply = await subAgent.RunAsync(request.Task, cancellationToken);
            var trimmed = string.IsNullOrWhiteSpace(reply) ? "(субагент завершил работу без текстового ответа)" : reply.Trim();
            if (trimmed.Length > this.options.SubagentResultMaxChars)
            {
                trimmed = trimmed[..this.options.SubagentResultMaxChars]
                    + $"\n…[отчёт субагента усечён на {trimmed.Length - this.options.SubagentResultMaxChars} симв. для экономии контекста]";
            }

            var usage = subAgent.Usage;
            var header = string.Create(
                CultureInfo.InvariantCulture,
                $"[subagent:{request.Role} {flowId} | turns={usage.Turn}, in={usage.InputTokens:N0}, out={usage.OutputTokens:N0}]");
            this.EmitEvent(new CoordinatorSubagentEvent(flowId, request.Role, "completed", header));
            return $"{header}\n{trimmed}";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            this.EmitEvent(new CoordinatorSubagentEvent(flowId, request.Role, "cancelled", "Отменён пользователем."));
            throw;
        }
        catch (Exception ex)
        {
            this.EmitEvent(new CoordinatorSubagentEvent(flowId, request.Role, "failed", ex.Message));
            return $"[subagent:{request.Role} {flowId} error] {ex.Message}";
        }
    }

    /// <summary>Формирует сводку работы координатора, активных потоков, лимитов и каталога инструментов.</summary>
    public string FormatStatusReport()
    {
        var sb = new StringBuilder();
        var catalog = this.ToolCatalog.GetSnapshot();
        var learned = this.BudgetManager.LearnedPrefillLimits;
        var flowSnapshots = this.GetFlows();

        sb.AppendLine($"Координатор агентов: {(this.options.Enabled ? "активен" : "выключен")}");
        sb.AppendLine(string.Create(
            CultureInfo.InvariantCulture,
            $"Лимиты конкурентности LLM: локальные={this.options.MaxConcurrentLocalRequests}, облачные={this.options.MaxConcurrentCloudRequests}, авто-повторы={this.options.MaxOverflowRetries}"));
        sb.AppendLine(string.Create(
            CultureInfo.InvariantCulture,
            $"Каталог MCP-инструментов: {(catalog.IsOnDemandMode ? "on-demand" : "прямой")} | всего={catalog.TotalExternalTools} (≈{catalog.TotalExternalTokens:N0} ток.), активно={catalog.ActiveExternalTools} (≈{catalog.ActiveExternalTokens:N0} ток.), экономия≈{catalog.SavedTokens:N0} ток."));

        if (catalog.ActiveToolNames.Count > 0)
        {
            sb.AppendLine($"Активные MCP-инструменты: {string.Join(", ", catalog.ActiveToolNames)}");
        }

        if (learned.Count > 0)
        {
            sb.AppendLine("Адаптивные prefill-лимиты:");
            foreach (var pair in learned)
            {
                sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"  • {pair.Key} -> {pair.Value:N0} ток."));
            }
        }

        if (flowSnapshots.Count > 0)
        {
            sb.AppendLine($"Потоки к LLM (последние {Math.Min(flowSnapshots.Count, 8)}):");
            foreach (var f in flowSnapshots.Take(8))
            {
                sb.AppendLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"  • {f.FlowId} [{f.AgentRole}] {f.State} | {f.ModelId} | req={f.RequestsCount}, compact={f.CompactionCount}, retry={f.OverflowRetryCount}, in={f.TotalInputTokens:N0}, out={f.TotalOutputTokens:N0}"));
            }
        }

        return sb.ToString().TrimEnd();
    }

    /// <summary>Строит компактную подсказку для системного промпта о координации инструментов и субагентов.</summary>
    public string? BuildCoordinatorPromptSection()
    {
        var sections = new List<string>();
        if (this.ToolCatalog.BuildSystemPromptSection() is { } catalogSection)
        {
            sections.Add(catalogSection);
        }

        if (this.options.EnableSubagents)
        {
            sections.Add(
                "Context protection & subagents: for large self-contained subtasks (web research with MCP tools, writing/running test suites, reviewing many files), "
                + "use `delegate_task` to run a specialist subagent (`coder`, `tester`, `reviewer`, `researcher`) in an isolated clean context so your main context stays compact.");
        }

        return sections.Count == 0 ? null : string.Join("\n\n", sections);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (this.disposed)
        {
            return;
        }

        this.disposed = true;
        lock (this.gate)
        {
            foreach (var sem in this.endpointGates.Values)
            {
                sem.Dispose();
            }

            this.endpointGates.Clear();
        }
    }

    private SemaphoreSlim GetEndpointGate(LlmEndpointProfile profile)
    {
        lock (this.gate)
        {
            if (!this.endpointGates.TryGetValue(profile.EndpointKey, out var sem))
            {
                var limit = profile.IsLocalEndpoint
                    ? Math.Max(1, this.options.MaxConcurrentLocalRequests)
                    : Math.Max(1, this.options.MaxConcurrentCloudRequests);
                sem = new SemaphoreSlim(limit, limit);
                this.endpointGates[profile.EndpointKey] = sem;
            }

            return sem;
        }
    }

    private MutableFlowState GetOrCreateFlow(string flowId, string agentRole, string? parentFlowId, LlmEndpointProfile profile)
    {
        lock (this.gate)
        {
            if (!this.flows.TryGetValue(flowId, out var flow))
            {
                flow = new MutableFlowState(flowId, agentRole, parentFlowId, profile.ModelId, profile.ProviderName, profile.IsLocalEndpoint);
                this.flows[flowId] = flow;
                this.flowOrder.Add(flowId);
                while (this.flowOrder.Count > MaxStoredFlows)
                {
                    var oldest = this.flowOrder[0];
                    this.flowOrder.RemoveAt(0);
                    this.flows.Remove(oldest);
                }
            }
            else
            {
                flow.ModelId = profile.ModelId;
                flow.ProviderName = profile.ProviderName;
                flow.IsLocalEndpoint = profile.IsLocalEndpoint;
            }

            return flow;
        }
    }

    private void RecordPromptBreakdown(MutableFlowState flow, PromptBreakdown breakdown, bool isPostResponse)
    {
        lock (this.gate)
        {
            flow.LastBreakdown = breakdown;
            this.lastPromptBreakdown = breakdown;
        }

        this.EmitEvent(new CoordinatorPromptProfiledEvent(breakdown, isPostResponse));
    }

    private void EmitEvent(CoordinatorEvent ev) => this.Event?.Invoke(ev);

    private static string NormalizeSubagentRole(string? role) =>
        (role ?? "coder").Trim().ToLowerInvariant() switch
        {
            "research" or "researcher" or "search" => "researcher",
            "test" or "tester" or "qa" => "tester",
            "review" or "reviewer" or "audit" => "reviewer",
            _ => "coder",
        };

    private static string BuildSubagentInstructions(string role, int maxTurns)
    {
        var focus = role switch
        {
            "researcher" => "You are a focused research subagent. Gather only the facts needed for the task and return a concise, structured summary with sources.",
            "tester" => "You are a focused testing subagent. Write/run tests via the shell, verify every requirement, and report exact pass/fail counts and failures.",
            "reviewer" => "You are a focused code-review subagent. Inspect relevant files and diffs, find real bugs or regressions, and return a concise checklist.",
            _ => "You are a focused coding subagent. Implement the requested change cleanly, verify it builds/runs, and report exact files changed and verification results.",
        };

        return $"{focus} Stay concise; you have at most {maxTurns} turns. Return only the actionable final summary.";
    }

    private sealed class MutableFlowState(
        string flowId,
        string agentRole,
        string? parentFlowId,
        string modelId,
        string providerName,
        bool isLocalEndpoint)
    {
        public string FlowId { get; } = flowId;
        public string AgentRole { get; } = agentRole;
        public string? ParentFlowId { get; } = parentFlowId;
        public string ModelId { get; set; } = modelId;
        public string ProviderName { get; set; } = providerName;
        public bool IsLocalEndpoint { get; set; } = isLocalEndpoint;
        public LlmFlowState State { get; set; } = LlmFlowState.Queued;
        public DateTimeOffset StartedAt { get; } = DateTimeOffset.UtcNow;
        public DateTimeOffset? CompletedAt { get; set; }
        public int RequestsCount { get; set; }
        public int CompactionCount { get; set; }
        public int OverflowRetryCount { get; set; }
        public long TotalInputTokens { get; set; }
        public long TotalCachedTokens { get; set; }
        public long TotalOutputTokens { get; set; }
        public PromptBreakdown? LastBreakdown { get; set; }
        public string? LastNotice { get; set; }

        public LlmFlowSnapshot ToSnapshot() => new(
            this.FlowId,
            this.AgentRole,
            this.ParentFlowId,
            this.ModelId,
            this.ProviderName,
            this.IsLocalEndpoint,
            this.State,
            this.StartedAt,
            this.CompletedAt,
            this.RequestsCount,
            this.CompactionCount,
            this.OverflowRetryCount,
            this.TotalInputTokens,
            this.TotalCachedTokens,
            this.TotalOutputTokens,
            this.LastBreakdown,
            this.LastNotice);
    }

    /// <summary>
    /// Координируемый шлюз <see cref="IChatClient"/>: пропускает каждый вызов через очередь endpoint,
    /// профилирует промпт, применяет бюджет контекста и автоматически восстанавливается после переполнения prefill/контекста.
    /// </summary>
    private sealed class CoordinatedChatClient(
        AgentCoordinator coordinator,
        IChatClient inner,
        Func<LlmEndpointProfile> profileProvider,
        string flowId,
        string agentRole,
        string? parentFlowId,
        Action<IReadOnlyList<ChatMessage>, string>? onContextCompacted,
        Func<IReadOnlyList<AITool>?>? refreshTools) : DelegatingChatClient(inner)
    {
        private async Task<SemaphoreSlim> EnterEndpointAsync(
            LlmEndpointProfile profile, MutableFlowState flow, CancellationToken cancellationToken)
        {
            var endpointGate = coordinator.GetEndpointGate(profile);
            lock (coordinator.gate)
            {
                flow.State = LlmFlowState.Queued;
                flow.CompletedAt = null;
            }

            try
            {
                await endpointGate.WaitAsync(cancellationToken);
                return endpointGate;
            }
            catch (OperationCanceledException)
            {
                lock (coordinator.gate)
                {
                    flow.State = LlmFlowState.Cancelled;
                    flow.CompletedAt = DateTimeOffset.UtcNow;
                }

                throw;
            }
        }

        public override async Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            if (!coordinator.options.Enabled)
            {
                return await base.GetResponseAsync(messages, options, cancellationToken);
            }

            var profile = profileProvider();
            var flow = coordinator.GetOrCreateFlow(flowId, agentRole, parentFlowId, profile);
            var endpointGate = await this.EnterEndpointAsync(profile, flow, cancellationToken);
            try
            {
                var sourceList = messages as IReadOnlyList<ChatMessage> ?? [.. messages];
                var workingOptions = options?.Clone();
                var maxAttempts = Math.Max(0, coordinator.options.MaxOverflowRetries) + 1;

                var (preparedMessages, breakdown) = this.PrepareAndProfile(
                    sourceList,
                    workingOptions,
                    profile,
                    flow,
                    forceCompact: false);

                for (var attempt = 0; attempt < maxAttempts; attempt++)
                {
                    lock (coordinator.gate)
                    {
                        flow.State = attempt == 0 ? LlmFlowState.Running : LlmFlowState.Retrying;
                        flow.RequestsCount++;
                    }

                    try
                    {
                        var response = await base.GetResponseAsync(preparedMessages, workingOptions, cancellationToken);
                        var updatedBreakdown = breakdown.WithActualUsage(response.Usage);
                        coordinator.RecordPromptBreakdown(flow, updatedBreakdown, isPostResponse: true);

                        lock (coordinator.gate)
                        {
                            if (response.Usage is { } u)
                            {
                                flow.TotalInputTokens += u.InputTokenCount ?? 0;
                                flow.TotalCachedTokens += u.CachedInputTokenCount ?? 0;
                                flow.TotalOutputTokens += u.OutputTokenCount ?? 0;
                            }

                            flow.State = LlmFlowState.Completed;
                            flow.CompletedAt = DateTimeOffset.UtcNow;
                        }

                        return response;
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        lock (coordinator.gate)
                        {
                            flow.State = LlmFlowState.Cancelled;
                            flow.CompletedAt = DateTimeOffset.UtcNow;
                        }

                        throw;
                    }
                    catch (Exception ex)
                    {
                        var overflow = ContextBudgetManager.TryParseOverflow(ex);
                        if (overflow is not null && attempt + 1 < maxAttempts)
                        {
                            var adaptedLimit = coordinator.BudgetManager.RecordOverflowAndAdaptLimit(
                                profile.EndpointKey,
                                profile.ModelId,
                                breakdown.EstimatedTotalTokens,
                                flow.LastBreakdown?.ActualInputTokens,
                                overflow);

                            // В аварийном режиме сначала выгружаем активные внешние MCP-инструменты и сжимаем контекст.
                            var unloadedTools = coordinator.ToolCatalog.IsOnDemandMode
                                ? coordinator.ToolCatalog.Deactivate()
                                : 0;

                            if (refreshTools is not null && workingOptions is not null)
                            {
                                var refreshed = refreshTools();
                                if (refreshed is not null)
                                {
                                    workingOptions.Tools = [.. refreshed];
                                }
                            }

                            var (nextMessages, nextBreakdown) = this.PrepareAndProfile(
                                preparedMessages,
                                workingOptions,
                                profile,
                                flow,
                                forceCompact: true);

                            var actuallyShrank = unloadedTools > 0
                                || nextBreakdown.EstimatedTotalTokens < breakdown.EstimatedTotalTokens;
                            if (actuallyShrank)
                            {
                                var unloadedPart = unloadedTools > 0 ? $", выгружено {unloadedTools} MCP-инстр." : string.Empty;
                                var notice = string.Create(
                                    CultureInfo.InvariantCulture,
                                    $"{overflow.Summary}. Адаптирован потолок prefill -> {adaptedLimit:N0} ток.{unloadedPart}, промпт ≈{breakdown.EstimatedTotalTokens:N0} -> ≈{nextBreakdown.EstimatedTotalTokens:N0} ток., выполняю повтор ({attempt + 1}/{coordinator.options.MaxOverflowRetries})…");

                                lock (coordinator.gate)
                                {
                                    flow.OverflowRetryCount++;
                                    flow.LastNotice = notice;
                                }

                                coordinator.EmitEvent(new CoordinatorContextAdaptedEvent(flowId, notice, IsWarning: true));
                                preparedMessages = nextMessages;
                                breakdown = nextBreakdown;
                                continue;
                            }
                        }

                        lock (coordinator.gate)
                        {
                            flow.State = LlmFlowState.Failed;
                            flow.LastNotice = ex.Message;
                            flow.CompletedAt = DateTimeOffset.UtcNow;
                        }

                        throw;
                    }
                }

                throw new InvalidOperationException("Превышено число попыток повтора запроса в координаторе.");
            }
            finally
            {
                endpointGate.Release();
            }
        }

        public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            if (!coordinator.options.Enabled)
            {
                await foreach (var update in base.GetStreamingResponseAsync(messages, options, cancellationToken))
                {
                    yield return update;
                }

                yield break;
            }

            var profile = profileProvider();
            var flow = coordinator.GetOrCreateFlow(flowId, agentRole, parentFlowId, profile);
            var endpointGate = await this.EnterEndpointAsync(profile, flow, cancellationToken);
            try
            {
                var sourceList = messages as IReadOnlyList<ChatMessage> ?? [.. messages];
                var workingOptions = options?.Clone();
                var maxAttempts = Math.Max(0, coordinator.options.MaxOverflowRetries) + 1;

                var (preparedMessages, breakdown) = this.PrepareAndProfile(
                    sourceList,
                    workingOptions,
                    profile,
                    flow,
                    forceCompact: false);

                for (var attempt = 0; attempt < maxAttempts; attempt++)
                {
                    lock (coordinator.gate)
                    {
                        flow.State = attempt == 0 ? LlmFlowState.Running : LlmFlowState.Retrying;
                        flow.RequestsCount++;
                    }

                    var emittedAny = false;
                    var shouldRetry = false;
                    UsageDetails? lastUsage = null;

                    var enumerator = base.GetStreamingResponseAsync(preparedMessages, workingOptions, cancellationToken)
                        .GetAsyncEnumerator(cancellationToken);
                    try
                    {
                        while (true)
                        {
                            bool hasNext;
                            try
                            {
                                hasNext = await enumerator.MoveNextAsync();
                            }
                            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                            {
                                lock (coordinator.gate)
                                {
                                    flow.State = LlmFlowState.Cancelled;
                                    flow.CompletedAt = DateTimeOffset.UtcNow;
                                }

                                throw;
                            }
                            catch (Exception ex) when (!emittedAny && attempt + 1 < maxAttempts)
                            {
                                var overflow = ContextBudgetManager.TryParseOverflow(ex);
                                if (overflow is not null)
                                {
                                    var adaptedLimit = coordinator.BudgetManager.RecordOverflowAndAdaptLimit(
                                        profile.EndpointKey,
                                        profile.ModelId,
                                        breakdown.EstimatedTotalTokens,
                                        flow.LastBreakdown?.ActualInputTokens,
                                        overflow);
                                    var unloadedTools = coordinator.ToolCatalog.IsOnDemandMode
                                        ? coordinator.ToolCatalog.Deactivate()
                                        : 0;

                                    if (refreshTools is not null && workingOptions is not null)
                                    {
                                        var refreshed = refreshTools();
                                        if (refreshed is not null)
                                        {
                                            workingOptions.Tools = [.. refreshed];
                                        }
                                    }

                                    var (nextMessages, nextBreakdown) = this.PrepareAndProfile(
                                        preparedMessages,
                                        workingOptions,
                                        profile,
                                        flow,
                                        forceCompact: true);

                                    if (unloadedTools > 0 || nextBreakdown.EstimatedTotalTokens < breakdown.EstimatedTotalTokens)
                                    {
                                        var unloadedPart = unloadedTools > 0 ? $", выгружено {unloadedTools} MCP-инстр." : string.Empty;
                                        var notice = string.Create(
                                            CultureInfo.InvariantCulture,
                                            $"{overflow.Summary}. Адаптирован потолок prefill -> {adaptedLimit:N0} ток.{unloadedPart}, промпт ≈{breakdown.EstimatedTotalTokens:N0} -> ≈{nextBreakdown.EstimatedTotalTokens:N0} ток., выполняю повтор ({attempt + 1}/{coordinator.options.MaxOverflowRetries})…");

                                        lock (coordinator.gate)
                                        {
                                            flow.OverflowRetryCount++;
                                            flow.LastNotice = notice;
                                        }

                                        coordinator.EmitEvent(new CoordinatorContextAdaptedEvent(flowId, notice, IsWarning: true));
                                        preparedMessages = nextMessages;
                                        breakdown = nextBreakdown;
                                        shouldRetry = true;
                                        break;
                                    }
                                }

                                lock (coordinator.gate)
                                {
                                    flow.State = LlmFlowState.Failed;
                                    flow.LastNotice = ex.Message;
                                    flow.CompletedAt = DateTimeOffset.UtcNow;
                                }

                                throw;
                            }

                            if (!hasNext)
                            {
                                break;
                            }

                            var update = enumerator.Current;
                            emittedAny = true;
                            foreach (var uc in update.Contents.OfType<UsageContent>())
                            {
                                lastUsage = uc.Details;
                            }

                            yield return update;
                        }
                    }
                    finally
                    {
                        await enumerator.DisposeAsync();
                    }

                    if (shouldRetry)
                    {
                        continue;
                    }

                    var updatedBreakdown = breakdown.WithActualUsage(lastUsage);
                    coordinator.RecordPromptBreakdown(flow, updatedBreakdown, isPostResponse: true);
                    lock (coordinator.gate)
                    {
                        if (lastUsage is not null)
                        {
                            flow.TotalInputTokens += lastUsage.InputTokenCount ?? 0;
                            flow.TotalCachedTokens += lastUsage.CachedInputTokenCount ?? 0;
                            flow.TotalOutputTokens += lastUsage.OutputTokenCount ?? 0;
                        }

                        flow.State = LlmFlowState.Completed;
                        flow.CompletedAt = DateTimeOffset.UtcNow;
                    }

                    yield break;
                }
            }
            finally
            {
                endpointGate.Release();
            }
        }

        private (List<ChatMessage> PreparedMessages, PromptBreakdown Breakdown) PrepareAndProfile(
            IReadOnlyList<ChatMessage> sourceMessages,
            ChatOptions? options,
            LlmEndpointProfile profile,
            MutableFlowState flow,
            bool forceCompact)
        {
            var toolGroupMap = coordinator.ToolCatalog.BuildToolGroupMap();
            var effectiveLimit = coordinator.BudgetManager.ResolveEffectiveLimit(
                profile.EndpointKey,
                profile.ModelId,
                profile.ContextLimit,
                profile.PrefillTokenLimit,
                profile.OutputLimit);
            var learnedLimit = coordinator.BudgetManager.GetLearnedPrefillLimit(profile.EndpointKey, profile.ModelId);

            // Отделяем системные сообщения от диалога, чтобы BudgetManager не трогал системный промпт.
            var systemMessages = new List<ChatMessage>();
            var conversationMessages = new List<ChatMessage>(sourceMessages.Count);
            foreach (var msg in sourceMessages)
            {
                if (msg.Role == ChatRole.System)
                {
                    systemMessages.Add(msg);
                }
                else
                {
                    conversationMessages.Add(msg);
                }
            }

            // В новой сессии роли первый запрос содержит текущий шаг, решения и ссылки на материалы.
            // Убираем его из сжимаемой части истории и учитываем целиком в обязательном бюджете.
            if (coordinator.options.EnforceRoleBudget && conversationMessages.Count > 0
                && conversationMessages[0].Role == ChatRole.User)
            {
                systemMessages.Add(conversationMessages[0]);
                conversationMessages.RemoveAt(0);
            }

            var overheadBreakdown = PromptProfiler.Analyze(
                systemMessages,
                options,
                flowId: flowId,
                agentRole: agentRole,
                modelId: profile.ModelId,
                providerName: profile.ProviderName,
                toolGroupMap: toolGroupMap,
                effectiveContextLimit: effectiveLimit,
                configuredContextLimit: profile.ContextLimit,
                learnedPrefillLimit: learnedLimit);
            var nonMessageTokens = overheadBreakdown.EstimatedTotalTokens;

            var prep = coordinator.BudgetManager.PrepareMessages(
                conversationMessages,
                profile.ProviderType,
                nonMessageTokens,
                effectiveLimit,
                forceCompact);

            if (prep.Modified && prep.Compacted)
            {
                lock (coordinator.gate)
                {
                    flow.CompactionCount++;
                    flow.LastNotice = prep.SummaryNote;
                }

                if (prep.SummaryNote is not null)
                {
                    coordinator.EmitEvent(new CoordinatorContextAdaptedEvent(flowId, prep.SummaryNote));
                }

                onContextCompacted?.Invoke(prep.Messages, prep.SummaryNote ?? "контекст компактифицирован координатором");
            }
            else if (prep.PrunedToolResults > 0 || prep.StrippedReasoningBlocks > 0)
            {
                var detailParts = new List<string>();
                if (prep.PrunedToolResults > 0)
                {
                    detailParts.Add($"сокращено выводов инстр.: {prep.PrunedToolResults}");
                }

                if (prep.StrippedReasoningBlocks > 0)
                {
                    detailParts.Add($"очищено reasoning-блоков: {prep.StrippedReasoningBlocks}");
                }

                if (prep.DroppedHarnessNotes > 0)
                {
                    detailParts.Add($"схлопнуто счётчиков: {prep.DroppedHarnessNotes}");
                }

                var msg = "Оптимизация контекста: " + string.Join(", ", detailParts);
                coordinator.EmitEvent(new CoordinatorContextAdaptedEvent(flowId, msg));
            }

            var finalMessages = new List<ChatMessage>(systemMessages.Count + prep.Messages.Count);
            finalMessages.AddRange(systemMessages);
            finalMessages.AddRange(prep.Messages);

            var breakdown = PromptProfiler.Analyze(
                finalMessages,
                options,
                flowId: flowId,
                agentRole: agentRole,
                modelId: profile.ModelId,
                providerName: profile.ProviderName,
                toolGroupMap: toolGroupMap,
                effectiveContextLimit: effectiveLimit,
                configuredContextLimit: profile.ContextLimit,
                learnedPrefillLimit: learnedLimit);

            coordinator.RecordPromptBreakdown(flow, breakdown, isPostResponse: false);
            if (coordinator.options.EnforceRoleBudget && effectiveLimit is { } budget && breakdown.EstimatedTotalTokens > budget)
            {
                var notice = $"Роль «{agentRole}» приостановлена. Для входа нужно около {breakdown.EstimatedTotalTokens} "
                    + $"токенов при доступных {budget}. Передайте меньший фрагмент или выберите модель с большим окном.";
                lock (coordinator.gate)
                {
                    flow.State = LlmFlowState.Failed;
                    flow.LastNotice = notice;
                    flow.CompletedAt = DateTimeOffset.UtcNow;
                }

                throw new InvalidOperationException(notice);
            }

            return (finalMessages, breakdown);
        }
    }
}
