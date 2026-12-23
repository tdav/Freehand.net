using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Freehand.Agents;
using Freehand.Agents.Avalonia.Services;
using Freehand.Agents.Host;

namespace Freehand.Agents.Avalonia.ViewModels;

/// <summary>Элемент списка сессий для раздела «Сессии».</summary>
public sealed record SessionListEntry(
    string Name,
    string DirectoryPath,
    string? NextSessionName,
    bool IsCurrent,
    bool CanResume);

/// <summary>Пара показатель–значение для сводной таблицы отчёта.</summary>
public sealed record MetricRow(string Label, string Value);

/// <summary>Строка детальной разбивки токенов по конкретному скиллу, MCP-инструменту/серверу, оболочке или диалогу.</summary>
public sealed record TokenBreakdownRow(
    string Name,
    string Category,
    string ServerOrAction,
    long Calls,
    long InputTokens,
    long OutputTokens,
    long TotalTokens,
    long ContextAddedTokens,
    string SharePercentText);

/// <summary>ViewModel раздела «Сессии и детали»: список сессий, детализация токенов с круговыми диаграммами и история SQLite <c>details.db</c>.</summary>
public sealed class SessionsViewModel : ObservableObject, IDisposable
{
    private FreehandRuntime? runtime;
    private SessionListEntry? selectedSession;
    private SessionReport? selectedReport;
    private int selectedTabIndex;
    private string fromDateText = string.Empty;
    private string toDateText = string.Empty;
    private string databasePath = string.Empty;
    private string statusMessage = string.Empty;
    private string reportHeader = "Выберите сессию для просмотра детализации.";
    private string tokenStructurePieMermaid = string.Empty;
    private string breakdownPieMermaid = string.Empty;
    private Bitmap? tokenStructurePieBitmap;
    private Bitmap? breakdownPieBitmap;
    private string pieChartEmptyHint = "Для выбранной сессии пока нет данных по токенам (ходов ещё не было).";
    private bool isDarkTheme;

    /// <summary>Создаёт ViewModel детализации сессий.</summary>
    public SessionsViewModel()
    {
        this.RefreshCommand = new RelayCommand(this.Refresh);
        this.OpenTasksCommand = new AsyncRelayCommand(
            () => this.OpenTasksHandler?.Invoke() ?? Task.CompletedTask,
            () => this.WorkflowEnabled && this.CanOpenTasks);
        this.IndexAllCommand = new RelayCommand(this.IndexAllSessions);
        this.LoadHistoryCommand = new RelayCommand(this.LoadHistory);
        this.ResumeSessionCommand = new RelayCommand(this.ResumeSelectedSession, () => this.SelectedSession is { CanResume: true });
        this.ArchiveAllChatsCommand = new AsyncRelayCommand(this.ArchiveAllChatsAsync, () => this.runtime is not null);
    }

    /// <summary>Вызывается, когда пользователь продолжает существующую сессию.</summary>
    public event Action<string>? SessionResumed;
    public Func<Task>? OpenTasksHandler { get; set; }
    public IAsyncRelayCommand OpenTasksCommand { get; }
    public bool WorkflowEnabled => this.runtime?.Settings.Workflow.Enabled == true;
    internal bool CanOpenTasks { get; set; } = true;

    /// <summary>Обработчик архивации всех активных чатов (подключается из <see cref="MainWindowViewModel"/>).</summary>
    public Func<Task<int>>? ArchiveAllChatsHandler { get; set; }

    /// <summary>Список каталогов сессий.</summary>
    public ObservableCollection<SessionListEntry> Sessions { get; } = [];

    /// <summary>Сводные показатели выбранной сессии (точные числа до 1 токена).</summary>
    public ObservableCollection<MetricRow> SummaryMetrics { get; } = [];

    /// <summary>Полная детализация токенов по каждому скиллу, каждому MCP-инструменту, оболочке и прямому диалогу.</summary>
    public ObservableCollection<TokenBreakdownRow> TokenBreakdownRows { get; } = [];

    /// <summary>Детализация токенов по каждому скиллу.</summary>
    public ObservableCollection<TokenBreakdownRow> SkillTokenRows { get; } = [];

    /// <summary>Детализация токенов по каждому MCP-серверу и MCP-инструменту.</summary>
    public ObservableCollection<TokenBreakdownRow> McpTokenRows { get; } = [];

    /// <summary>Ходы выбранной сессии.</summary>
    public ObservableCollection<TurnRow> Turns { get; } = [];

    /// <summary>Сводка инструментов выбранной сессии.</summary>
    public ObservableCollection<ToolRow> Tools { get; } = [];

    /// <summary>Сводка скиллов выбранной сессии.</summary>
    public ObservableCollection<SkillRow> Skills { get; } = [];

    /// <summary>Команды оболочки выбранной сессии.</summary>
    public ObservableCollection<CommandCallRow> Commands { get; } = [];

    /// <summary>Вызовы MCP и встроенных инструментов выбранной сессии.</summary>
    public ObservableCollection<ToolCallRow> ToolCalls { get; } = [];

    /// <summary>Промпты пользователя в выбранной сессии.</summary>
    public ObservableCollection<string> Prompts { get; } = [];

    /// <summary>Строки истории из SQLite за выбранный период.</summary>
    public ObservableCollection<HistoryRow> HistorySessions { get; } = [];

    /// <summary>Суммарные инструменты за период.</summary>
    public ObservableCollection<ToolRow> HistoryTools { get; } = [];

    /// <summary>Суммарные скиллы за период.</summary>
    public ObservableCollection<SkillRow> HistorySkills { get; } = [];

    /// <summary>Выбранная сессия из списка.</summary>
    public SessionListEntry? SelectedSession
    {
        get => this.selectedSession;
        set
        {
            if (this.SetProperty(ref this.selectedSession, value))
            {
                this.ResumeSessionCommand.NotifyCanExecuteChanged();
                this.LoadSelectedSessionReport();
            }
        }
    }

    /// <summary>Индекс активной вкладки (0 — «Детализация токенов»).</summary>
    public int SelectedTabIndex
    {
        get => this.selectedTabIndex;
        set => this.SetProperty(ref this.selectedTabIndex, value);
    }

    /// <summary>Дата начала периода истории (ГГГГ-ММ-ДД).</summary>
    public string FromDateText
    {
        get => this.fromDateText;
        set => this.SetProperty(ref this.fromDateText, value);
    }

    /// <summary>Дата окончания периода истории (ГГГГ-ММ-ДД).</summary>
    public string ToDateText
    {
        get => this.toDateText;
        set => this.SetProperty(ref this.toDateText, value);
    }

    /// <summary>Путь к базе SQLite <c>details.db</c>.</summary>
    public string DatabasePath
    {
        get => this.databasePath;
        private set => this.SetProperty(ref this.databasePath, value);
    }

    /// <summary>Заголовок выбранного отчёта.</summary>
    public string ReportHeader
    {
        get => this.reportHeader;
        private set => this.SetProperty(ref this.reportHeader, value);
    }

    /// <summary>Статусная строка операций.</summary>
    public string StatusMessage
    {
        get => this.statusMessage;
        private set => this.SetProperty(ref this.statusMessage, value);
    }

    /// <summary>Исходник Mermaid-диаграммы пирога структуры токенов (вход/кэш/выход).</summary>
    public string TokenStructurePieMermaid
    {
        get => this.tokenStructurePieMermaid;
        private set => this.SetProperty(ref this.tokenStructurePieMermaid, value);
    }

    /// <summary>Исходник Mermaid-диаграммы пирога распределения токенов по скиллам, MCP и инструментам.</summary>
    public string BreakdownPieMermaid
    {
        get => this.breakdownPieMermaid;
        private set => this.SetProperty(ref this.breakdownPieMermaid, value);
    }

    /// <summary>Растровое изображение круговой диаграммы структуры токенов.</summary>
    public Bitmap? TokenStructurePieBitmap
    {
        get => this.tokenStructurePieBitmap;
        private set
        {
            var old = this.tokenStructurePieBitmap;
            if (this.SetProperty(ref this.tokenStructurePieBitmap, value))
            {
                old?.Dispose();
                this.OnPropertyChanged(nameof(this.HasTokenStructurePie));
                this.OnPropertyChanged(nameof(this.HasAnyPieChart));
            }
        }
    }

    /// <summary>Растровое изображение круговой диаграммы распределения токенов по скиллам и MCP.</summary>
    public Bitmap? BreakdownPieBitmap
    {
        get => this.breakdownPieBitmap;
        private set
        {
            var old = this.breakdownPieBitmap;
            if (this.SetProperty(ref this.breakdownPieBitmap, value))
            {
                old?.Dispose();
                this.OnPropertyChanged(nameof(this.HasBreakdownPie));
                this.OnPropertyChanged(nameof(this.HasAnyPieChart));
            }
        }
    }

    /// <summary>Отрисована ли круговая диаграмма структуры токенов.</summary>
    public bool HasTokenStructurePie => this.tokenStructurePieBitmap is not null;

    /// <summary>Отрисована ли круговая диаграмма по скиллам и MCP.</summary>
    public bool HasBreakdownPie => this.breakdownPieBitmap is not null;

    /// <summary>Есть ли хотя бы одна круговая диаграмма для отображения.</summary>
    public bool HasAnyPieChart => this.HasTokenStructurePie || this.HasBreakdownPie;

    /// <summary>Есть ли детализация токенов по скиллам.</summary>
    public bool HasSkillTokenRows => this.SkillTokenRows.Count > 0;

    /// <summary>Есть ли детализация токенов по MCP.</summary>
    public bool HasMcpTokenRows => this.McpTokenRows.Count > 0;

    /// <summary>Подсказка при отсутствии данных токенов для диаграмм.</summary>
    public string PieChartEmptyHint
    {
        get => this.pieChartEmptyHint;
        private set => this.SetProperty(ref this.pieChartEmptyHint, value);
    }

    /// <summary>Текущий разобранный отчёт.</summary>
    public SessionReport? SelectedReport => this.selectedReport;

    /// <summary>Обновить список сессий и историю.</summary>
    public IRelayCommand RefreshCommand { get; }

    /// <summary>Проиндексировать все сессии в SQLite (/details all).</summary>
    public IRelayCommand IndexAllCommand { get; }

    /// <summary>Применить фильтр периода к истории из SQLite.</summary>
    public IRelayCommand LoadHistoryCommand { get; }

    /// <summary>Продолжить выбранную сессию в чате.</summary>
    public IRelayCommand ResumeSessionCommand { get; }

    /// <summary>Перенести все активные чаты в архив.</summary>
    public IAsyncRelayCommand ArchiveAllChatsCommand { get; }

    /// <summary>Привязывает runtime и загружает список сессий.</summary>
    public void AttachRuntime(FreehandRuntime nextRuntime)
    {
        this.runtime = nextRuntime;
        this.OnPropertyChanged(nameof(this.WorkflowEnabled));
        this.OpenTasksCommand.NotifyCanExecuteChanged();
        this.DatabasePath = nextRuntime.DetailsDatabasePath;
        this.isDarkTheme = Application.Current?.ActualThemeVariant == ThemeVariant.Dark;
        this.ArchiveAllChatsCommand.NotifyCanExecuteChanged();
        this.Refresh();
    }

    /// <summary>Обновляет тему круговых диаграмм (Светлая / Тёмная) и перерисовывает их.</summary>
    public void UpdateTheme(bool isDark)
    {
        if (this.isDarkTheme == isDark && (this.HasAnyPieChart || string.IsNullOrEmpty(this.tokenStructurePieMermaid)))
        {
            return;
        }

        this.isDarkTheme = isDark;
        this.RenderPieCharts();
    }

    /// <summary>Открывает вкладку «Детализация токенов» для указанной сессии (активной или архивной).</summary>
    public void OpenTokenDetailsForSession(string sessionId, string directoryPath)
    {
        this.Refresh(sessionId, directoryPath);

        var match = this.Sessions.FirstOrDefault(s =>
            string.Equals(s.Name, sessionId, StringComparison.OrdinalIgnoreCase)
            || string.Equals(s.DirectoryPath, directoryPath, StringComparison.OrdinalIgnoreCase));

        if (match is not null)
        {
            // Принудительно перезагружаем отчёт даже если эта сессия уже была выбрана, чтобы подтянуть свежие токены.
            if (ReferenceEquals(this.selectedSession, match))
            {
                this.LoadSelectedSessionReport();
            }
            else
            {
                this.SelectedSession = match;
            }
        }

        this.SelectedTabIndex = 0;
    }

    /// <summary>Обновляет список сессий на диске и историю из SQLite.</summary>
    public void Refresh() => this.Refresh(null, null);

    private void Refresh(string? sessionId, string? directoryPath)
    {
        var previousName = this.selectedSession?.Name;
        this.Sessions.Clear();
        if (this.runtime is null)
        {
            return;
        }

        var currentName = this.runtime.Session is FreehandSession fs ? Path.GetFileName(fs.Directory) : null;
        var entries = new List<SessionListEntry>();
        foreach (var (dir, next) in SessionDetails.ListSessions(this.runtime.SessionsRoot))
        {
            var name = Path.GetFileName(dir);
            var isCurrent = string.Equals(name, currentName, StringComparison.OrdinalIgnoreCase);
            entries.Add(new SessionListEntry(name, dir, next, isCurrent, !this.runtime.IsHarnessMode && !isCurrent));
        }

        if (!string.IsNullOrWhiteSpace(sessionId) && directoryPath is not null
            && !entries.Any(s => string.Equals(s.Name, sessionId, StringComparison.OrdinalIgnoreCase)
                || string.Equals(s.DirectoryPath, directoryPath, StringComparison.OrdinalIgnoreCase)))
        {
            var isCurrent = string.Equals(sessionId, currentName, StringComparison.OrdinalIgnoreCase);
            entries.Add(new SessionListEntry(sessionId, directoryPath, null, isCurrent,
                !this.runtime.IsHarnessMode && !isCurrent && Directory.Exists(directoryPath)));
        }

        var order = this.GetSessionOrder();
        foreach (var entry in entries.OrderByDescending(s => order(s.Name)))
        {
            this.Sessions.Add(entry);
        }

        if (this.Sessions.Count > 0)
        {
            this.SelectedSession = this.Sessions.FirstOrDefault(s => string.Equals(s.Name, previousName, StringComparison.OrdinalIgnoreCase))
                ?? this.Sessions[0];
        }
        else
        {
            this.SelectedSession = null;
        }

        this.LoadHistory(order);
    }

    // В имени каталога время указано до секунды. Для чатов используем точность и
    // порядок вставки из SQLite, как в основной истории, включая архивные чаты.
    private Func<string, (DateTime CreatedAt, int Rank)> GetSessionOrder()
    {
        var known = this.runtime!.ChatSessions.ListAll(includeArchived: true)
            .Select((record, index) => (record.SessionId, record.CreatedAt, Rank: -index))
            .ToDictionary(s => s.SessionId, s => (s.CreatedAt, s.Rank), StringComparer.Ordinal);
        return id => known.TryGetValue(id, out var order)
            ? order
            : (SessionDetails.GetSessionStart(id) ?? DateTime.MinValue, int.MinValue);
    }

    /// <summary>Строит Mermaid-код круговой диаграммы структуры токенов (вход без кэша, кэш, выход).</summary>
    public static string BuildTokenStructurePieMermaid(long inputTokens, long cachedTokens, long outputTokens)
    {
        var cached = Math.Clamp(cachedTokens, 0, Math.Max(0, inputTokens));
        var freshInput = Math.Max(0, inputTokens - cached);
        var output = Math.Max(0, outputTokens);

        if (freshInput + cached + output <= 0)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        sb.AppendLine("pie showData");
        sb.AppendLine("    title Структура токенов сессии");
        if (freshInput > 0)
        {
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"    \"Вход (новые)\" : {freshInput}"));
        }

        if (cached > 0)
        {
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"    \"Вход (из кэша)\" : {cached}"));
        }

        if (output > 0)
        {
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"    \"Выход\" : {output}"));
        }

        return sb.ToString();
    }

    /// <summary>Строит Mermaid-код круговой диаграммы распределения токенов по скиллам, MCP и инструментам.</summary>
    public static string BuildBreakdownPieMermaid(IReadOnlyList<TokenBreakdownRow> rows)
    {
        var nonZero = rows.Where(r => r.TotalTokens > 0).ToList();
        if (nonZero.Count == 0)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        sb.AppendLine("pie showData");
        sb.AppendLine("    title Токены по скиллам, MCP и инструментам");
        foreach (var row in nonZero.Take(12))
        {
            var rawLabel = row.Category switch
            {
                "Скилл" => $"Скилл · {row.Name}",
                "MCP" => $"MCP · {row.ServerOrAction}/{row.Name}",
                "Оболочка" => $"Оболочка · {row.Name}",
                "Встроенный" => $"Инструмент · {row.Name}",
                _ => row.Name,
            };
            var safeLabel = SanitizeMermaidLabel(rawLabel);
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"    \"{safeLabel}\" : {row.TotalTokens}"));
        }

        var tail = nonZero.Skip(12).Sum(r => r.TotalTokens);
        if (tail > 0)
        {
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"    \"Прочее\" : {tail}"));
        }

        return sb.ToString();
    }

    /// <summary>Собирает точную детализацию токенов до каждого скилла, MCP-инструмента/сервера, оболочки и прямого диалога.</summary>
    public static List<TokenBreakdownRow> BuildTokenBreakdown(SessionReport report)
    {
        var totalSessionTokens = Math.Max(0, report.Totals.InputTokens + report.Totals.OutputTokens);
        var rows = new List<TokenBreakdownRow>();
        long attributed = 0;

        static string FormatShare(long tokens, long total) =>
            total > 0
                ? string.Create(CultureInfo.InvariantCulture, $"{tokens * 100.0 / total:0.0}%")
                : "0.0%";

        // 1. Каждый использованный скилл.
        foreach (var skill in report.Skills.OrderByDescending(s => s.TurnInputTokens + s.TurnOutputTokens).ThenByDescending(s => s.Count))
        {
            var sum = skill.TurnInputTokens + skill.TurnOutputTokens;
            attributed += sum;
            rows.Add(new TokenBreakdownRow(
                Name: skill.Skill,
                Category: "Скилл",
                ServerOrAction: skill.Action,
                Calls: skill.Count,
                InputTokens: skill.TurnInputTokens,
                OutputTokens: skill.TurnOutputTokens,
                TotalTokens: sum,
                ContextAddedTokens: skill.ContextAddedTokens,
                SharePercentText: FormatShare(sum, totalSessionTokens)));
        }

        // 2. Каждый использованный MCP-инструмент (с указанием MCP-сервера).
        foreach (var mcpTool in report.Tools
            .Where(t => string.Equals(t.Kind, "MCP", StringComparison.OrdinalIgnoreCase) && t.Calls > 0)
            .OrderByDescending(t => t.TurnInputTokens + t.TurnOutputTokens)
            .ThenByDescending(t => t.Calls))
        {
            var sum = mcpTool.TurnInputTokens + mcpTool.TurnOutputTokens;
            attributed += sum;
            rows.Add(new TokenBreakdownRow(
                Name: mcpTool.Tool,
                Category: "MCP",
                ServerOrAction: mcpTool.Server,
                Calls: mcpTool.Calls,
                InputTokens: mcpTool.TurnInputTokens,
                OutputTokens: mcpTool.TurnOutputTokens,
                TotalTokens: sum,
                ContextAddedTokens: mcpTool.ContextAddedTokens,
                SharePercentText: FormatShare(sum, totalSessionTokens)));
        }

        // 3. Оболочка (bash) и встроенные инструменты (кроме уже учтённых в секции «Скилл»).
        var skillToolNames = report.Skills.Count > 0
            ? new HashSet<string>(["load_skill", "save_skill", "search_skills"], StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var tool in report.Tools
            .Where(t => !string.Equals(t.Kind, "MCP", StringComparison.OrdinalIgnoreCase)
                        && t.Calls > 0
                        && !skillToolNames.Contains(t.Tool))
            .OrderByDescending(t => t.TurnInputTokens + t.TurnOutputTokens)
            .ThenByDescending(t => t.Calls))
        {
            var sum = tool.TurnInputTokens + tool.TurnOutputTokens;
            attributed += sum;
            var category = string.Equals(tool.Kind, "оболочка", StringComparison.OrdinalIgnoreCase)
                ? "Оболочка"
                : "Встроенный";
            rows.Add(new TokenBreakdownRow(
                Name: tool.Tool,
                Category: category,
                ServerOrAction: tool.Server,
                Calls: tool.Calls,
                InputTokens: tool.TurnInputTokens,
                OutputTokens: tool.TurnOutputTokens,
                TotalTokens: sum,
                ContextAddedTokens: tool.ContextAddedTokens,
                SharePercentText: FormatShare(sum, totalSessionTokens)));
        }

        // 4. Прямой диалог модели (ходы без вызовов инструментов/скиллов/MCP).
        var directInput = Math.Max(0, report.Totals.InputTokens - rows.Sum(r => r.InputTokens));
        var directOutput = Math.Max(0, report.Totals.OutputTokens - rows.Sum(r => r.OutputTokens));
        var directTotal = Math.Max(0, totalSessionTokens - attributed);
        if (directTotal > 0)
        {
            var directTurns = Math.Max(1, report.Turns.Count(t => t.Tools.Count == 0));
            rows.Add(new TokenBreakdownRow(
                Name: "Диалог без инструментов",
                Category: "Диалог",
                ServerOrAction: string.IsNullOrWhiteSpace(report.Model) ? "модель" : report.Model,
                Calls: directTurns,
                InputTokens: directInput,
                OutputTokens: directOutput,
                TotalTokens: directTotal,
                ContextAddedTokens: 0,
                SharePercentText: FormatShare(directTotal, totalSessionTokens)));
        }

        return rows;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        this.TokenStructurePieBitmap = null;
        this.BreakdownPieBitmap = null;
    }

    private void IndexAllSessions()
    {
        if (this.runtime is null)
        {
            return;
        }

        try
        {
            var store = new SessionDetailsStore(this.runtime.DetailsDatabasePath);
            var toolMap = this.runtime.BuildToolServerMap();
            var saved = 0;
            foreach (var (dir, next) in SessionDetails.ListSessions(this.runtime.SessionsRoot))
            {
                store.Save(SessionDetails.Analyze(dir, next, this.runtime.LogsDirectory, toolMap), DateTime.Now);
                saved++;
            }

            this.StatusMessage = $"✓ Проиндексировано сессий: {saved}.";
            this.LoadHistory();
        }
        catch (Exception ex)
        {
            this.StatusMessage = $"Ошибка индексации: {ex.Message}";
        }
    }

    private void LoadSelectedSessionReport()
    {
        this.SummaryMetrics.Clear();
        this.TokenBreakdownRows.Clear();
        this.SkillTokenRows.Clear();
        this.McpTokenRows.Clear();
        this.Turns.Clear();
        this.Tools.Clear();
        this.Skills.Clear();
        this.Commands.Clear();
        this.ToolCalls.Clear();
        this.Prompts.Clear();
        this.selectedReport = null;
        this.TokenStructurePieMermaid = string.Empty;
        this.BreakdownPieMermaid = string.Empty;
        this.TokenStructurePieBitmap = null;
        this.BreakdownPieBitmap = null;

        if (this.runtime is null || this.selectedSession is null)
        {
            this.ReportHeader = "Сессия не выбрана.";
            this.NotifyBreakdownFlags();
            return;
        }

        try
        {
            var store = new SessionDetailsStore(this.runtime.DetailsDatabasePath);
            SessionReport report;
            if (Directory.Exists(this.selectedSession.DirectoryPath))
            {
                report = SessionDetails.Analyze(
                    this.selectedSession.DirectoryPath,
                    this.selectedSession.NextSessionName,
                    this.runtime.LogsDirectory,
                    this.runtime.BuildToolServerMap());
                store.Save(report, DateTime.Now);
            }
            else
            {
                report = store.Get(this.selectedSession.Name)
                    ?? SessionDetails.Analyze(
                        this.selectedSession.DirectoryPath,
                        this.selectedSession.NextSessionName,
                        this.runtime.LogsDirectory,
                        this.runtime.BuildToolServerMap());
            }

            // Если это текущая активная сессия и журнал ещё не успел записать ходы, дополняем живой статистикой из runtime.
            if (report.Totals.Turns == 0 && this.selectedSession.IsCurrent && this.runtime.GetCurrentUsage() is { } liveUsage
                && (liveUsage.InputTokens > 0 || liveUsage.OutputTokens > 0 || liveUsage.ContextTokens > 0))
            {
                var updatedTotals = report.Totals with
                {
                    Turns = Math.Max(1, liveUsage.Turn),
                    InputTokens = liveUsage.InputTokens,
                    CachedTokens = liveUsage.CachedTokens,
                    OutputTokens = liveUsage.OutputTokens,
                    ContextTokens = liveUsage.ContextTokens,
                    ContextLimit = liveUsage.ContextWindow ?? this.runtime.CurrentSelection.ContextLimit ?? 0,
                    CostUsd = liveUsage.Cost,
                };
                report = report with
                {
                    Connection = string.IsNullOrEmpty(report.Connection) ? this.runtime.CurrentSelection.Name : report.Connection,
                    Provider = string.IsNullOrEmpty(report.Provider) ? this.runtime.CurrentSelection.Provider.Name : report.Provider,
                    Model = string.IsNullOrEmpty(report.Model) ? this.runtime.CurrentSelection.Connection.Model : report.Model,
                    Totals = updatedTotals,
                };
            }

            this.selectedReport = report;

            var endText = report.End is null
                ? "активна / не закрыта"
                : report.End.Value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            var modelText = report.Connection.Length == 0
                ? "модель не найдена в логах"
                : $"{report.Connection} ({report.Provider}) • {report.Model}";
            this.ReportHeader = $"Сессия {report.Name} • {report.Start:yyyy-MM-dd HH:mm:ss} — {endText} • {modelText}";

            var totalTokens = report.Totals.InputTokens + report.Totals.OutputTokens;
            var cached = Math.Clamp(report.Totals.CachedTokens, 0, Math.Max(0, report.Totals.InputTokens));
            var freshInput = Math.Max(0, report.Totals.InputTokens - cached);
            var cachePercent = report.Totals.InputTokens > 0
                ? string.Create(CultureInfo.InvariantCulture, $" ({cached * 100.0 / report.Totals.InputTokens:0.0}%)")
                : string.Empty;

            this.SummaryMetrics.Add(new MetricRow("Всего токенов", SessionDetails.Fmt(totalTokens)));
            this.SummaryMetrics.Add(new MetricRow("Вход (новые)", SessionDetails.Fmt(freshInput)));
            this.SummaryMetrics.Add(new MetricRow("Вход (из кэша)", $"{SessionDetails.Fmt(cached)}{cachePercent}"));
            this.SummaryMetrics.Add(new MetricRow("Вход всего", SessionDetails.Fmt(report.Totals.InputTokens)));
            this.SummaryMetrics.Add(new MetricRow("Выход всего", SessionDetails.Fmt(report.Totals.OutputTokens)));
            this.SummaryMetrics.Add(new MetricRow("Контекст последнего хода", $"{SessionDetails.Fmt(report.Totals.ContextTokens)} / {SessionDetails.Fmt(report.Totals.ContextLimit)}"));
            this.SummaryMetrics.Add(new MetricRow("Ходов", report.Totals.Turns.ToString(CultureInfo.InvariantCulture)));
            if (report.Totals.DurationMinutes is { } minutes)
            {
                this.SummaryMetrics.Add(new MetricRow("Длительность, мин", minutes.ToString("0.0", CultureInfo.InvariantCulture)));
            }

            this.SummaryMetrics.Add(new MetricRow("Скиллов", report.Skills.Sum(s => s.Count).ToString(CultureInfo.InvariantCulture)));
            this.SummaryMetrics.Add(new MetricRow("Вызовов MCP", report.Totals.McpCalls.ToString(CultureInfo.InvariantCulture)));
            this.SummaryMetrics.Add(new MetricRow("Команд bash", report.Totals.BashCalls.ToString(CultureInfo.InvariantCulture)));
            this.SummaryMetrics.Add(new MetricRow("Сообщений (Вы / AI)", $"{report.Totals.UserMessages} / {report.Totals.AssistantMessages}"));

            var breakdown = BuildTokenBreakdown(report);
            foreach (var row in breakdown)
            {
                this.TokenBreakdownRows.Add(row);
                if (row.Category == "Скилл")
                {
                    this.SkillTokenRows.Add(row);
                }
                else if (row.Category == "MCP")
                {
                    this.McpTokenRows.Add(row);
                }
            }

            this.TokenStructurePieMermaid = BuildTokenStructurePieMermaid(
                report.Totals.InputTokens,
                report.Totals.CachedTokens,
                report.Totals.OutputTokens);
            this.BreakdownPieMermaid = BuildBreakdownPieMermaid(breakdown);
            this.isDarkTheme = Application.Current?.ActualThemeVariant == ThemeVariant.Dark;
            this.RenderPieCharts();

            foreach (var turn in report.Turns)
            {
                this.Turns.Add(turn);
            }

            foreach (var tool in report.Tools)
            {
                this.Tools.Add(tool);
            }

            foreach (var skill in report.Skills)
            {
                this.Skills.Add(skill);
            }

            foreach (var cmd in report.Commands)
            {
                this.Commands.Add(cmd);
            }

            foreach (var call in report.ToolCalls)
            {
                this.ToolCalls.Add(call);
            }

            foreach (var prompt in report.Prompts)
            {
                this.Prompts.Add(prompt);
            }
        }
        catch (Exception ex)
        {
            this.ReportHeader = $"Не удалось разобрать сессию: {ex.Message}";
        }
        finally
        {
            this.NotifyBreakdownFlags();
        }
    }

    private void RenderPieCharts()
    {
        this.TokenStructurePieBitmap = RenderPieBitmap(this.tokenStructurePieMermaid, this.isDarkTheme);
        this.BreakdownPieBitmap = RenderPieBitmap(this.breakdownPieMermaid, this.isDarkTheme);
        this.PieChartEmptyHint = this.HasAnyPieChart
            ? string.Empty
            : "Для выбранной сессии пока нет данных по токенам (ходов ещё не было).";
    }

    private static Bitmap? RenderPieBitmap(string mermaidSource, bool isDark)
    {
        if (string.IsNullOrWhiteSpace(mermaidSource))
        {
            return null;
        }

        var result = DiagramRenderService.Render(mermaidSource, DiagramSourceKind.Mermaid, isDark);
        if (!result.Success || result.PngBytes is not { Length: > 0 } pngBytes)
        {
            return null;
        }

        using var stream = new MemoryStream(pngBytes, writable: false);
        return new Bitmap(stream);
    }

    private static string SanitizeMermaidLabel(string raw)
    {
        var cleaned = raw.Replace('"', '\'').Replace(':', ' ').Replace('\r', ' ').Replace('\n', ' ').Trim();
        return cleaned.Length <= 42 ? cleaned : cleaned[..41].TrimEnd() + "…";
    }

    private void NotifyBreakdownFlags()
    {
        this.OnPropertyChanged(nameof(this.HasSkillTokenRows));
        this.OnPropertyChanged(nameof(this.HasMcpTokenRows));
        this.OnPropertyChanged(nameof(this.HasTokenStructurePie));
        this.OnPropertyChanged(nameof(this.HasBreakdownPie));
        this.OnPropertyChanged(nameof(this.HasAnyPieChart));
    }

    private void LoadHistory() => this.LoadHistory(null);

    private void LoadHistory(Func<string, (DateTime CreatedAt, int Rank)>? order)
    {
        this.HistorySessions.Clear();
        this.HistoryTools.Clear();
        this.HistorySkills.Clear();
        if (this.runtime is null)
        {
            return;
        }

        DateTime? from = null;
        DateTime? to = null;
        if (!string.IsNullOrWhiteSpace(this.fromDateText))
        {
            if (!DateTime.TryParseExact(this.fromDateText.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedFrom))
            {
                this.StatusMessage = "Дата «С» должна быть в формате ГГГГ-ММ-ДД.";
                return;
            }

            from = parsedFrom;
        }

        if (!string.IsNullOrWhiteSpace(this.toDateText))
        {
            if (!DateTime.TryParseExact(this.toDateText.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedTo))
            {
                this.StatusMessage = "Дата «По» должна быть в формате ГГГГ-ММ-ДД.";
                return;
            }

            to = parsedTo.AddDays(1);
        }

        try
        {
            var store = new SessionDetailsStore(this.runtime.DetailsDatabasePath);
            order ??= this.GetSessionOrder();
            foreach (var row in store.History(from, to).OrderByDescending(s => order(s.Name)).ThenBy(s => s.Name, StringComparer.Ordinal))
            {
                this.HistorySessions.Add(row);
            }

            foreach (var tool in store.ToolTotals(from, to))
            {
                this.HistoryTools.Add(tool);
            }

            foreach (var skill in store.SkillTotals(from, to))
            {
                this.HistorySkills.Add(skill);
            }

            this.StatusMessage = $"Загружено записей истории: {this.HistorySessions.Count}.";
        }
        catch (Exception ex)
        {
            this.StatusMessage = $"Ошибка чтения истории: {ex.Message}";
        }
    }

    private void ResumeSelectedSession()
    {
        if (this.runtime is null || this.selectedSession is null)
        {
            return;
        }

        if (this.runtime.TryOpenExistingSession(this.selectedSession.DirectoryPath))
        {
            this.StatusMessage = $"✓ Продолжена сессия {this.selectedSession.Name}.";
            this.SessionResumed?.Invoke(this.selectedSession.Name);
            this.Refresh();
        }
    }

    private async Task ArchiveAllChatsAsync()
    {
        if (this.runtime is null)
        {
            return;
        }

        try
        {
            var archivedCount = this.ArchiveAllChatsHandler is not null
                ? await this.ArchiveAllChatsHandler()
                : await this.runtime.ArchiveAllChatSessionsAsync();
            this.StatusMessage = archivedCount > 0
                ? $"✓ В архив перенесено чатов: {archivedCount}."
                : "Активных чатов для архивации нет.";
            this.Refresh();
        }
        catch (Exception ex)
        {
            this.StatusMessage = $"Ошибка архивации чатов: {ex.Message}";
        }
    }
}
