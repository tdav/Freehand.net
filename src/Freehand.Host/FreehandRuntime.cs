using System.Collections;
using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Freehand.Agents;
using Freehand.Core;
using Freehand.Core.Designer;
using Freehand.Voice;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Hyperlight;
using Microsoft.Extensions.AI;
using Serilog;
using Serilog.Events;

namespace Freehand.Agents.Host;

/// <summary>Разобранные параметры запуска App Host (совместимы с CLI-аргументами <c>freehand-agents</c>).</summary>
public sealed class FreehandStartupOptions
{
    /// <summary>Показать справку и завершить.</summary>
    public bool HelpRequested { get; set; }

    /// <summary>Запуск подкоманды <c>kv</c> напрямую.</summary>
    public bool IsKvCommand { get; set; }

    /// <summary>Аргументы после <c>kv</c>.</summary>
    public string[] KvArguments { get; set; } = [];

    /// <summary>Начальная задача (<c>-p</c> / <c>--prompt</c>).</summary>
    public string? InitialPrompt { get; set; }

    /// <summary>Имя подключения провайдера (<c>--provider</c>).</summary>
    public string? Provider { get; set; }

    /// <summary>Идентификатор модели (<c>-m</c> / <c>--model</c>).</summary>
    public string? Model { get; set; }

    /// <summary>Свой endpoint (<c>--base-url</c>).</summary>
    public string? BaseUrl { get; set; }

    /// <summary>Рабочий каталог проекта (<c>-C</c> / <c>--workdir</c>).</summary>
    public string? WorkingDirectory { get; set; }

    /// <summary>Файл сериализованной сессии (<c>--session</c>).</summary>
    public string? SessionFile { get; set; }

    /// <summary>Таймаут команды оболочки в секундах (<c>--timeout</c>).</summary>
    public int? TimeoutSeconds { get; set; }

    /// <summary>Перекрытие окна контекста (<c>--context-window</c>).</summary>
    public int? ContextWindow { get; set; }

    /// <summary>Уровень рассуждений (<c>--thinking</c>).</summary>
    public string? Thinking { get; set; }

    /// <summary>Запуск без MCP-серверов (<c>--no-mcp</c>).</summary>
    public bool NoMcp { get; set; }

    /// <summary>Доверять проектным MCP без вопроса (<c>--trust-project-mcp</c>).</summary>
    public bool TrustProjectMcp { get; set; }

    /// <summary>Выключить память <c>MEMORY.md</c> (<c>--no-memory</c>).</summary>
    public bool NoMemory { get; set; }

    /// <summary>Включить режим <c>Microsoft.Agents.AI.Harness</c> (<c>--harness</c>).</summary>
    public bool UseHarness { get; set; }

    /// <summary>Включить микро-ВМ песочницу Hyperlight (<c>--hyperlight</c>).</summary>
    public bool UseHyperlight { get; set; }

    /// <summary>Бэкенд Hyperlight (<c>--hyperlight-backend</c>).</summary>
    public string? HyperlightBackend { get; set; }

    /// <summary>Путь к модулю Hyperlight Wasm/AOT (<c>--hyperlight-module</c>).</summary>
    public string? HyperlightModule { get; set; }

    /// <summary>Загружать удалённые MCP-скиллы (<c>--mcp-skills</c>).</summary>
    public bool UseMcpSkills { get; set; }

    /// <summary>Автоматически одобрять инструменты в Harness (<c>--auto-approve</c>).</summary>
    public bool AutoApprove { get; set; }

    /// <summary>Отключить хуки AGENT-HOOKS-0.1 (<c>--no-hooks</c>).</summary>
    public bool NoHooks { get; set; }

    /// <summary>Явный выбор девятиэтапного процесса в настройках приложения.</summary>
    public bool? WorkflowEnabled { get; set; }

    /// <summary>При применении из редактора учитываем обе позиции переключателей, включая выключение.</summary>
    public bool OverrideAgentSettings { get; set; }

    /// <summary>Словарь перекрытий раздела <c>Freehand</c> для <see cref="FreehandSettings.Load"/>.</summary>
    public Dictionary<string, string?> ToConfigurationOverrides()
    {
        var arguments = new Dictionary<string, string?>();
        if (this.Provider is not null)
        {
            arguments["Provider"] = this.Provider;
        }

        if (this.Model is not null)
        {
            arguments["Model"] = this.Model;
        }

        if (this.BaseUrl is not null)
        {
            arguments["BaseUrl"] = this.BaseUrl;
        }

        if (this.ContextWindow is not null)
        {
            arguments["ContextTokenLimit"] = this.ContextWindow.Value.ToString(CultureInfo.InvariantCulture);
        }

        if (this.Thinking is not null)
        {
            arguments["ReasoningEffort"] = this.Thinking;
        }

        if (this.WorkflowEnabled is { } workflowEnabled)
        {
            arguments["Workflow:Enabled"] = workflowEnabled ? "true" : "false";
        }

        if (this.UseHarness || this.OverrideAgentSettings)
        {
            arguments["Harness:Enabled"] = this.UseHarness ? "true" : "false";
        }

        if (this.UseHyperlight || this.OverrideAgentSettings)
        {
            arguments["Hyperlight:Enabled"] = this.UseHyperlight ? "true" : "false";
        }

        if (this.HyperlightBackend is not null)
        {
            arguments["Hyperlight:Backend"] = this.HyperlightBackend;
        }

        if (this.HyperlightModule is not null || this.OverrideAgentSettings)
        {
            arguments["Hyperlight:ModulePath"] = this.HyperlightModule;
        }

        if (this.AutoApprove || this.OverrideAgentSettings)
        {
            arguments["Harness:AutoApproveAllTools"] = this.AutoApprove ? "true" : "false";
        }

        if (this.UseMcpSkills)
        {
            arguments["Harness:EnableMcpSkills"] = "true";
        }

        if (this.NoHooks || this.OverrideAgentSettings)
        {
            arguments["Hooks:Enabled"] = this.NoHooks ? "false" : "true";
        }

        if (this.OverrideAgentSettings)
        {
            arguments["Memory:Enabled"] = this.NoMemory ? "false" : "true";
        }

        return arguments;
    }

    /// <summary>Разбирает аргументы командной строки App Host.</summary>
    public static FreehandStartupOptions Parse(string[] args)
    {
        var options = new FreehandStartupOptions();
        if (args.Length > 0 && args[0] == "kv")
        {
            options.IsKvCommand = true;
            options.KvArguments = args[1..];
            return options;
        }

        string? current = null;
        string? currentValue = null;
        try
        {
            for (var i = 0; i < args.Length; i++)
            {
                var name = args[i];
                if (name is "-h" or "--help" or "/?")
                {
                    options.HelpRequested = true;
                    return options;
                }

                if (name is "--no-mcp")
                {
                    options.NoMcp = true;
                    continue;
                }

                if (name is McpTrust.Flag)
                {
                    options.TrustProjectMcp = true;
                    continue;
                }

                if (name is "--no-memory")
                {
                    options.NoMemory = true;
                    continue;
                }

                if (name is "--harness")
                {
                    options.UseHarness = true;
                    continue;
                }

                if (name is "--hyperlight")
                {
                    options.UseHyperlight = true;
                    continue;
                }

                if (name is "--mcp-skills")
                {
                    options.UseMcpSkills = true;
                    continue;
                }

                if (name is "--auto-approve")
                {
                    options.AutoApprove = true;
                    continue;
                }

                if (name is "--no-hooks")
                {
                    options.NoHooks = true;
                    continue;
                }

                if (i + 1 >= args.Length)
                {
                    throw new ArgumentException($"после {name} нужно значение");
                }

                var value = args[++i];
                (current, currentValue) = (name, value);
                switch (name)
                {
                    case "-p" or "--prompt": options.InitialPrompt = value; break;
                    case "--provider": options.Provider = value; break;
                    case "-m" or "--model": options.Model = value; break;
                    case "--base-url": options.BaseUrl = value; break;
                    case "-C" or "--workdir": options.WorkingDirectory = value; break;
                    case "--session": options.SessionFile = value; break;
                    case "--timeout": options.TimeoutSeconds = int.Parse(value, CultureInfo.InvariantCulture); break;
                    case "--context-window": options.ContextWindow = int.Parse(value, CultureInfo.InvariantCulture); break;
                    case "--thinking": options.Thinking = value; break;
                    case "--hyperlight-backend": options.HyperlightBackend = value; break;
                    case "--hyperlight-module": options.HyperlightModule = value; break;
                    default: throw new ArgumentException($"неизвестный параметр {name}");
                }
            }
        }
        catch (Exception ex) when (ex is FormatException or OverflowException)
        {
            throw new ArgumentException($"неверное значение «{currentValue}» для {current}", ex);
        }

        return options;
    }
}

/// <summary>Событие потокового выполнения задачи агента для UI-хоста.</summary>
public abstract record RuntimeStreamEvent;

/// <summary>Блок рассуждений модели.</summary>
public sealed record RuntimeThinkingEvent(string Text) : RuntimeStreamEvent;

/// <summary>Текстовый ответ модели.</summary>
public sealed record RuntimeTextEvent(string Text) : RuntimeStreamEvent;

/// <summary>Начало выполнения команды оболочки.</summary>
public sealed record RuntimeCommandStartedEvent(string Command, string? Description) : RuntimeStreamEvent;

/// <summary>Завершение выполнения команды оболочки.</summary>
public sealed record RuntimeCommandFinishedEvent(
    string Command,
    int? ExitCode,
    double DurationSeconds,
    bool TimedOut,
    string? RefusalText) : RuntimeStreamEvent;

/// <summary>Начало вызова инструмента (MCP или встроенного).</summary>
public sealed record RuntimeToolStartedEvent(string ToolName, string? ArgumentsSummary) : RuntimeStreamEvent;

/// <summary>Завершение вызова инструмента.</summary>
public sealed record RuntimeToolFinishedEvent(string ToolName, bool IsError, double DurationSeconds) : RuntimeStreamEvent;

/// <summary>Контекст сессии был изменён агентом или извне.</summary>
public sealed record RuntimeContextEditedEvent(int MessagesBefore, int MessagesAfter) : RuntimeStreamEvent;

/// <summary>Обновлённая статистика использования токенов.</summary>
public sealed record RuntimeUsageEvent(UsageSnapshot Usage) : RuntimeStreamEvent;

/// <summary>Событие заглушки хука AGENT-HOOKS-0.1.</summary>
public sealed record RuntimeHookEvent(string Line, HookEventRecord? Record = null) : RuntimeStreamEvent;

/// <summary>Изменение текстового статуса текущей активности.</summary>
public sealed record RuntimeActivityEvent(string Activity) : RuntimeStreamEvent;

/// <summary>Информационное сообщение или ошибка выполнения.</summary>
public sealed record RuntimeNoticeEvent(string Message, bool IsError = false) : RuntimeStreamEvent;

/// <summary>
/// Унифицированный runtime хоста Freehand для графических и альтернативных App Host.
/// Управляет настройками, журналом, локальным кэшем <see cref="MemoryCacheStore"/>, скиллами, MCP, Hyperlight, хуками, агентом, сессией и голосовым вводом.
/// </summary>
public sealed class FreehandRuntime : IAsyncDisposable
{
    private static readonly HashSet<string> ReservedTools = new(
        [
            "bash", "pwsh", "load_skill", "search_skills", "save_skill",
            DynamicToolCatalog.SearchToolsName, DynamicToolCatalog.ActivateToolsName, DynamicToolCatalog.DeactivateToolsName,
            AgentCoordinator.DelegateTaskToolName,
        ],
        StringComparer.OrdinalIgnoreCase);

    private readonly Serilog.Core.Logger logger;
    private readonly Serilog.Core.Logger errorLogger;
    private readonly Func<ModelSelection, IChatClient> rawChatClientFactory;
    private readonly Func<ModelSelection, IChatClient> chatClientFactory;
    private readonly FreehandHarnessAgent? harnessAgent;
    private readonly HyperlightExecuteCodeFunction? standaloneHyperlight;
    private readonly AIFunction? delegateTaskTool;
    private string? combinedSystemPrompt;
    private readonly AsyncLocal<string?> taskPrompt = new();
    private readonly bool noMcp;
    private readonly bool trustProjectMcp;
    private readonly Func<McpTrustPrompt, Task<bool>>? askTrustAsync;
    private readonly Lock cancelGate = new();
    private readonly ConcurrentQueue<RuntimeHookEvent> hookQueue = new();
    private readonly ConcurrentQueue<RuntimeStreamEvent> coordinatorQueue = new();
    private CancellationTokenSource? runningCts;
    private bool graphRunning;   // под cancelGate, как и число переподключений MCP
    private int mcpReloads;
    private int disposed;

    private FreehandRuntime(
        string homeDirectory,
        string workingDirectory,
        int commandTimeoutSeconds,
        string? sessionFile,
        FreehandSettings settings,
        ModelSelection selection,
        Serilog.Core.Logger logger,
        Serilog.Core.Logger errorLogger,
        Journal journal,
        MemoryCacheStore memoryCache,
        ChatSessionStore chatSessions,
        SkillRegistry skills,
        McpManager mcp,
        AgentCoordinator coordinator,
        AIFunction? delegateTaskTool,
        HyperlightExecuteCodeFunction? standaloneHyperlight,
        string? combinedSystemPrompt,
        FreehandHooks? hooks,
        AIAgent agent,
        FreehandHarnessAgent? harnessAgent,
        AgentSession session,
        VoiceInputSession? voice,
        Func<ModelSelection, IChatClient> rawChatClientFactory,
        Func<ModelSelection, IChatClient> chatClientFactory,
        IReadOnlyList<string> startupNotices,
        bool noMcp,
        bool trustProjectMcp,
        Func<McpTrustPrompt, Task<bool>>? askTrustAsync)
    {
        this.HomeDirectory = homeDirectory;
        this.WorkingDirectory = workingDirectory;
        this.CommandTimeoutSeconds = commandTimeoutSeconds;
        this.SessionFile = sessionFile;
        this.Settings = settings;
        this.CurrentSelection = selection;
        this.CurrentReasoning = selection.Reasoning;
        this.logger = logger;
        this.errorLogger = errorLogger;
        this.Journal = journal;
        this.MemoryCache = memoryCache;
        this.ChatSessions = chatSessions;
        this.Skills = skills;
        this.Mcp = mcp;
        this.Coordinator = coordinator;
        this.delegateTaskTool = delegateTaskTool;
        this.standaloneHyperlight = standaloneHyperlight;
        this.combinedSystemPrompt = combinedSystemPrompt;
        this.Hooks = hooks;
        this.Agent = agent;
        this.harnessAgent = harnessAgent;
        this.Session = session;
        this.Voice = voice;
        this.rawChatClientFactory = rawChatClientFactory;
        this.chatClientFactory = chatClientFactory;
        this.StartupNotices = startupNotices;
        this.noMcp = noMcp;
        this.trustProjectMcp = trustProjectMcp;
        this.askTrustAsync = askTrustAsync;
    }

    /// <summary>Домашний каталог Freehand (<c>FREEHAND_HOME</c>).</summary>
    public string HomeDirectory { get; }

    /// <summary>Рабочий каталог проекта.</summary>
    public string WorkingDirectory { get; private set; }

    /// <summary>Таймаут команд оболочки в секундах.</summary>
    public int CommandTimeoutSeconds { get; }

    /// <summary>Необязательный файл сериализации сессии (<c>--session</c>).</summary>
    public string? SessionFile { get; }

    /// <summary>Загруженные настройки Freehand.</summary>
    public FreehandSettings Settings { get; }

    /// <summary>Текущее выбранное подключение и модель.</summary>
    public ModelSelection CurrentSelection { get; private set; }

    /// <summary>Текущий уровень рассуждений модели.</summary>
    public ReasoningOptions? CurrentReasoning { get; private set; }

    /// <summary>Показывать ли блоки рассуждений модели в ленте.</summary>
    public bool ShowThinking { get; set; } = true;

    /// <summary>Журнал с маскированием секретов.</summary>
    public Journal Journal { get; }

    /// <summary>Локальное хранилище ключей и значений в памяти процесса поверх <see cref="Microsoft.Extensions.Caching.Memory.IMemoryCache"/>.</summary>
    public MemoryCacheStore MemoryCache { get; }

    /// <summary>Хранилище дочерних сессий чата и их рабочих папок в отдельной таблице SQLite <c>chat_sessions</c>.</summary>
    public ChatSessionStore ChatSessions { get; }

    /// <summary>Реестр скиллов.</summary>
    public SkillRegistry Skills { get; private set; }

    /// <summary>Менеджер MCP-серверов.</summary>
    public McpManager Mcp { get; private set; }

    /// <summary>Координатор агентов, потоков к LLM и управления бюджетом контекстов.</summary>
    public AgentCoordinator Coordinator { get; }

    private WorkflowCoordinator? workflow;
    private bool explicitChat;

    /// <summary>Новые интерактивные задания и возобновление сохранённых ожиданий.</summary>
    public WorkflowCoordinator Workflow => this.workflow ??= new WorkflowCoordinator(
        this.HomeDirectory, this.WorkingDirectory, this.Settings, () => this.CurrentSelection, this.Mcp,
        this.Session is FreehandSession fs ? Path.GetFileName(fs.Directory) : null,
        this.rawChatClientFactory, restoreProject: !this.explicitChat);

    private void ResetWorkflow(bool explicitSession)
    {
        this.workflow?.Dispose();
        this.workflow = null;
        this.explicitChat = explicitSession;
    }

    /// <summary>Динамический каталог внешних MCP-инструментов.</summary>
    public DynamicToolCatalog ToolCatalog => this.Coordinator.ToolCatalog;

    /// <summary>Подключённые хуки AGENT-HOOKS-0.1.</summary>
    public FreehandHooks? Hooks { get; }

    /// <summary>Экземпляр агента (<see cref="FreehandAgent"/> или <see cref="FreehandHarnessAgent"/>).</summary>
    public AIAgent Agent { get; }

    /// <summary>Текущая сессия агента.</summary>
    public AgentSession Session { get; private set; }

    /// <summary>Локальный голосовой ввод (Windows WASAPI или macOS AVFoundation + GigaAM).</summary>
    public VoiceInputSession? Voice { get; }

    /// <summary>Последний снимок статистики использования токенов.</summary>
    public UsageSnapshot? LastUsage { get; private set; }

    /// <summary>Стартовые сообщения/предупреждения инициализации.</summary>
    public IReadOnlyList<string> StartupNotices { get; }

    /// <summary>Используется ли режим <see cref="FreehandHarnessAgent"/>.</summary>
    public bool IsHarnessMode => this.Agent is FreehandHarnessAgent;

    /// <summary>Каталог всех сессий.</summary>
    public string SessionsRoot => this.Session is FreehandSession fs
        ? Path.GetDirectoryName(fs.Directory)!
        : Path.Combine(this.HomeDirectory, "sessions");

    /// <summary>Каталог журналов.</summary>
    public string LogsDirectory => FreehandLogging.GetLogsDirectory(this.HomeDirectory);

    /// <summary>Путь к сегодняшнему основному журналу (<c>freehand-YYYYMMDD.log</c>).</summary>
    public string MainLogFilePath => FreehandLogging.GetCurrentMainLogPath(this.HomeDirectory);

    /// <summary>Путь к сегодняшнему журналу детализированных ошибок (<c>errors-YYYYMMDD.log</c>).</summary>
    public string ErrorLogFilePath => this.Journal.ErrorLogPath ?? FreehandLogging.GetCurrentErrorLogPath(this.HomeDirectory);

    /// <summary>Последний записанный отчёт об ошибке (из текущего runtime или глобального перехватчика).</summary>
    public ErrorReport? LastErrorReport => this.Journal.LastErrorReport ?? FreehandLogging.LastStandaloneError;

    /// <summary>Собирает текущий контекст агента для детализированного отчёта об ошибке.</summary>
    public ErrorContext BuildErrorContext(string operation, IReadOnlyDictionary<string, string?>? extra = null)
    {
        var mode = this.IsHarnessMode ? "Harness" : "Freehand";
        if (this.Settings.Hyperlight.Enabled)
        {
            mode += $"+Hyperlight({this.Settings.Hyperlight.Backend})";
        }

        var sessionDir = this.Session is FreehandSession fs ? fs.Directory : null;
        var mergedExtra = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (this.Coordinator.LastPromptBreakdown is { } lastPrompt)
        {
            mergedExtra["PromptSummary"] = lastPrompt.FormatOneLine();
            mergedExtra["PromptBreakdown"] = "\n" + lastPrompt.FormatDetailedReport();
        }

        var catalogSnapshot = this.ToolCatalog.GetSnapshot();
        mergedExtra["ToolCatalog"] = string.Create(
            CultureInfo.InvariantCulture,
            $"mode={(catalogSnapshot.IsOnDemandMode ? "on-demand" : "direct")}, total={catalogSnapshot.TotalExternalTools}, active={catalogSnapshot.ActiveExternalTools}, saved_tokens≈{catalogSnapshot.SavedTokens:N0}");

        if (extra is not null)
        {
            foreach (var pair in extra)
            {
                mergedExtra[pair.Key] = pair.Value;
            }
        }

        return new ErrorContext(
            Operation: operation,
            AppName: "freehand-desktop",
            Mode: mode,
            Provider: $"{this.CurrentSelection.Name} ({this.CurrentSelection.Provider.Name})",
            Model: this.CurrentSelection.Connection.Model,
            BaseUrl: this.CurrentSelection.Connection.BaseUrl?.ToString(),
            SessionId: this.CurrentSessionName,
            SessionDirectory: sessionDir,
            WorkingDirectory: this.WorkingDirectory,
            Usage: this.GetCurrentUsage(),
            Extra: mergedExtra);
    }

    /// <summary>Записывает детализированный отчёт об ошибке в Serilog (<c>errors-YYYYMMDD.log</c>) с контекстом runtime.</summary>
    public ErrorReport RecordError(
        Exception exception,
        string operation,
        IReadOnlyDictionary<string, string?>? extra = null,
        bool writeToMainLog = true) =>
        this.Journal.RecordError(exception, this.BuildErrorContext(operation, extra), writeToMainLog);

    /// <summary>Путь к базе детализаций SQLite.</summary>
    public string DetailsDatabasePath => Path.Combine(this.HomeDirectory, "details.db");

    /// <summary>Имя текущей сессии для отображения.</summary>
    public string CurrentSessionName => this.Session is FreehandSession fs
        ? Path.GetFileName(fs.Directory)
        : "HarnessAgent (in-memory)";

    /// <summary>Идёт ли сейчас выполнение задачи.</summary>
    public bool IsRunning
    {
        get
        {
            lock (this.cancelGate)
            {
                return this.runningCts is not null;
            }
        }
    }

    /// <summary>Определяет имя системной оболочки для команд Valkey <c>kv</c>.</summary>
    public static string DetectShellName()
    {
        try
        {
            return Shell.Detect().Name;
        }
        catch (InvalidOperationException)
        {
            return "bash";
        }
    }

    /// <summary>Вставляет распознанный текст между префиксом и суффиксом с аккуратными пробелами.</summary>
    public static (string Text, int Cursor) InsertVoiceText(string prefix, string suffix, string dictated)
    {
        var clean = dictated.Trim();
        if (clean.Length == 0)
        {
            return (prefix + suffix, prefix.Length);
        }

        var needLeadingSpace = prefix.Length > 0 && !char.IsWhiteSpace(prefix[^1]);
        var needTrailingSpace = suffix.Length > 0 && !char.IsWhiteSpace(suffix[0]);
        var sb = new StringBuilder(prefix.Length + clean.Length + suffix.Length + 2);
        sb.Append(prefix);
        if (needLeadingSpace)
        {
            sb.Append(' ');
        }

        sb.Append(clean);
        var cursor = sb.Length;
        if (needTrailingSpace)
        {
            sb.Append(' ');
        }

        sb.Append(suffix);
        return (sb.ToString(), cursor);
    }

    /// <summary>
    /// Форматирует короткое отображение пути проекта для шапки и списка сессий:
    /// для корневого диска (<c>C:\</c>, <c>D:\</c>, <c>/</c>) — сам корень;
    /// для папки первого уровня на корневом диске (<c>C:\Works_AI</c>, <c>D:\Projects</c>) — 1 уровень с корнем;
    /// для более глубоких путей (<c>C:\...\bin\Debug\net11.0</c>) — последние два сегмента (<c>Debug\net11.0</c>).
    /// </summary>
    public static string FormatShortProjectPath(string? fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
        {
            return string.Empty;
        }

        var normalized = fullPath.Trim();
        var root = Path.GetPathRoot(normalized);
        var trimmed = Path.TrimEndingDirectorySeparator(normalized);
        if (!string.IsNullOrEmpty(root))
        {
            var trimmedRoot = Path.TrimEndingDirectorySeparator(root);
            if (string.Equals(trimmed, trimmedRoot, StringComparison.OrdinalIgnoreCase))
            {
                return root;
            }
        }

        var separator = normalized.Contains('\\') && !normalized.Contains('/')
            ? '\\'
            : normalized.Contains('/') && !normalized.Contains('\\')
                ? '/'
                : Path.DirectorySeparatorChar;

        var parent = Path.GetDirectoryName(trimmed);
        if (string.IsNullOrEmpty(parent))
        {
            return trimmed;
        }

        if (!string.IsNullOrEmpty(root))
        {
            var trimmedParent = Path.TrimEndingDirectorySeparator(parent);
            var trimmedRoot = Path.TrimEndingDirectorySeparator(root);
            if (string.Equals(trimmedParent, trimmedRoot, StringComparison.OrdinalIgnoreCase))
            {
                return trimmed;
            }
        }

        var last = Path.GetFileName(trimmed);
        var prev = Path.GetFileName(Path.TrimEndingDirectorySeparator(parent));
        if (string.IsNullOrEmpty(prev))
        {
            return trimmed;
        }

        return $"{prev}{separator}{last}";
    }

    /// <summary>Читает историю пользовательских и ассистентских сообщений из файла <c>context.json</c> сохранённой сессии.</summary>
    public static IReadOnlyList<StoredChatMessage> ReadSessionTranscript(string sessionDirectory)
    {
        if (string.IsNullOrWhiteSpace(sessionDirectory))
        {
            return [];
        }

        var contextPath = Path.Combine(sessionDirectory, "context.json");
        if (!File.Exists(contextPath))
        {
            return [];
        }

        List<ChatMessage>? loaded;
        try
        {
            var raw = File.ReadAllBytes(contextPath);
            var root = JsonNode.Parse(raw);
            var items = root is JsonArray ? root : root?["items"];
            loaded = items?.Deserialize<List<ChatMessage>>(AIJsonUtilities.DefaultOptions);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or InvalidOperationException)
        {
            return [];
        }

        if (loaded is null || loaded.Count == 0)
        {
            return [];
        }

        var result = new List<StoredChatMessage>(loaded.Count);
        foreach (var message in loaded)
        {
            if (message.Role == ChatRole.User)
            {
                var text = ExtractTextContents(message);
                if (string.IsNullOrWhiteSpace(text))
                {
                    continue;
                }

                // Пропускаем служебную инъекцию файлов памяти MEMORY.md в начале сессии.
                if (text.StartsWith("[harness] Memory files, loaded at the start of this session.", StringComparison.Ordinal))
                {
                    continue;
                }

                result.Add(new StoredChatMessage("user", text));
            }
            else if (message.Role == ChatRole.Assistant)
            {
                var text = ExtractTextContents(message);
                var thinking = ExtractThinkingContents(message);
                if (string.IsNullOrWhiteSpace(text) && string.IsNullOrWhiteSpace(thinking))
                {
                    continue;
                }

                result.Add(new StoredChatMessage(
                    "assistant",
                    text,
                    string.IsNullOrWhiteSpace(thinking) ? null : thinking));
            }
        }

        return result;
    }

    /// <summary>Инициализирует все подсистемы Freehand и возвращает готовый <see cref="FreehandRuntime"/>.</summary>
    public static async Task<FreehandRuntime> CreateAsync(
        FreehandStartupOptions options,
        string settingsBaseDirectory,
        Func<McpTrustPrompt, Task<bool>>? askTrustAsync = null,
        Action<string>? onHook = null,
        Func<ModelSelection, IChatClient>? chatClientFactory = null,
        IDictionary? environment = null,
        bool enableVoice = true,
        VoiceInputSession? voiceOverride = null,
        Action<HookEventRecord>? onHookRecord = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var home = FreehandPaths.Home();
        Environment.SetEnvironmentVariable("FREEHAND_HOME", home);
        FreehandLogging.EnsureLogsDirectory(home);

        var env = environment ?? Environment.GetEnvironmentVariables();
        var (settings, _) = FreehandSettings.Load(settingsBaseDirectory, options.ToConfigurationOverrides(), env);
        var selection = settings.Resolve();

        var logger = FreehandLogging.CreateMainLogger(home, fileOnly: true);
        var errorLogger = FreehandLogging.CreateErrorLogger(home);
        var errorLogPath = FreehandLogging.GetCurrentErrorLogPath(home);

        var notices = new List<string>();
        var workingDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.WorkingDirectory ?? Environment.CurrentDirectory));
        var commandTimeout = options.TimeoutSeconds ?? 120;
        settings.Memory.Enabled &= !options.NoMemory;
        settings.Memory.ResolvePaths(home, workingDirectory);

        var journal = new Journal(logger, selection.Connection.ApiKey, errorLogger, errorLogPath);
        foreach (var provider in settings.McpProviders.Values)
        {
            journal.AddSecret(provider.ApiKey);
        }

        var memoryCache = new MemoryCacheStore();

        var runtimeRef = new RuntimeHookSink(onHook, onHookRecord);
        VoiceInputSession? voice = voiceOverride;
        Exception? voiceError = null;
        McpManager? mcp = null;
        AgentCoordinator? coordinator = null;
        FreehandHarnessAgent? harnessAgent = null;
        HyperlightExecuteCodeFunction? standaloneHyperlight = null;

        void InitializeVoice()
        {
            try
            {
                voice = new VoiceInputSession(new VoiceInputOptions(
                    ModelsDirectory: settings.Voice.ModelsDirectory,
                    ModelId: settings.Voice.ModelId,
                    MicDeviceId: settings.Voice.MicDeviceId,
                    TermsEnabled: settings.Voice.TermsEnabled));
            }
            catch (Exception ex)
            {
                // Не меняем общий список уведомлений из фоновой задачи.
                voiceError = ex;
            }
        }

        async Task InitializeMcpAsync(CancellationToken token)
        {
            var mcpTrust = options.NoMcp
                ? new McpTrustResult(new Dictionary<string, McpServerSettings>(StringComparer.OrdinalIgnoreCase), [])
                : await McpTrust.ResolveAsync(settings.McpServers, workingDirectory, home, options.TrustProjectMcp,
                    askTrustAsync is null ? null : prompt => askTrustAsync(prompt).WaitAsync(token), journal.Write);
            token.ThrowIfCancellationRequested();
            mcp = new McpManager(mcpTrust.Configs, workingDirectory, options.NoMcp ? null : settings.McpProviders)
            {
                Untrusted = mcpTrust.Untrusted,
                Warn = message =>
                {
                    journal.Write(LogEventLevel.Warning, message);
                    notices.Add(message);
                },
            };
            if (!options.NoMcp && (mcpTrust.Configs.Count > 0 || mcpTrust.Untrusted.Count > 0 || settings.McpProviders.Count > 0))
            {
                await mcp.ConnectAllAsync(ReservedTools, token);
            }
        }

        try
        {
            // Настройки уже разрешены. У обнаружения навыков, миграции SQLite, голоса
            // и проверки хуков нет зависимостей друг от друга и от подключения MCP.
            var voiceTask = voice is null && enableVoice && settings.Voice.Enabled
                && (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
                ? Task.Run(InitializeVoice, cancellationToken)
                : Task.CompletedTask;
            var skillsTask = Task.Run(() =>
            {
                var registry = SkillRegistry.Discover(workingDirectory, home, settings.SkillDirectories);
                return (registry, registry.BuildSystemPromptSection(settings.Coordinator.MaxInlineSkills), registry.CreateTools());
            }, cancellationToken);
            var storeTask = Task.Run(() => new ChatSessionStore(Path.Combine(home, "details.db")), cancellationToken);
            var hooksTask = HookStubs.CreateAsync(settings, journal, runtimeRef.Enqueue, runtimeRef.EnqueueRecord);

            using var connecting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var mcpTask = InitializeMcpAsync(connecting.Token);
            var localTasks = Task.WhenAll(voiceTask, skillsTask, storeTask, hooksTask);
            if (await Task.WhenAny(localTasks, mcpTask) == localTasks && !localTasks.IsCompletedSuccessfully)
            {
                // При локальной ошибке не зависаем на запросе доверия или сетевом таймауте.
                await connecting.CancelAsync();
            }

            await Task.WhenAll(localTasks, mcpTask);
            cancellationToken.ThrowIfCancellationRequested();
            var (skills, skillPrompt, skillTools) = await skillsTask;
            var chatSessions = await storeTask;
            var hooks = await hooksTask;
            if (voiceError is not null)
            {
                var warn = $"Голосовой ввод недоступен: {voiceError.Message}";
                journal.Write(LogEventLevel.Warning, $"freehand-desktop: {warn}");
                journal.RecordError(
                    voiceError,
                    new ErrorContext("InitializeVoice", AppName: "freehand-desktop", WorkingDirectory: workingDirectory),
                    writeToMainLog: false);
                notices.Add(warn);
            }

            ArgumentNullException.ThrowIfNull(mcp);
            FreehandHyperlightOptions? hyperlightOptions = null;
            if (settings.Hyperlight.Enabled)
            {
                var sandboxTools = settings.Hyperlight.ExposeMcpToolsInSandbox && mcp.Tools.Count > 0
                    ? mcp.Tools
                    : null;
                hyperlightOptions = settings.Hyperlight.ToFreehandOptions(sandboxTools);
                if (!settings.Harness.Enabled)
                {
                    standaloneHyperlight = new HyperlightExecuteCodeFunction(hyperlightOptions.ToProviderOptions(workingDirectory));
                }
            }

            var initialExternalTools = !(settings.Hyperlight.Enabled && settings.Hyperlight.ExposeMcpToolsInSandbox)
                ? mcp.Tools
                : [];
            var toolCatalog = new DynamicToolCatalog(
                initialExternalTools,
                BuildToolServerMapFrom(mcp),
                settings.Coordinator.ToToolCatalogOptions());
            coordinator = new AgentCoordinator(toolCatalog, settings.Coordinator.ToCoordinatorOptions());

            coordinator.Event += ev =>
            {
                switch (ev)
                {
                    case CoordinatorPromptProfiledEvent { IsPostResponse: false } profiled:
                        journal.Write(LogEventLevel.Information, $"[prompt] {profiled.Breakdown.FormatOneLine()}");
                        break;
                    case CoordinatorContextAdaptedEvent adapted:
                        journal.Write(adapted.IsWarning ? LogEventLevel.Warning : LogEventLevel.Information, $"[coordinator] {adapted.Message}");
                        runtimeRef.EnqueueCoordinatorEvent(new RuntimeNoticeEvent($"[Координатор] {adapted.Message}"));
                        break;
                    case CoordinatorSubagentEvent sub:
                        journal.Write(LogEventLevel.Information, $"[subagent:{sub.Role} {sub.FlowId}] {sub.Status}: {sub.Summary}");
                        if (sub.Status == "started")
                        {
                            runtimeRef.EnqueueCoordinatorEvent(new RuntimeActivityEvent($"Субагент ({sub.Role})…"));
                        }
                        else if (sub.Status is "completed" or "failed")
                        {
                            runtimeRef.EnqueueCoordinatorEvent(new RuntimeNoticeEvent($"[Субагент {sub.Role}] {sub.Summary}", IsError: sub.Status == "failed"));
                            runtimeRef.EnqueueCoordinatorEvent(new RuntimeActivityEvent("Думает…"));
                        }

                        break;
                }
            };

            var delegateTaskTool = settings.Coordinator.Enabled && settings.Coordinator.EnableSubagents
                ? coordinator.CreateDelegateTool((req, ct) => runtimeRef.ExecuteSubagentAsync(req, ct))
                : null;

            var combinedPromptParts = new List<string>();
            if (!string.IsNullOrWhiteSpace(skillPrompt))
            {
                combinedPromptParts.Add(skillPrompt.Trim());
            }

            if (coordinator.BuildCoordinatorPromptSection() is { } coordinatorPrompt)
            {
                combinedPromptParts.Add(coordinatorPrompt.Trim());
            }

            if (standaloneHyperlight is not null)
            {
                combinedPromptParts.Add(standaloneHyperlight.BuildInstructions(
                    toolsVisibleToModel: !settings.Hyperlight.ExposeMcpToolsInSandbox).Trim());
            }

            var combinedSystemPrompt = combinedPromptParts.Count == 0 ? null : string.Join("\n\n", combinedPromptParts);

            IReadOnlyList<AIFunction> BuildAdditionalTools()
            {
                var list = new List<AIFunction>(skillTools);
                if (standaloneHyperlight is not null)
                {
                    list.Add(standaloneHyperlight);
                }

                if (delegateTaskTool is not null)
                {
                    list.Add(delegateTaskTool);
                }

                if (!(settings.Hyperlight.Enabled && settings.Hyperlight.ExposeMcpToolsInSandbox))
                {
                    list.AddRange(toolCatalog.GetExposedTools());
                }

                return list;
            }

            var rawClientFactory = chatClientFactory ?? (s => s.Provider.CreateChatClient(s.Connection));
            IChatClient ManagedClientFactory(ModelSelection sel) => new ProjectPromptClient(coordinator.WrapClient(
                rawClientFactory(sel),
                () => runtimeRef.GetCurrentProfile(sel),
                flowId: "main",
                agentRole: "primary",
                onContextCompacted: (compactedMessages, _) => runtimeRef.SyncCompactedMessages(compactedMessages),
                refreshTools: runtimeRef.RefreshCurrentSessionTools), runtimeRef.GetTaskPrompt);

            AIAgent agent;
            if (settings.Harness.Enabled)
            {
                harnessAgent = new FreehandHarnessAgent(
                    ManagedClientFactory(selection),
                    selection.CreateHarnessOptions(
                        workingDirectory,
                        settings.Harness,
                        hyperlightOptions,
                        BuildAdditionalTools(),
                        combinedSystemPrompt,
                        autoApproveOverride: null,
                        mcpSkillClients: mcp.Clients,
                        chatHistoryProvider: null,
                        hooks: hooks));
                agent = harnessAgent;
            }
            else
            {
                agent = new FreehandAgent(
                    ManagedClientFactory(selection),
                    Path.Combine(home, "sessions"),
                    directory => selection.CreateAgentOptions(
                        directory,
                        workingDirectory,
                        commandTimeout,
                        BuildAdditionalTools(),
                        combinedSystemPrompt,
                        memory: settings.Memory,
                        dynamicToolsProvider: BuildAdditionalTools,
                        fallbackToolResolver: name => toolCatalog.TryGetExternalTool(name, out var fn) ? fn : null),
                    hooks);
            }

            var restoringSession = options.SessionFile is not null && File.Exists(options.SessionFile);
            AgentSession session = restoringSession
                ? await agent.DeserializeSessionAsync(
                    JsonDocument.Parse(await File.ReadAllBytesAsync(options.SessionFile!, cancellationToken)).RootElement,
                    cancellationToken: cancellationToken)
                : await agent.CreateSessionAsync(cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
            var sessionInfo = session is FreehandSession fs ? fs.Directory : "HarnessAgent";
            var hyperlightInfo = settings.Hyperlight.Enabled ? $", Hyperlight ({settings.Hyperlight.Backend})" : string.Empty;
            journal.Write(LogEventLevel.Information,
                $"freehand-desktop: режим {(settings.Harness.Enabled ? "Harness" : "Freehand")}{hyperlightInfo}, "
                + $"подключение {selection.Name} ({selection.Provider.Name}), модель {selection.Connection.Model}, "
                + $"лимит контекста {selection.ContextLimit?.ToString(CultureInfo.InvariantCulture) ?? "не задан"}, "
                + $"лимит ответа {selection.OutputLimit?.ToString(CultureInfo.InvariantCulture) ?? "не задан"}, "
                + $"MCP {mcp.ConnectedCount}/{mcp.Statuses.Count} ({mcp.Tools.Count} инстр.), скиллы {skills.Skills.Count}, "
                + $"сессия {sessionInfo}, хуки {(hooks is null ? "выключены" : hooks.Enforce ? "применяются (заглушки)" : "наблюдение (заглушки)")}");
            journal.Write(LogEventLevel.Information, $"freehand-desktop: проект — {workingDirectory}");

            if (!selection.ModelListed)
            {
                var warning = $"Модели {selection.Connection.Model} нет в списке Models подключения {selection.Name} — лимиты не заданы.";
                journal.Write(LogEventLevel.Warning, $"freehand-desktop: {warning}");
                notices.Add(warning);
            }

            if (session is FreehandSession initialFreehandSession)
            {
                var initialId = Path.GetFileName(initialFreehandSession.Directory);
                if (chatSessions.Get(initialId) is null)
                {
                    var now = DateTime.Now;
                    var created = restoringSession ? SessionDetails.GetSessionStart(initialId) ?? now : now;
                    chatSessions.Upsert(new ChatSessionRecord(
                        SessionId: initialId,
                        Title: BuildDefaultSessionTitle(created),
                        DirectoryPath: initialFreehandSession.Directory,
                        WorkingDirectory: workingDirectory,
                        CreatedAt: created,
                        UpdatedAt: now));
                }
            }

            var runtime = new FreehandRuntime(
                home,
                workingDirectory,
                commandTimeout,
                options.SessionFile,
                settings,
                selection,
                logger,
                errorLogger,
                journal,
                memoryCache,
                chatSessions,
                skills,
                mcp,
                coordinator,
                delegateTaskTool,
                standaloneHyperlight,
                combinedSystemPrompt,
                hooks,
                agent,
                harnessAgent,
                session,
                voice,
                rawClientFactory,
                ManagedClientFactory,
                notices,
                options.NoMcp,
                options.TrustProjectMcp,
                askTrustAsync);
            runtimeRef.Attach(runtime);
            FreehandLogging.SetGlobalContextProvider(() => runtime.BuildErrorContext("Global"));
            return runtime;
        }
        catch
        {
            // До успешного конструктора за созданные ресурсы отвечает запуск.
            coordinator?.Dispose();
            if (voiceOverride is null)
            {
                voice?.Dispose();
            }

            harnessAgent?.Dispose();
            standaloneHyperlight?.Dispose();
            if (mcp is not null)
            {
                await mcp.DisposeAsync().ConfigureAwait(false);
            }

            memoryCache.Dispose();
            errorLogger.Dispose();
            logger.Dispose();
            throw;
        }
    }

    /// <summary>Возвращает текущую статистику токенов.</summary>
    public UsageSnapshot? GetCurrentUsage()
    {
        if (this.LastUsage is { } cached)
        {
            return cached;
        }

        return this.Agent switch
        {
            FreehandAgent fa when this.Session is FreehandSession fs => fa.GetUsage(fs),
            FreehandHarnessAgent ha => ha.Usage,
            _ => null,
        };
    }

    /// <summary>Формирует снимок для нижнего статус-бара.</summary>
    public StatusBarState BuildStatusBarState(string activity) => new(
        this.CurrentSelection.Name,
        this.CurrentSelection.Connection.Model,
        activity,
        this.GetCurrentUsage(),
        this.CurrentSelection.ContextLimit,
        this.Mcp.ConnectedCount,
        this.Mcp.Statuses.Count,
        this.Skills.Skills.Count);

    /// <summary>Соответствие имён MCP-инструментов их серверам для <see cref="SessionDetails"/>.</summary>
    public Dictionary<string, string> BuildToolServerMap() => BuildToolServerMapFrom(this.Mcp);

    /// <summary>Выполняет ручную компактификацию контекста текущей сессии и возвращает сводку результата.</summary>
    public string CompactCurrentContext()
    {
        if (this.Agent is not FreehandAgent fa || this.Session is not FreehandSession fs)
        {
            return "Ручная компактификация доступна только в классическом режиме Freehand (в Harness работает встроенная компакция).";
        }

        var result = fa.CompactSession(fs, this.Coordinator.BudgetManager, this.CurrentSelection.Provider.Name);
        if (result is null)
        {
            return "Контекст пуст — сжимать пока нечего.";
        }

        var unloaded = this.ToolCatalog.IsOnDemandMode ? this.ToolCatalog.Deactivate() : 0;
        if (!result.Modified && unloaded == 0)
        {
            return "Контекст уже достаточно компактен — дополнительных изменений не требуется.";
        }

        var parts = new List<string>();
        if (result.SummaryNote is not null)
        {
            parts.Add(result.SummaryNote);
        }

        if (result.PrunedToolResults > 0)
        {
            parts.Add($"сжато выводов инстр.: {result.PrunedToolResults}");
        }

        if (result.StrippedReasoningBlocks > 0)
        {
            parts.Add($"очищено reasoning-блоков: {result.StrippedReasoningBlocks}");
        }

        if (result.DroppedHarnessNotes > 0)
        {
            parts.Add($"удалено старых счётчиков: {result.DroppedHarnessNotes}");
        }

        if (unloaded > 0)
        {
            parts.Add($"выгружено MCP-инструментов: {unloaded}");
        }

        var text = "✓ Контекст оптимизирован: " + string.Join("; ", parts) + ".";
        this.Journal.Write(LogEventLevel.Information, $"[coordinator] {text}");
        return text;
    }

    private static Dictionary<string, string> BuildToolServerMapFrom(McpManager manager)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var status in manager.Statuses)
        {
            foreach (var tool in status.ToolNames)
            {
                map[tool] = status.Name;
            }
        }

        return map;
    }

    /// <summary>Прерывает выполняемую задачу.</summary>
    public bool CancelCurrent()
    {
        lock (this.cancelGate)
        {
            this.runningCts?.Cancel();
            return this.runningCts is not null;
        }
    }

    /// <summary>Начинает новую чистую сессию агента и регистрирует её в таблице <c>chat_sessions</c>.</summary>
    public async Task<string> ResetSessionAsync(CancellationToken cancellationToken = default)
    {
        await this.CreateNewChatSessionAsync(cancellationToken: cancellationToken);
        return this.CurrentSessionName;
    }

    /// <summary>Создаёт новую дочернюю сессию чата с собственной рабочей папкой и сохраняет её в <see cref="ChatSessions"/>.</summary>
    public async Task<ChatSessionRecord?> CreateNewChatSessionAsync(
        string? workingDirectory = null,
        string? title = null,
        CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(workingDirectory)
            && Directory.Exists(workingDirectory)
            && !string.Equals(Path.GetFullPath(workingDirectory), this.WorkingDirectory, StringComparison.OrdinalIgnoreCase))
        {
            await this.SwitchWorkingDirectoryCoreAsync(workingDirectory, persistToCurrentSession: false, cancellationToken);
        }

        this.Session = await this.Agent.CreateSessionAsync(cancellationToken);
        this.ResetWorkflow(true);
        this.LastUsage = null;
        this.ApplyAgentConfiguration();

        if (this.Session is FreehandSession fs)
        {
            var now = DateTime.Now;
            var record = new ChatSessionRecord(
                SessionId: Path.GetFileName(fs.Directory),
                Title: string.IsNullOrWhiteSpace(title) ? BuildDefaultSessionTitle(now) : title.Trim(),
                DirectoryPath: fs.Directory,
                WorkingDirectory: this.WorkingDirectory,
                CreatedAt: now,
                UpdatedAt: now);
            this.ChatSessions.Upsert(record);
            return record;
        }

        return null;
    }

    /// <summary>
    /// Переключает рабочую папку проекта для текущей сессии на лету: обновляет пути памяти, скиллы, MCP и конфигурацию агента,
    /// сохраняя новую папку за текущей сессией в таблице <c>chat_sessions</c>.
    /// </summary>
    public Task SwitchWorkingDirectoryAsync(string nextWorkingDirectory, CancellationToken cancellationToken = default) =>
        this.SwitchWorkingDirectoryCoreAsync(nextWorkingDirectory, persistToCurrentSession: true, cancellationToken);

    private async Task SwitchWorkingDirectoryCoreAsync(
        string nextWorkingDirectory,
        bool persistToCurrentSession,
        CancellationToken cancellationToken)
    {
        this.ThrowIfGraphRunning();
        if (string.IsNullOrWhiteSpace(nextWorkingDirectory))
        {
            throw new ArgumentException("Путь к рабочей папке не указан.", nameof(nextWorkingDirectory));
        }

        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(nextWorkingDirectory.Trim()));
        if (!Directory.Exists(full))
        {
            throw new DirectoryNotFoundException($"Рабочая папка не найдена: {full}");
        }

        this.WorkingDirectory = full;
        this.ResetWorkflow(false);
        this.Settings.Memory.ResolvePaths(this.HomeDirectory, full);
        this.Skills = SkillRegistry.Discover(full, this.HomeDirectory, this.Settings.SkillDirectories);
        this.combinedSystemPrompt = this.BuildCombinedSystemPrompt();

        await this.ReloadMcpAsync(cancellationToken);
        this.ApplyAgentConfiguration();

        if (persistToCurrentSession && this.Session is FreehandSession fs)
        {
            var id = Path.GetFileName(fs.Directory);
            var now = DateTime.Now;
            var existing = this.ChatSessions.Get(id);
            if (existing is null)
            {
                var created = SessionDetails.GetSessionStart(id) ?? now;
                this.ChatSessions.Upsert(new ChatSessionRecord(
                    SessionId: id,
                    Title: BuildDefaultSessionTitle(created),
                    DirectoryPath: fs.Directory,
                    WorkingDirectory: full,
                    CreatedAt: created,
                    UpdatedAt: now));
            }
            else
            {
                this.ChatSessions.UpdateWorkingDirectory(id, full, now);
            }
        }

        this.Journal.Write(LogEventLevel.Information, $"freehand-desktop: смена рабочей папки -> {full}");
    }

    /// <summary>
    /// Переключает активную сессию на выбранную дочернюю сессию из таблицы <c>chat_sessions</c>:
    /// восстанавливает её рабочую папку проекта, открывает <see cref="FreehandSession"/> и возвращает историю из <c>context.json</c>.
    /// </summary>
    public async Task<IReadOnlyList<StoredChatMessage>> SwitchToChatSessionAsync(
        ChatSessionRecord record,
        CancellationToken cancellationToken = default)
    {
        if (this.Agent is FreehandAgent)
        {
            Directory.CreateDirectory(record.DirectoryPath);
            if (!this.TryOpenExistingSession(record.DirectoryPath))
            {
                throw new InvalidOperationException($"Не удалось открыть сессию «{record.SessionId}» ({record.DirectoryPath}).");
            }
        }

        if (!string.IsNullOrWhiteSpace(record.WorkingDirectory)
            && Directory.Exists(record.WorkingDirectory)
            && !string.Equals(Path.GetFullPath(record.WorkingDirectory), this.WorkingDirectory, StringComparison.OrdinalIgnoreCase))
        {
            await this.SwitchWorkingDirectoryCoreAsync(record.WorkingDirectory, persistToCurrentSession: false, cancellationToken);
        }
        else
        {
            this.ApplyAgentConfiguration();
        }

        this.ChatSessions.Touch(record.SessionId, DateTime.Now);
        this.ResetWorkflow(true);
        return ReadSessionTranscript(record.DirectoryPath);
    }

    /// <summary>
    /// Переносит в архив все активные чаты в таблице <c>chat_sessions</c> (не удаляя файлы сессий на диске)
    /// и создаёт чистую рабочую сессию агента.
    /// </summary>
    public async Task<int> ArchiveAllChatSessionsAsync(CancellationToken cancellationToken = default)
    {
        var archivedCount = this.ChatSessions.ArchiveAll(DateTime.Now);
        this.ResetWorkflow(true);
        this.Session = await this.Agent.CreateSessionAsync(cancellationToken).ConfigureAwait(false);
        this.LastUsage = null;
        this.ApplyAgentConfiguration();
        this.Journal.Write(LogEventLevel.Information, $"freehand-desktop: архивировано чатов: {archivedCount}");
        return archivedCount;
    }

    /// <summary>
    /// Переносит в архив указанный чат (не удаляя файлы сессии на диске).
    /// Если архивируется текущая активная сессия, создаёт чистую рабочую сессию агента.
    /// </summary>
    public async Task<bool> ArchiveChatSessionAsync(ChatSessionRecord record, CancellationToken cancellationToken = default)
    {
        var archived = this.ChatSessions.Archive(record.SessionId, DateTime.Now);
        if (!archived)
        {
            return false;
        }

        if (string.Equals(record.SessionId, this.CurrentSessionName, StringComparison.OrdinalIgnoreCase))
        {
            this.ResetWorkflow(true);
            this.Session = await this.Agent.CreateSessionAsync(cancellationToken).ConfigureAwait(false);
            this.LastUsage = null;
            this.ApplyAgentConfiguration();
        }

        this.Journal.Write(LogEventLevel.Information, $"freehand-desktop: чат {record.SessionId} перенесён в архив");
        return true;
    }

    /// <summary>Восстанавливает архивный чат в список активных и переключает на него диалог.</summary>
    public async Task<IReadOnlyList<StoredChatMessage>> UnarchiveChatSessionAsync(
        ChatSessionRecord record,
        CancellationToken cancellationToken = default)
    {
        this.ChatSessions.Unarchive(record.SessionId, DateTime.Now);
        return await this.SwitchToChatSessionAsync(record with { ArchivedAt = null }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Регистрирует текущую сессию в <see cref="ChatSessions"/>, если её там ещё нет (например, после продолжения из раздела «Сессии»).</summary>
    public ChatSessionRecord? EnsureCurrentSessionTracked()
    {
        if (this.Session is not FreehandSession fs)
        {
            return null;
        }

        var id = Path.GetFileName(fs.Directory);
        var existing = this.ChatSessions.Get(id);
        if (existing is not null)
        {
            return existing;
        }

        var now = DateTime.Now;
        var created = SessionDetails.GetSessionStart(id) ?? now;
        var transcript = ReadSessionTranscript(fs.Directory);
        var firstUser = transcript.FirstOrDefault(m => m.Role == "user")?.Text;
        var title = string.IsNullOrWhiteSpace(firstUser)
            ? BuildDefaultSessionTitle(created)
            : FormatSessionTitleFromPrompt(firstUser);
        var record = new ChatSessionRecord(
            SessionId: id,
            Title: title,
            DirectoryPath: fs.Directory,
            WorkingDirectory: this.WorkingDirectory,
            CreatedAt: created,
            UpdatedAt: now);
        this.ChatSessions.Upsert(record);
        return record;
    }

    /// <summary>Если заголовок текущей сессии ещё шаблонный, заменяет его кратким текстом первого запроса пользователя.</summary>
    public void UpdateCurrentSessionTitleIfDefault(string prompt)
    {
        if (this.Session is not FreehandSession fs || string.IsNullOrWhiteSpace(prompt))
        {
            return;
        }

        var id = Path.GetFileName(fs.Directory);
        var title = FormatSessionTitleFromPrompt(prompt);
        var now = DateTime.Now;
        var existing = this.ChatSessions.Get(id);
        if (existing is null)
        {
            this.ChatSessions.Upsert(new ChatSessionRecord(
                SessionId: id,
                Title: title,
                DirectoryPath: fs.Directory,
                WorkingDirectory: this.WorkingDirectory,
                CreatedAt: SessionDetails.GetSessionStart(id) ?? now,
                UpdatedAt: now));
        }
        else if (IsDefaultSessionTitle(existing.Title))
        {
            this.ChatSessions.UpdateTitle(id, title, now);
        }
        else
        {
            this.ChatSessions.Touch(id, now);
        }
    }

    /// <summary>Открывает существующую сессию по каталогу (для классического <see cref="FreehandAgent"/>).</summary>
    public bool TryOpenExistingSession(string sessionDirectory)
    {
        if (this.Agent is not FreehandAgent fa || !Directory.Exists(sessionDirectory))
        {
            return false;
        }

        var opened = fa.OpenSession(sessionDirectory);
        this.Session = opened;
        this.ResetWorkflow(true);
        this.LastUsage = fa.GetUsage(opened);
        return true;
    }

    /// <summary>Переключает активную модель и подключение на лету без потери контекста.</summary>
    public ModelSelection SwitchModel(ModelChoice choice)
    {
        var next = this.Settings.Resolve(choice.ProviderName, choice.ModelId);
        this.Journal.AddSecret(next.Connection.ApiKey);
        var client = this.chatClientFactory(next);
        if (this.Agent is FreehandAgent fa)
        {
            fa.SwitchModel(
                client,
                directory => next.CreateAgentOptions(
                    directory,
                    this.WorkingDirectory,
                    this.CommandTimeoutSeconds,
                    this.BuildAdditionalTools(),
                    this.combinedSystemPrompt,
                    this.CurrentReasoning,
                    this.Settings.Memory,
                    dynamicToolsProvider: this.BuildAdditionalTools,
                    fallbackToolResolver: name => this.ToolCatalog.TryGetExternalTool(name, out var fn) ? fn : null),
                next.ContextLimit,
                next.OutputLimit,
                next.Pricing,
                this.Session as FreehandSession);
            if (this.CurrentReasoning is not null)
            {
                fa.SetReasoning(this.CurrentReasoning, this.Session as FreehandSession);
            }
        }
        else if (this.Agent is FreehandHarnessAgent ha)
        {
            ha.SwitchModel(client, next.ContextLimit, next.OutputLimit, next.Pricing);
            if (this.CurrentReasoning is not null)
            {
                ha.SetReasoning(this.CurrentReasoning);
            }
        }

        this.CurrentSelection = next;
        if (this.LastUsage is not null)
        {
            this.LastUsage = this.LastUsage with { ContextWindow = next.ContextLimit };
        }

        this.Journal.Write(
            LogEventLevel.Information,
            $"freehand-desktop: переключение модели -> {next.Name} ({next.Provider.Name}), {next.Connection.Model}");
        return next;
    }

    /// <summary>Находит модель по строке запроса (<c>provider/model</c> или подстрока) и переключает её.</summary>
    public ModelSelection? SwitchModelByQuery(string query)
    {
        var all = this.Settings.ListAvailableModels();
        var slash = query.IndexOf('/');
        ModelChoice? match = null;
        if (slash > 0)
        {
            var providerName = query[..slash];
            var modelName = query[(slash + 1)..];
            match = all.FirstOrDefault(m =>
                m.ProviderName.Equals(providerName, StringComparison.OrdinalIgnoreCase)
                && (m.ModelId.Equals(modelName, StringComparison.OrdinalIgnoreCase)
                    || m.ModelId.Contains(modelName, StringComparison.OrdinalIgnoreCase)));
        }

        match ??= all.FirstOrDefault(m =>
            m.ModelId.Equals(query, StringComparison.OrdinalIgnoreCase)
            || m.ProviderName.Equals(query, StringComparison.OrdinalIgnoreCase)
            || m.ModelId.Contains(query, StringComparison.OrdinalIgnoreCase)
            || m.ModelDisplayName.Contains(query, StringComparison.OrdinalIgnoreCase));

        return match is null ? null : this.SwitchModel(match);
    }

    /// <summary>Устанавливает уровень рассуждений (<c>off</c>, <c>low</c>, <c>medium</c>, <c>high</c>, <c>extrahigh</c>).</summary>
    public ReasoningOptions? SetReasoning(string? effort)
    {
        var parsed = FreehandSettings.ParseReasoning(effort);
        this.CurrentReasoning = parsed;
        if (this.Agent is FreehandAgent fa && this.Session is FreehandSession fs)
        {
            fa.SetReasoning(parsed, fs);
        }
        else if (this.Agent is FreehandHarnessAgent ha)
        {
            ha.SetReasoning(parsed);
        }

        if (parsed is not null)
        {
            this.ShowThinking = true;
        }

        return parsed;
    }

    /// <summary>Перечитывает конфигурации MCP с диска, переподключает серверы и обновляет инструменты агента.</summary>
    public async Task ReloadMcpAsync(CancellationToken cancellationToken = default)
    {
        if (this.noMcp)
        {
            return;
        }

        // Граф держит инструменты подключённых серверов: переподключение закрыло бы их посреди работы узла.
        lock (this.cancelGate)
        {
            this.ThrowIfGraphRunning();
            this.mcpReloads++;
        }

        try
        {
            var trustResult = await McpTrust.ResolveAsync(
                this.Settings.McpServers,
                this.WorkingDirectory,
                this.HomeDirectory,
                this.trustProjectMcp,
                this.askTrustAsync,
                this.Journal.Write);

            var nextMcp = new McpManager(trustResult.Configs, this.WorkingDirectory, this.Settings.McpProviders)
            {
                Untrusted = trustResult.Untrusted,
                Warn = message => this.Journal.Write(LogEventLevel.Warning, message),
            };

            if (trustResult.Configs.Count > 0 || trustResult.Untrusted.Count > 0 || this.Settings.McpProviders.Count > 0)
            {
                await nextMcp.ConnectAllAsync(ReservedTools, cancellationToken);
            }

            var previousMcp = this.Mcp;
            this.Mcp = nextMcp;
            this.ResetWorkflow(this.explicitChat);
            await previousMcp.DisposeAsync();

            var exposedExternal = !(this.Settings.Hyperlight.Enabled && this.Settings.Hyperlight.ExposeMcpToolsInSandbox)
                ? this.Mcp.Tools
                : [];
            this.ToolCatalog.ReplaceExternalTools(exposedExternal, this.BuildToolServerMap());
            this.combinedSystemPrompt = this.BuildCombinedSystemPrompt();

            if (this.Agent is FreehandAgent fa)
            {
                var current = this.CurrentSelection;
                fa.UpdateConfiguration(
                    directory => current.CreateAgentOptions(
                        directory,
                        this.WorkingDirectory,
                        this.CommandTimeoutSeconds,
                        this.BuildAdditionalTools(),
                        this.combinedSystemPrompt,
                        this.CurrentReasoning,
                        this.Settings.Memory,
                        dynamicToolsProvider: this.BuildAdditionalTools,
                        fallbackToolResolver: name => this.ToolCatalog.TryGetExternalTool(name, out var fn) ? fn : null),
                    this.Session as FreehandSession);
            }

            this.Journal.Write(
                LogEventLevel.Information,
                $"freehand-desktop: MCP перезагружены -> {this.Mcp.ConnectedCount}/{this.Mcp.Statuses.Count} ({this.Mcp.Tools.Count} инстр.)");
        }
        finally
        {
            lock (this.cancelGate)
            {
                this.mcpReloads--;
            }
        }
    }

    /// <summary>Отказ менять MCP во время графа — до записи файла: иначе настройка сохранилась бы, но не применилась.</summary>
    private void ThrowIfGraphRunning()
    {
        lock (this.cancelGate)
        {
            if (this.graphRunning)
            {
                throw new InvalidOperationException("Идёт запуск графа — дождитесь его конца или остановите его, затем меняйте MCP-серверы.");
            }
        }
    }

    /// <summary>Возвращает все настроенные MCP-серверы с указанием источника конфигурации.</summary>
    public IReadOnlyList<McpConfiguredServer> ListConfiguredMcpServers() =>
        McpConfigStore.ListConfiguredServers(this.Settings.McpServers, this.WorkingDirectory, this.HomeDirectory);

    /// <summary>Сохраняет кастомный MCP-сервер в глобальный или проектный <c>mcp.json</c> и переподключает MCP.</summary>
    public async Task SaveCustomMcpServerAsync(
        string name,
        McpServerSettings settings,
        McpConfigScope scope,
        CancellationToken cancellationToken = default)
    {
        this.ThrowIfGraphRunning();
        var trimmedName = name.Trim();
        var filePath = McpConfigStore.GetFilePath(scope, this.HomeDirectory, this.WorkingDirectory);
        McpConfigStore.SaveServer(filePath, trimmedName, settings);

        if (scope == McpConfigScope.Project)
        {
            McpTrust.RememberTrusted(this.HomeDirectory, this.WorkingDirectory, trimmedName, settings, this.Journal.Write);
        }

        await this.ReloadMcpAsync(cancellationToken);
    }

    /// <summary>Удаляет кастомный MCP-сервер из глобального или проектного файла и переподключает MCP.</summary>
    public async Task<bool> DeleteCustomMcpServerAsync(
        string name,
        McpConfigScope scope,
        CancellationToken cancellationToken = default)
    {
        this.ThrowIfGraphRunning();
        var filePath = McpConfigStore.GetFilePath(scope, this.HomeDirectory, this.WorkingDirectory);
        var removed = McpConfigStore.DeleteServer(filePath, name);
        if (removed)
        {
            await this.ReloadMcpAsync(cancellationToken);
        }

        return removed;
    }

    /// <summary>Включает или отключает кастомный MCP-сервер и переподключает MCP.</summary>
    public async Task<bool> SetCustomMcpServerEnabledAsync(
        string name,
        McpConfigScope scope,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        var filePath = McpConfigStore.GetFilePath(scope, this.HomeDirectory, this.WorkingDirectory);
        var entries = McpManager.LoadFromFile(filePath);
        if (!entries.TryGetValue(name, out var existing))
        {
            return false;
        }

        existing.Enabled = enabled;
        await this.SaveCustomMcpServerAsync(name, existing, scope, cancellationToken);
        return true;
    }

    /// <summary>Импортирует один или несколько кастомных MCP-серверов из JSON-фрагмента и переподключает MCP.</summary>
    public async Task<IReadOnlyList<string>> ImportCustomMcpServersFromJsonAsync(
        string jsonText,
        McpConfigScope scope,
        CancellationToken cancellationToken = default)
    {
        this.ThrowIfGraphRunning();
        var parsed = McpConfigStore.ParseImportJson(jsonText);
        var filePath = McpConfigStore.GetFilePath(scope, this.HomeDirectory, this.WorkingDirectory);
        var importedNames = new List<string>(parsed.Count);

        foreach (var (serverName, cfg) in parsed)
        {
            McpConfigStore.SaveServer(filePath, serverName, cfg);
            if (scope == McpConfigScope.Project)
            {
                McpTrust.RememberTrusted(this.HomeDirectory, this.WorkingDirectory, serverName, cfg, this.Journal.Write);
            }

            importedNames.Add(serverName);
        }

        await this.ReloadMcpAsync(cancellationToken);
        return importedNames;
    }

    /// <summary>Системная рабочая папка скиллов Freehand (<c>~/.freehand/skills</c>).</summary>
    public string SystemSkillsDirectory => Path.Combine(this.HomeDirectory, "skills");

    /// <summary>Папка скиллов текущего проекта (<c>&lt;workdir&gt;/.freehand/skills</c>).</summary>
    public string ProjectSkillsDirectory => Path.Combine(this.WorkingDirectory, ".freehand", "skills");

    /// <summary>Возвращает целевую папку установки скиллов по выбранной области.</summary>
    public string GetSkillsDirectory(SkillInstallTarget target) => target == SkillInstallTarget.Project
        ? this.ProjectSkillsDirectory
        : this.SystemSkillsDirectory;

    /// <summary>Ищет скиллы (<c>SKILL.md</c>) в указанном GitHub-репозитории или локальной папке.</summary>
    public Task<SkillDiscoveryResult> DiscoverSkillsFromSourceAsync(
        string sourceInput,
        SkillInstallTarget target = SkillInstallTarget.System,
        HttpClient? httpClient = null,
        CancellationToken cancellationToken = default) =>
        SkillInstaller.DiscoverAsync(sourceInput, this.GetSkillsDirectory(target), httpClient, cancellationToken);

    /// <summary>Устанавливает выбранные скиллы в системную (или проектную) папку, обновляет индекс и перечитывает реестр скиллов.</summary>
    public SkillInstallResult InstallSkills(
        IEnumerable<DiscoveredSkillCandidate> candidates,
        SkillInstallTarget target = SkillInstallTarget.System,
        bool overwriteExisting = true)
    {
        var targetDir = this.GetSkillsDirectory(target);
        var result = SkillInstaller.Install(candidates, targetDir, overwriteExisting);
        this.ReloadSkills();
        if (result.AppliedCount > 0)
        {
            this.Skills.WriteIndex(targetDir);
        }

        this.Journal.Write(
            LogEventLevel.Information,
            $"freehand-desktop: установлены скиллы в {targetDir} (новых: {result.InstalledNames.Count}, обновлено: {result.UpdatedNames.Count}, пропущено: {result.SkippedNames.Count})");
        return result;
    }

    /// <summary>
    /// Безвозвратно удаляет скилл из системной или проектной папки, переписывает её <c>index.json</c> и перечитывает реестр.
    /// Скилл из внешней папки или из проектной папки-ссылки не удаляется: <see cref="InvalidOperationException"/>.
    /// </summary>
    public void DeleteSkill(SkillDefinition skill)
    {
        var (path, root, refusal) = SkillRegistry.GetRemovalTarget(skill, this.SystemSkillsDirectory, this.ProjectSkillsDirectory);
        if (path is null || root is null)
        {
            throw new InvalidOperationException($"Скилл «{skill.Name}» не удалён. {refusal}.");
        }

        var directory = new DirectoryInfo(path);
        if (!directory.Exists)
        {
            File.Delete(path);
        }
        else if (directory.LinkTarget is not null)
        {
            // Ссылка на каталог: убирается только она, содержимое цели не трогается.
            directory.Delete();
        }
        else
        {
            // SKILL.md уходит последним: если какой-то файл занят, скилл остаётся в списке и удаление можно повторить.
            foreach (var entry in directory.EnumerateFileSystemInfos())
            {
                if (entry.Name.Equals("SKILL.md", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (entry is DirectoryInfo { LinkTarget: null } child)
                {
                    child.Delete(recursive: true);
                }
                else
                {
                    entry.Delete();
                }
            }

            directory.Delete(recursive: true);
        }

        this.ReloadSkills();
        this.Skills.WriteIndex(root);
        this.Journal.Write(LogEventLevel.Information, $"freehand-desktop: удалён скилл «{skill.Name}» ({path})");
    }

    /// <summary>Перечитывает скиллы с диска и обновляет системный промпт и инструменты агента.</summary>
    public void ReloadSkills()
    {
        this.Skills = SkillRegistry.Discover(this.WorkingDirectory, this.HomeDirectory, this.Settings.SkillDirectories);
        this.combinedSystemPrompt = this.BuildCombinedSystemPrompt();
        this.ApplyAgentConfiguration();
    }

    /// <summary>Строит промпт для активации указанного скилла с задачей.</summary>
    public bool TryBuildSkillPrompt(string skillName, string taskText, out SkillDefinition? skill, out string prompt)
    {
        if (!this.Skills.TryGet(skillName, out skill) || skill is null)
        {
            prompt = string.Empty;
            return false;
        }

        var body = SkillRegistry.ReadBody(skill);
        prompt = string.IsNullOrWhiteSpace(taskText)
            ? $"Используй скилл «{skill.Name}» (каталог: {skill.Directory}):\n\n{body}"
            : $"Используй скилл «{skill.Name}» (каталог: {skill.Directory}) для выполнения задачи.\n\nИнструкции скилла:\n{body}\n\nЗадача:\n{taskText}";
        return true;
    }

    /// <summary>
    /// Запускает граф дизайнера. Все отказы — схема, доверие, занятость — приходят последним событием <see cref="RunFinished"/>;
    /// <see cref="CancelCurrent"/> отменяет запуск, как обычную задачу.
    /// </summary>
    /// <param name="graph">Граф.</param>
    /// <param name="agents">Агенты на момент запуска.</param>
    /// <param name="task">Текст задачи.</param>
    /// <param name="approve">Вопрос об одобрении действия узла; вопросы параллельных узлов приходят одновременно.</param>
    /// <param name="ct">Отмена запуска.</param>
    /// <param name="askTrust">Вопрос о доверии к графу и агентам проекта; без него такие графы не запускаются.</param>
    /// <param name="onEvent">События хуков и координатора, случившиеся во время запуска.</param>
    public async IAsyncEnumerable<GraphRunEvent> RunGraphAsync(
        WorkflowGraph graph,
        IReadOnlyList<AgentDefinition> agents,
        string task,
        NodeApprovalHandler approve,
        [EnumeratorCancellation] CancellationToken ct,
        Func<GraphTrustPrompt, Task<bool>>? askTrust = null,
        Action<RuntimeStreamEvent>? onEvent = null)
    {
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        string? busy;
        lock (this.cancelGate)
        {
            busy = this.runningCts is not null ? "уже выполняется другая задача"
                : this.mcpReloads > 0 ? "MCP-серверы переподключаются — повторите через несколько секунд"
                : null;
            if (busy is null)
            {
                this.runningCts = linkedCts;
                this.graphRunning = true;
            }
        }

        if (busy is not null)
        {
            yield return new RunFinished(GraphRunStatus.NodeFailed, $"Граф не запущен: {busy}", []);
            yield break;
        }

        try
        {
            // Модель чата — на момент запуска: её переключение не должно менять модель узлов на середине.
            var chat = this.CurrentSelection with { Reasoning = this.CurrentReasoning };
            var host = new GraphRunHost(
                this.Settings, this.WorkingDirectory, this.HomeDirectory, this.Skills, this.Mcp.Statuses, this.Mcp.Tools,
                model =>
                {
                    if (string.IsNullOrWhiteSpace(model))
                    {
                        return chat;
                    }

                    var slash = model.IndexOf('/');
                    if (slash <= 0 || slash == model.Length - 1)
                    {
                        throw new ArgumentException($"модель «{model}» задана не полностью — укажите «подключение/модель»");
                    }

                    var selected = this.Settings.Resolve(model[..slash], model[(slash + 1)..]);
                    this.Journal.AddSecret(selected.Connection.ApiKey);
                    return selected;
                },
                this.rawChatClientFactory, this.Coordinator, this.Hooks, this.CommandTimeoutSeconds);

            this.Journal.Write(LogEventLevel.Information, $"freehand-desktop: запуск графа «{graph.Name}», узлов {graph.Nodes.Count}");
            await foreach (var e in host.RunAsync(graph, agents, task,
                async (node, agent, tool, arguments, token) =>
                {
                    var approved = await approve(node, agent, tool, arguments, token);
                    this.Journal.Write(LogEventLevel.Information, $"  [граф {graph.Name}, узел {agent} ({node}): {tool} {(approved ? "разрешено" : "отклонено")}]");
                    return approved;
                },
                askTrust, linkedCts.Token))
            {
                // Эти очереди разбирает только обычный ход чата: неразобранное всплыло бы в следующей задаче.
                while (this.hookQueue.TryDequeue(out var hookEvent))
                {
                    onEvent?.Invoke(hookEvent);
                }

                while (this.coordinatorQueue.TryDequeue(out var coordEvent))
                {
                    onEvent?.Invoke(coordEvent);
                }

                if (e is RunFinished finished)
                {
                    this.Journal.Write(
                        finished.Status == GraphRunStatus.Completed ? LogEventLevel.Information : LogEventLevel.Warning,
                        $"freehand-desktop: граф «{graph.Name}» — {finished.Status}: {finished.Message}");
                }

                yield return e;
            }
        }
        finally
        {
            lock (this.cancelGate)
            {
                this.runningCts = null;
                this.graphRunning = false;
            }

            while (this.hookQueue.TryDequeue(out var hookEvent))
            {
                onEvent?.Invoke(hookEvent);
            }

            while (this.coordinatorQueue.TryDequeue(out var coordEvent))
            {
                onEvent?.Invoke(coordEvent);
            }
        }
    }

    /// <summary>Выполняет задачу агента со стримингом всех событий в обработчик <paramref name="onEvent"/>.</summary>
    public async Task<bool> ExecuteTaskAsync(
        string task,
        Action<RuntimeStreamEvent> onEvent,
        Func<ToolApprovalRequestContent, Task<bool>>? approvalHandler = null,
        CancellationToken cancellationToken = default)
    {
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        lock (this.cancelGate)
        {
            this.runningCts = linkedCts;
        }

        onEvent(new RuntimeActivityEvent("Думает…"));
        var succeeded = true;
        try
        {
            // Фиксируем один вариант для всех вызовов модели и подтверждений этой задачи.
            this.taskPrompt.Value = ProjectPromptStore.Load(this.HomeDirectory, this.WorkingDirectory);
            var nextMessages = new List<ChatMessage> { new(ChatRole.User, task) };
            while (true)
            {
                var sawFreehandEvent = false;
                var textBuffer = new StringBuilder();
                var thinkingBuffer = new StringBuilder();
                var approvalRequests = new List<ToolApprovalRequestContent>();

                await foreach (var update in this.Agent.RunStreamingAsync(nextMessages, this.Session, cancellationToken: linkedCts.Token))
                {
                    while (this.hookQueue.TryDequeue(out var hookEvent))
                    {
                        onEvent(hookEvent);
                    }

                    while (this.coordinatorQueue.TryDequeue(out var coordEvent))
                    {
                        onEvent(coordEvent);
                    }

                    switch (update.RawRepresentation)
                    {
                        case ModelThinkingEvent thinking:
                            sawFreehandEvent = true;
                            this.Journal.Write(thinking);
                            if (this.ShowThinking)
                            {
                                onEvent(new RuntimeThinkingEvent(thinking.Text));
                            }

                            continue;

                        case ModelTextEvent text:
                            sawFreehandEvent = true;
                            this.Journal.Write(text);
                            onEvent(new RuntimeTextEvent(text.Text));
                            continue;

                        case CommandStartedEvent started:
                            sawFreehandEvent = true;
                            this.Journal.Write(started);
                            onEvent(new RuntimeActivityEvent($"Команда: {started.Description ?? started.Command}"));
                            onEvent(new RuntimeCommandStartedEvent(started.Command, started.Description));
                            continue;

                        case CommandFinishedEvent finished:
                            sawFreehandEvent = true;
                            this.Journal.Write(finished);
                            onEvent(new RuntimeActivityEvent("Думает…"));
                            if (finished.Result is { } res)
                            {
                                onEvent(new RuntimeCommandFinishedEvent(
                                    finished.Command, res.ExitCode, res.Duration.TotalSeconds, res.TimedOut, null));
                            }
                            else
                            {
                                onEvent(new RuntimeCommandFinishedEvent(
                                    finished.Command, null, 0, false, finished.ModelText));
                            }

                            continue;

                        case ToolStartedEvent started:
                            sawFreehandEvent = true;
                            this.Journal.Write(started);
                            onEvent(new RuntimeActivityEvent($"Инструмент: {started.ToolName}"));
                            onEvent(new RuntimeToolStartedEvent(started.ToolName, started.ArgumentsSummary));
                            continue;

                        case ToolFinishedEvent finished:
                            sawFreehandEvent = true;
                            this.Journal.Write(finished);
                            onEvent(new RuntimeActivityEvent("Думает…"));
                            onEvent(new RuntimeToolFinishedEvent(finished.ToolName, finished.IsError, finished.Duration.TotalSeconds));
                            continue;

                        case ContextEditedEvent edited:
                            sawFreehandEvent = true;
                            this.Journal.Write(edited);
                            onEvent(new RuntimeContextEditedEvent(edited.MessagesBefore, edited.MessagesAfter));
                            continue;

                        case MeterEvent meter:
                            sawFreehandEvent = true;
                            this.Journal.Write(meter);
                            if (meter.Usage is { } usage)
                            {
                                this.LastUsage = usage;
                                onEvent(new RuntimeUsageEvent(usage));
                            }

                            continue;

                        case FreehandAgent.FinalReply:
                            sawFreehandEvent = true;
                            continue;
                    }

                    // Стандартные обновления Microsoft Agent Framework (HarnessAgent).
                    foreach (var content in update.Contents)
                    {
                        switch (content)
                        {
                            case TextReasoningContent reasoning when !string.IsNullOrEmpty(reasoning.Text):
                                thinkingBuffer.Append(reasoning.Text);
                                break;
                            case TextContent text when !string.IsNullOrEmpty(text.Text):
                                textBuffer.Append(text.Text);
                                break;
                            case FunctionCallContent call:
                                onEvent(new RuntimeActivityEvent($"Инструмент: {call.Name}"));
                                this.Journal.Write(LogEventLevel.Information, $"⚙ {call.Name}");
                                onEvent(new RuntimeToolStartedEvent(call.Name, null));
                                break;
                            case FunctionResultContent:
                                onEvent(new RuntimeActivityEvent("Думает…"));
                                break;
                            case ToolApprovalRequestContent approval:
                                approvalRequests.Add(approval);
                                break;
                        }
                    }
                }

                if (!sawFreehandEvent)
                {
                    if (thinkingBuffer.Length > 0)
                    {
                        var thinkingText = thinkingBuffer.ToString();
                        this.Journal.Write(LogEventLevel.Information, $"[thinking]\n{thinkingText}");
                        if (this.ShowThinking)
                        {
                            onEvent(new RuntimeThinkingEvent(thinkingText));
                        }
                    }

                    if (textBuffer.Length > 0)
                    {
                        var replyText = textBuffer.ToString();
                        this.Journal.Write(LogEventLevel.Information, replyText);
                        onEvent(new RuntimeTextEvent(replyText));
                    }

                    if (this.Agent is FreehandHarnessAgent ha && ha.Usage is { } harnessUsage)
                    {
                        this.LastUsage = harnessUsage;
                        onEvent(new RuntimeUsageEvent(harnessUsage));
                    }
                }

                if (approvalRequests.Count == 0)
                {
                    break;
                }

                var responses = new List<AIContent>(approvalRequests.Count);
                foreach (var request in approvalRequests)
                {
                    var callName = request.ToolCall is FunctionCallContent fc ? fc.Name : request.ToolCall.CallId;
                    onEvent(new RuntimeActivityEvent($"Подтверждение: {callName}"));
                    var approved = approvalHandler is not null
                        ? await approvalHandler(request)
                        : this.Settings.Harness.AutoApproveAllTools;
                    this.Journal.Write(LogEventLevel.Information, $"  [подтверждение {callName}: {(approved ? "разрешено" : "отклонено")}]");
                    onEvent(new RuntimeNoticeEvent(approved ? $"✓ Инструмент «{callName}» разрешён." : $"✗ Инструмент «{callName}» отклонён."));
                    responses.Add(request.CreateResponse(approved));
                }

                onEvent(new RuntimeActivityEvent("Думает…"));
                nextMessages = [new ChatMessage(ChatRole.User, responses)];
            }
        }
        catch (OperationCanceledException) when (linkedCts.IsCancellationRequested)
        {
            succeeded = false;
            this.Journal.Write(LogEventLevel.Warning, "freehand-desktop: прервано.");
            onEvent(new RuntimeNoticeEvent("Задача прервана пользователем."));
        }
        catch (Exception ex)
        {
            succeeded = false;
            var report = this.RecordError(ex, "ExecuteTask");
            var logHint = string.IsNullOrWhiteSpace(report.ErrorLogPath)
                ? string.Empty
                : $"\nПодробный отчёт [{report.ErrorId}] записан в:\n{report.ErrorLogPath}\nИспользуйте /logs или раздел «Среда» → «Копировать последнюю ошибку», чтобы отправить отчёт.";
            onEvent(new RuntimeNoticeEvent($"Ошибка: {report.Summary}{logHint}", IsError: true));
        }
        finally
        {
            this.taskPrompt.Value = null;
            lock (this.cancelGate)
            {
                this.runningCts = null;
            }

            while (this.hookQueue.TryDequeue(out var hookEvent))
            {
                onEvent(hookEvent);
            }

            while (this.coordinatorQueue.TryDequeue(out var coordEvent))
            {
                onEvent(coordEvent);
            }

            onEvent(new RuntimeActivityEvent("Готов"));
            this.SaveCurrentSessionDetails();
        }

        if (this.SessionFile is not null)
        {
            try
            {
                await File.WriteAllTextAsync(
                    this.SessionFile,
                    (await this.Agent.SerializeSessionAsync(this.Session, cancellationToken: CancellationToken.None)).GetRawText(),
                    CancellationToken.None);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                var report = this.RecordError(ex, "SerializeSession");
                onEvent(new RuntimeNoticeEvent($"Не удалось записать сессию в {this.SessionFile}: {ex.Message} [{report.ErrorId}]", IsError: true));
            }
        }

        return succeeded;
    }

    /// <summary>Выполняет команду локального кэша <see cref="MemoryCache"/> (<c>get</c>, <c>set</c>, <c>del</c>, <c>list</c>, <c>clear</c>).</summary>
    public Task<(int ExitCode, string Output, string Error)> RunKvCommandAsync(string[] kvArgs) =>
        Task.FromResult(this.MemoryCache.ExecuteCommand(kvArgs));

    /// <summary>Сохраняет детализацию текущей сессии в SQLite <c>details.db</c>.</summary>
    public void SaveCurrentSessionDetails()
    {
        if (this.Session is not FreehandSession fs)
        {
            return;
        }

        try
        {
            var report = SessionDetails.Analyze(fs.Directory, null, this.LogsDirectory, this.BuildToolServerMap());
            new SessionDetailsStore(this.DetailsDatabasePath).Save(report, DateTime.Now);
        }
        catch (Exception ex)
        {
            this.Journal.Write(LogEventLevel.Warning, $"freehand-desktop: не удалось сохранить детализацию сессии: {ex.Message}");
            this.RecordError(ex, "SaveCurrentSessionDetails", writeToMainLog: false);
        }
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref this.disposed, 1) != 0)
        {
            return;
        }

        FreehandLogging.SetGlobalContextProvider(null);
        this.CancelCurrent();
        this.workflow?.Dispose();
        this.Coordinator.Dispose();
        this.Voice?.Dispose();
        this.harnessAgent?.Dispose();
        this.standaloneHyperlight?.Dispose();
        await this.Mcp.DisposeAsync().ConfigureAwait(false);
        this.MemoryCache.Dispose();
        this.errorLogger.Dispose();
        this.logger.Dispose();
    }

    private string? BuildCombinedSystemPrompt()
    {
        var parts = new List<string>();
        var skillPrompt = this.Skills.BuildSystemPromptSection(this.Settings.Coordinator.MaxInlineSkills);
        if (!string.IsNullOrWhiteSpace(skillPrompt))
        {
            parts.Add(skillPrompt.Trim());
        }

        if (this.Coordinator.BuildCoordinatorPromptSection() is { } coordPrompt)
        {
            parts.Add(coordPrompt.Trim());
        }

        if (this.standaloneHyperlight is not null)
        {
            parts.Add(this.standaloneHyperlight.BuildInstructions(
                toolsVisibleToModel: !this.Settings.Hyperlight.ExposeMcpToolsInSandbox).Trim());
        }

        return parts.Count == 0 ? null : string.Join("\n\n", parts);
    }

    private void ApplyAgentConfiguration()
    {
        if (this.Agent is FreehandAgent fa)
        {
            var current = this.CurrentSelection;
            fa.UpdateConfiguration(
                directory => current.CreateAgentOptions(
                    directory,
                    this.WorkingDirectory,
                    this.CommandTimeoutSeconds,
                    this.BuildAdditionalTools(),
                    this.combinedSystemPrompt,
                    this.CurrentReasoning,
                    this.Settings.Memory,
                    dynamicToolsProvider: this.BuildAdditionalTools,
                    fallbackToolResolver: name => this.ToolCatalog.TryGetExternalTool(name, out var fn) ? fn : null),
                this.Session as FreehandSession);
        }
    }

    private static string BuildDefaultSessionTitle(DateTime timestamp) =>
        $"Сессия {timestamp.ToString("HH:mm", CultureInfo.InvariantCulture)}";

    private static bool IsDefaultSessionTitle(string title) =>
        string.IsNullOrWhiteSpace(title)
        || title.StartsWith("Сессия ", StringComparison.OrdinalIgnoreCase)
        || title.StartsWith("Новая сессия", StringComparison.OrdinalIgnoreCase);

    private static string FormatSessionTitleFromPrompt(string prompt)
    {
        var oneLine = string.Join(
            ' ',
            prompt.Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (oneLine.Length <= 42)
        {
            return oneLine;
        }

        return oneLine[..41].TrimEnd() + "…";
    }

    private static string ExtractTextContents(ChatMessage message)
    {
        if (message.Contents.Count == 0)
        {
            return message.Text ?? string.Empty;
        }

        var parts = message.Contents
            .OfType<TextContent>()
            .Select(c => c.Text)
            .Where(t => !string.IsNullOrEmpty(t))
            .ToList();
        return parts.Count > 0 ? string.Concat(parts) : string.Empty;
    }

    private static string ExtractThinkingContents(ChatMessage message)
    {
        var parts = message.Contents
            .OfType<TextReasoningContent>()
            .Select(c => c.Text)
            .Where(t => !string.IsNullOrEmpty(t))
            .ToList();
        return parts.Count > 0 ? string.Concat(parts) : string.Empty;
    }

    private IReadOnlyList<AIFunction> BuildAdditionalTools()
    {
        var list = new List<AIFunction>(this.Skills.CreateTools());
        if (this.standaloneHyperlight is not null)
        {
            list.Add(this.standaloneHyperlight);
        }

        if (this.delegateTaskTool is not null)
        {
            list.Add(this.delegateTaskTool);
        }

        if (!(this.Settings.Hyperlight.Enabled && this.Settings.Hyperlight.ExposeMcpToolsInSandbox))
        {
            list.AddRange(this.ToolCatalog.GetExposedTools());
        }

        return list;
    }

    private Task<string> ExecuteSubagentAsync(SubagentTaskRequest request, CancellationToken cancellationToken)
    {
        var parentSessionDir = this.Session is FreehandSession fs
            ? fs.Directory
            : Path.Combine(this.HomeDirectory, "sessions", "harness");
        var rawClient = this.rawChatClientFactory(this.CurrentSelection);
        return this.Coordinator.RunSubagentAsync(
            request,
            rawClient,
            this.CurrentSelection.ToEndpointProfile(),
            this.WorkingDirectory,
            parentSessionDir,
            shell: null,
            skills: this.Skills,
            defaultTimeoutSeconds: this.CommandTimeoutSeconds,
            reasoning: this.CurrentReasoning,
            cancellationToken: cancellationToken);
    }

    private void EnqueueHook(string line) => this.hookQueue.Enqueue(new RuntimeHookEvent(line));

    private void EnqueueHookRecord(HookEventRecord record) =>
        this.hookQueue.Enqueue(new RuntimeHookEvent(record.FormattedLine, record));

    private void EnqueueCoordinatorEvent(RuntimeStreamEvent ev) => this.coordinatorQueue.Enqueue(ev);

    private sealed class RuntimeHookSink(
        Action<string>? externalCallback,
        Action<HookEventRecord>? externalRecordCallback)
    {
        private FreehandRuntime? target;

        public void Attach(FreehandRuntime runtime) => this.target = runtime;

        public string? GetTaskPrompt() => this.target?.taskPrompt.Value;

        public LlmEndpointProfile GetCurrentProfile(ModelSelection fallback) =>
            this.target?.CurrentSelection.ToEndpointProfile() ?? fallback.ToEndpointProfile();

        public void SyncCompactedMessages(IReadOnlyList<ChatMessage> compactedMessages)
        {
            if (this.target is { Agent: FreehandAgent fa, Session: FreehandSession fs })
            {
                fa.ReplaceSessionMessages(fs, compactedMessages);
            }
        }

        public IReadOnlyList<AITool>? RefreshCurrentSessionTools() =>
            this.target is { Agent: FreehandAgent fa, Session: FreehandSession fs }
                ? fa.RefreshSessionTools(fs)
                : null;

        public Task<string> ExecuteSubagentAsync(SubagentTaskRequest request, CancellationToken cancellationToken) =>
            this.target is not null
                ? this.target.ExecuteSubagentAsync(request, cancellationToken)
                : Task.FromResult("[delegate_task error] Runtime is not initialized yet.");

        public void EnqueueCoordinatorEvent(RuntimeStreamEvent ev) => this.target?.EnqueueCoordinatorEvent(ev);

        public void Enqueue(string line)
        {
            // Когда подключён структурированный приёмник onRecord, очередь потока заполняется через EnqueueRecord,
            // чтобы не дублировать событие хука в ленте ExecuteTaskAsync.
            if (externalRecordCallback is null)
            {
                this.target?.EnqueueHook(line);
            }

            externalCallback?.Invoke(line);
        }

        public void EnqueueRecord(HookEventRecord record)
        {
            this.target?.EnqueueHookRecord(record);
            externalRecordCallback?.Invoke(record);
        }
    }
}
