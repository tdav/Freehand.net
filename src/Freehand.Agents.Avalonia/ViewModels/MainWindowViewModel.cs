using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Freehand.Agents.Avalonia.Models;
using Freehand.Agents.Avalonia.Services;
using Freehand.Agents.Host;
using Freehand.Tts.Audio;
using Freehand.Voice;
using Microsoft.Extensions.AI;

namespace Freehand.Agents.Avalonia.ViewModels;

/// <summary>Главный ViewModel приложения: Drawer Menu (<c>DrawerPage</c>), жизненный цикл <see cref="FreehandRuntime"/>, статус-бар и быстрый пикер моделей.</summary>
public sealed class MainWindowViewModel : ObservableObject, IAsyncDisposable
{
    private readonly FreehandStartupOptions startupOptions;
    private readonly string settingsBaseDirectory;
    private readonly Func<ModelSelection, IChatClient>? chatClientFactory;
    private readonly bool enableVoice;
    private readonly VoiceInputSession? voiceOverride;
    private readonly Action<Action> dispatch;
    private readonly CancellationTokenSource shutdownCts = new();

    private FreehandRuntime? runtime;
    private int isShuttingDown;
    private int disposed;
    private bool isArchivedSessionsExpanded;
    private readonly DrawerNavigationItem chatPage = new(DrawerSection.Chat, "Чат", string.Empty, Icons.NewSession);
    private DrawerSection lastSetting = DrawerSection.Environment;
    private DrawerNavigationItem selectedNavItem;
    private object currentSectionViewModel;
    private bool isDrawerOpen = true;
    private bool isHooksPanelOpen;
    private ThemeMode currentThemeMode = ThemeMode.System;
    private bool isInitializing = true;
    private string? initializationError;
    private bool isModelPickerOpen;
    private string modelPickerFilter = string.Empty;
    private ModelChoiceItem? selectedPickerModel;
    private string statusProviderModel = "Инициализация…";
    private string statusActivity = "Запуск…";
    private string statusContextText = "ctx 0";
    private double statusContextPercent;
    private bool isContextWarning;
    private bool isContextDanger;
    private string statusTokensText = "in 0 out 0";
    private string statusCostText = string.Empty;
    private string statusTurnText = string.Empty;
    private string statusMcpText = "MCP 0/0";
    private string statusSkillsText = "Skills 0";
    private string modeBadgeText = "Freehand";
    private string workingDirectoryShort = string.Empty;
    private string workingDirectoryFull = string.Empty;

    /// <summary>Создаёт главный ViewModel.</summary>
    public MainWindowViewModel(
        FreehandStartupOptions startupOptions,
        string settingsBaseDirectory,
        Func<ModelSelection, IChatClient>? chatClientFactory = null,
        bool enableVoice = true,
        Action<Action>? dispatchOverride = null,
        VoiceInputSession? voiceOverride = null,
        ISpeechOutput? speechOutput = null)
    {
        this.startupOptions = startupOptions;
        this.settingsBaseDirectory = settingsBaseDirectory;
        this.chatClientFactory = chatClientFactory;
        this.enableVoice = enableVoice;
        this.voiceOverride = voiceOverride;
        this.dispatch = dispatchOverride ?? (action => Dispatcher.UIThread.Post(action));

        this.Chat = new ChatViewModel(this.dispatch, speechOutput);
        this.Models = new ModelsViewModel();
        this.Sessions = new SessionsViewModel();
        this.Mcp = new McpViewModel();
        this.Skills = new SkillsViewModel();
        this.Agents = new AgentsViewModel();
        this.Voice = new VoiceViewModel(this.dispatch);
        this.Environment = new EnvironmentViewModel(this.dispatch);
        this.HooksPanel = new HooksPanelViewModel(this.dispatch);

        // Контурные иконки Swiss Geometric (Вариант 2) в координатной сетке 24×24.
        this.Theme = new ThemeSettingsViewModel(this.SetThemeMode);
        this.NavigationItems =
        [
            new(DrawerSection.Environment, "Режим и промпт", "Поведение агента и инструкции для текущего проекта", Icons.Environment),
            new(DrawerSection.Models, "Модели", "Модель для чата и исполнителей", Icons.Models),
            new(DrawerSection.Memory, "Память", "Общие инструкции и память проекта в MEMORY.md", Icons.Memory),
            new(DrawerSection.Cache, "Кэширование", "Данные в памяти текущего процесса", Icons.Cache),
            new(DrawerSection.Mcp, "MCP", "Подключения к серверам инструментов", Icons.Mcp),
            new(DrawerSection.Skills, "Скиллы", "Инструкции и навыки для задач проекта", Icons.Skills),
            new(DrawerSection.Agents, "Агенты", "Свои агенты и граф их совместной работы", Icons.Agents),
            new(DrawerSection.Sandbox, "Песочница", "Изолированное выполнение кода в Hyperlight", Icons.Sandbox),
            new(DrawerSection.Logs, "Хуки и логи", "События, ошибки и служебные пути", Icons.Logs),
            new(DrawerSection.Sessions, "Сессии", "История чатов и статистика использования", Icons.Sessions),
            new(DrawerSection.Voice, "Голос", "Диктовка и озвучка сообщений", Icons.Voice),
            new(DrawerSection.Theme, "Тема", "Оформление Freehand · Swiss Editorial", Icons.Theme),
        ];
        this.selectedNavItem = this.chatPage;
        this.selectedNavItem.IsSelected = true;
        this.currentSectionViewModel = this.Chat;

        this.ToggleDrawerCommand = new RelayCommand(() => this.IsDrawerOpen = !this.IsDrawerOpen);
        this.ToggleHooksPanelCommand = new RelayCommand(() =>
        {
            if (this.IsSettingsOpen)
            {
                this.SelectSection(DrawerSection.Logs);
            }
            else
            {
                this.IsHooksPanelOpen = !this.IsHooksPanelOpen;
            }
        });
        this.ToggleSettingsCommand = new RelayCommand(() => this.SelectSection(
            this.IsSettingsOpen ? DrawerSection.Chat : this.lastSetting));
        this.ToggleThemeCommand = new RelayCommand(this.CycleThemeMode);
        this.SetThemeModeCommand = new RelayCommand<ThemeMode>(this.SetThemeMode);
        this.SelectSectionCommand = new RelayCommand<DrawerNavigationItem>(this.SelectNavItem);
        this.SelectChatSessionCommand = new AsyncRelayCommand<ChatSessionNavItem?>(
            this.SelectChatSessionAsync,
            item => item is not null && !this.Chat.IsBusy && this.runtime is not null);
        this.ArchiveChatSessionCommand = new AsyncRelayCommand<ChatSessionNavItem?>(
            this.ArchiveChatSessionAsync,
            item => item is not null && !this.Chat.IsBusy && this.runtime is not null);
        this.RestoreArchivedChatSessionCommand = new AsyncRelayCommand<ChatSessionNavItem?>(
            this.RestoreArchivedChatSessionAsync,
            item => item is not null && !this.Chat.IsBusy && this.runtime is not null);
        this.ShowSessionTokenDetailsCommand = new RelayCommand<ChatSessionNavItem?>(
            this.ShowSessionTokenDetails,
            item => item is not null && this.runtime is not null);
        this.ArchiveAllChatsCommand = new AsyncRelayCommand(
            this.ArchiveAllChatsAsync,
            () => !this.Chat.IsBusy && this.runtime is not null && this.ChatSessions.Count > 0);
        this.ToggleArchivedSessionsCommand = new RelayCommand(
            () => this.IsArchivedSessionsExpanded = !this.IsArchivedSessionsExpanded);
        this.OpenWorkingDirectoryInExplorerCommand = new RelayCommand(
            () =>
            {
                if (!string.IsNullOrWhiteSpace(this.WorkingDirectoryFull))
                {
                    LocalFilePathService.OpenInExplorer(this.WorkingDirectoryFull);
                }
            },
            () => !string.IsNullOrWhiteSpace(this.WorkingDirectoryFull));
        this.CopyWorkingDirectoryCommand = new AsyncRelayCommand(
            async () =>
            {
                if (!string.IsNullOrWhiteSpace(this.WorkingDirectoryFull) && this.CopyTextHandler is not null)
                {
                    await this.CopyTextHandler(this.WorkingDirectoryFull);
                }
                else if (!string.IsNullOrWhiteSpace(this.WorkingDirectoryFull)
                         && LocalFilePathService.CopyToClipboardOverride is { } testOverride)
                {
                    testOverride(this.WorkingDirectoryFull);
                }
            },
            () => !string.IsNullOrWhiteSpace(this.WorkingDirectoryFull));
        this.ChangeWorkingDirectoryCommand = new AsyncRelayCommand(
            this.ChangeWorkingDirectoryAsync,
            () => !this.Chat.IsBusy && this.runtime is not null);
        this.NewSessionCommand = new AsyncRelayCommand(this.StartNewSessionAsync, () => !this.Chat.IsBusy && this.runtime is not null);
        this.OpenModelPickerCommand = new RelayCommand(this.OpenModelPicker, () => this.runtime is not null);
        this.CloseModelPickerCommand = new RelayCommand(() => this.IsModelPickerOpen = false);
        this.ConfirmModelPickerCommand = new RelayCommand<ModelChoiceItem?>(this.ConfirmModelPicker);
        this.RetryInitializeCommand = new AsyncRelayCommand(() => this.InitializeAsync());

        this.Chat.ArchiveAllHandler = this.ArchiveAllChatsCoreAsync;
        this.Sessions.ArchiveAllChatsHandler = this.ArchiveAllChatsCoreAsync;
        this.Chat.ActivityChanged += activity => this.dispatch(() => this.UpdateStatusBar(activity));
        this.Chat.RuntimeStateChanged += () => this.dispatch(this.RefreshAllViews);
        this.Chat.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ChatViewModel.IsBusy))
            {
                this.dispatch(() =>
                {
                    this.NewSessionCommand.NotifyCanExecuteChanged();
                    this.ChangeWorkingDirectoryCommand.NotifyCanExecuteChanged();
                    this.SelectChatSessionCommand.NotifyCanExecuteChanged();
                    this.ArchiveChatSessionCommand.NotifyCanExecuteChanged();
                    this.RestoreArchivedChatSessionCommand.NotifyCanExecuteChanged();
                    this.ArchiveAllChatsCommand.NotifyCanExecuteChanged();
                    this.Skills.CanOpenBuilder = !this.Chat.IsBusy;
                    this.Skills.OpenBuilderCommand.NotifyCanExecuteChanged();
                    this.Sessions.CanOpenTasks = !this.Chat.IsBusy;
                    this.Sessions.OpenTasksCommand.NotifyCanExecuteChanged();
                });
            }
        };
        this.Chat.ModelPickerRequested += () => this.dispatch(this.OpenModelPicker);
        this.Chat.ExitRequested += () => this.ExitRequested?.Invoke();

        this.Models.ModelSwitched += (title, message) =>
        {
            this.Chat.AppendSystemNotice(title, message);
            this.RefreshAllViews();
        };

        this.Sessions.SessionResumed += sessionName =>
        {
            var tracked = this.runtime?.EnsureCurrentSessionTracked();
            if (tracked is not null)
            {
                var transcript = FreehandRuntime.ReadSessionTranscript(tracked.DirectoryPath);
                this.Chat.LoadSessionTranscript(tracked, transcript);
            }
            else
            {
                this.Chat.AppendSystemNotice("Сессия продолжена", $"Открыта сессия {sessionName}.");
            }

            this.Environment.SyncFromRuntime();
            this.RefreshAllViews();
            this.SelectSection(DrawerSection.Chat);
        };

        this.Mcp.McpChanged += this.RefreshAllViews;

        this.Skills.SkillRunRequested += (name, task) =>
        {
            this.SelectSection(DrawerSection.Chat);
            _ = this.Chat.RunSkillAsync(name, task);
        };
        this.Skills.SkillsChanged += this.RefreshAllViews;
        this.Chat.UnsavedDesignHandler = this.Agents.UnsavedBeforeRun;
        this.Agents.GraphRunRequested += (graph, agents, task) =>
        {
            this.SelectSection(DrawerSection.Chat);
            _ = this.Chat.RunGraphAsync(graph, agents, task);
        };
        this.Skills.OpenBuilderHandler = () =>
        {
            this.SelectSection(DrawerSection.Chat);
            return this.Chat.RunWorkflowAsync("/skill-builder");
        };
        this.Sessions.OpenTasksHandler = () =>
        {
            this.SelectSection(DrawerSection.Chat);
            return this.Chat.RunWorkflowAsync("/tasks");
        };

        this.Voice.VoiceChanged += this.RefreshAllViews;
        this.Environment.ReconfigureHandler = this.ReconfigureAsync;
    }

    /// <summary>Асинхронный диалог доверия к MCP-серверам проекта, подключаемый из <c>MainWindow</c>.</summary>
    public Func<McpTrustPrompt, Task<bool>>? AskMcpTrustHandler { get; set; }

    /// <summary>Диалог выбора рабочей папки проекта, подключаемый из <c>MainWindow</c>.</summary>
    public Func<Task<string?>>? PickFolderHandler { get; set; }

    /// <summary>Обработчик копирования текста в буфер обмена, подключаемый из <c>MainWindow</c>.</summary>
    public Func<string, Task>? CopyTextHandler { get; set; }

    /// <summary>Вызывается при запросе выхода из приложения (<c>/exit</c>).</summary>
    public event Action? ExitRequested;

    /// <summary>ViewModel раздела «Чат».</summary>
    public ChatViewModel Chat { get; }

    /// <summary>ViewModel раздела «Модели».</summary>
    public ModelsViewModel Models { get; }

    /// <summary>ViewModel раздела «Сессии».</summary>
    public SessionsViewModel Sessions { get; }

    /// <summary>ViewModel раздела «MCP».</summary>
    public McpViewModel Mcp { get; }

    /// <summary>ViewModel раздела «Скиллы».</summary>
    public SkillsViewModel Skills { get; }

    /// <summary>Дизайнер агентов.</summary>
    public AgentsViewModel Agents { get; }

    /// <summary>ViewModel раздела «Голос».</summary>
    public VoiceViewModel Voice { get; }

    /// <summary>ViewModel раздела «Среда и память».</summary>
    public EnvironmentViewModel Environment { get; }

    /// <summary>ViewModel правой боковой панели хуков AGENT-HOOKS-0.1 с детализацией.</summary>
    public HooksPanelViewModel HooksPanel { get; }

    /// <summary>Пункты бокового Drawer Menu.</summary>
    public ObservableCollection<DrawerNavigationItem> NavigationItems { get; }

    /// <summary>История сессий на боковой панели.</summary>
    public ObservableCollection<ChatSessionNavItem> ChatSessions { get; } = [];

    /// <summary>Архивные сессии чата (скрыты из активного списка, доступны для просмотра и восстановления).</summary>
    public ObservableCollection<ChatSessionNavItem> ArchivedChatSessions { get; } = [];

    /// <summary>Есть ли архивные сессии чата.</summary>
    public bool HasArchivedChatSessions => this.ArchivedChatSessions.Count > 0;

    /// <summary>Развёрнут ли список архивных чатов в Drawer Menu.</summary>
    public bool IsArchivedSessionsExpanded
    {
        get => this.isArchivedSessionsExpanded;
        set => this.SetProperty(ref this.isArchivedSessionsExpanded, value);
    }

    /// <summary>Заголовок раскрывающегося блока архивных чатов в Drawer Menu.</summary>
    public string ArchivedSessionsHeaderText => $"Архив ({this.ArchivedChatSessions.Count})";

    /// <summary>Элементы быстрого оверлей-пикера моделей (<c>Ctrl+P</c> / <c>Ctrl+M</c>).</summary>
    public ObservableCollection<ModelChoiceItem> PickerModels { get; } = [];

    /// <summary>Активный runtime (доступен после инициализации).</summary>
    public FreehandRuntime? Runtime => this.runtime;

    /// <summary>Текущий выбранный пункт Drawer Menu.</summary>
    public DrawerNavigationItem SelectedNavItem
    {
        get => this.selectedNavItem;
        set
        {
            if (value is not null)
            {
                this.SelectNavItem(value);
            }
        }
    }

    /// <summary>ViewModel текущего активного раздела.</summary>
    public object CurrentSectionViewModel
    {
        get => this.currentSectionViewModel;
        private set => this.SetProperty(ref this.currentSectionViewModel, value);
    }

    /// <summary>Заголовок активного раздела в верхней панели.</summary>
    public string ActiveSectionTitle => this.IsSettingsOpen ? "Настройки" : this.selectedNavItem.Title;

    public bool IsSettingsOpen => this.selectedNavItem.Section != DrawerSection.Chat;

    public bool IsHooksPanelVisible => this.IsHooksPanelOpen && !this.IsSettingsOpen;

    public IRelayCommand ToggleSettingsCommand { get; }

    public ThemeSettingsViewModel Theme { get; }

    /// <summary>Открыто ли боковое меню DrawerPage.</summary>
    public bool IsDrawerOpen
    {
        get => this.isDrawerOpen;
        set => this.SetProperty(ref this.isDrawerOpen, value);
    }

    /// <summary>Открыта ли правая панель хуков AGENT-HOOKS-0.1.</summary>
    public bool IsHooksPanelOpen
    {
        get => this.isHooksPanelOpen;
        set
        {
            if (this.SetProperty(ref this.isHooksPanelOpen, value))
            {
                this.OnPropertyChanged(nameof(this.IsHooksPanelVisible));
            }
        }
    }

    /// <summary>Текущий режим темы Swiss Editorial (Светлая, Тёмная или Как в системе).</summary>
    public ThemeMode CurrentThemeMode
    {
        get => this.currentThemeMode;
        private set
        {
            if (this.SetProperty(ref this.currentThemeMode, value))
            {
                this.OnPropertyChanged(nameof(this.IsDarkTheme));
                this.OnPropertyChanged(nameof(this.ThemeButtonLabel));
            }
        }
    }

    /// <summary>Включена ли тёмная палитра Swiss Editorial.</summary>
    public bool IsDarkTheme => this.currentThemeMode == ThemeMode.Dark;

    /// <summary>Подпись кнопки переключения темы в Drawer.</summary>
    public string ThemeButtonLabel => $"Тема: {SwissBlueThemeService.FormatModeName(this.currentThemeMode)}";

    /// <summary>Идёт ли стартовая инициализация подсистем.</summary>
    public bool IsInitializing
    {
        get => this.isInitializing;
        private set => this.SetProperty(ref this.isInitializing, value);
    }

    /// <summary>Текст ошибки инициализации (если не удалось запустить runtime).</summary>
    public string? InitializationError
    {
        get => this.initializationError;
        private set
        {
            if (this.SetProperty(ref this.initializationError, value))
            {
                this.OnPropertyChanged(nameof(this.HasInitializationError));
            }
        }
    }

    /// <summary>Есть ли ошибка инициализации.</summary>
    public bool HasInitializationError => !string.IsNullOrWhiteSpace(this.initializationError);

    /// <summary>Открыт ли быстрый оверлей-пикер моделей.</summary>
    public bool IsModelPickerOpen
    {
        get => this.isModelPickerOpen;
        set => this.SetProperty(ref this.isModelPickerOpen, value);
    }

    /// <summary>Строка фильтра быстрого пикера моделей.</summary>
    public string ModelPickerFilter
    {
        get => this.modelPickerFilter;
        set
        {
            if (this.SetProperty(ref this.modelPickerFilter, value))
            {
                this.RefreshPickerModels();
            }
        }
    }

    /// <summary>Выделенная строка в быстром пикере моделей.</summary>
    public ModelChoiceItem? SelectedPickerModel
    {
        get => this.selectedPickerModel;
        set => this.SetProperty(ref this.selectedPickerModel, value);
    }

    /// <summary>Провайдер и модель в статус-баре и шапке.</summary>
    public string StatusProviderModel
    {
        get => this.statusProviderModel;
        private set => this.SetProperty(ref this.statusProviderModel, value);
    }

    /// <summary>Текущая активность в статус-баре.</summary>
    public string StatusActivity
    {
        get => this.statusActivity;
        private set => this.SetProperty(ref this.statusActivity, value);
    }

    /// <summary>Текст заполнения контекста в статус-баре.</summary>
    public string StatusContextText
    {
        get => this.statusContextText;
        private set => this.SetProperty(ref this.statusContextText, value);
    }

    /// <summary>Процент заполнения окна контекста (0..100).</summary>
    public double StatusContextPercent
    {
        get => this.statusContextPercent;
        private set => this.SetProperty(ref this.statusContextPercent, value);
    }

    /// <summary>Контекст заполнен на 60..84%.</summary>
    public bool IsContextWarning
    {
        get => this.isContextWarning;
        private set => this.SetProperty(ref this.isContextWarning, value);
    }

    /// <summary>Контекст заполнен на 85%+.</summary>
    public bool IsContextDanger
    {
        get => this.isContextDanger;
        private set => this.SetProperty(ref this.isContextDanger, value);
    }

    /// <summary>Сводка токенов in/cache/out.</summary>
    public string StatusTokensText
    {
        get => this.statusTokensText;
        private set => this.SetProperty(ref this.statusTokensText, value);
    }

    /// <summary>Сводка стоимости.</summary>
    public string StatusCostText
    {
        get => this.statusCostText;
        private set => this.SetProperty(ref this.statusCostText, value);
    }

    /// <summary>Номер текущего хода.</summary>
    public string StatusTurnText
    {
        get => this.statusTurnText;
        private set => this.SetProperty(ref this.statusTurnText, value);
    }

    /// <summary>Счётчик MCP-серверов в статус-баре.</summary>
    public string StatusMcpText
    {
        get => this.statusMcpText;
        private set => this.SetProperty(ref this.statusMcpText, value);
    }

    /// <summary>Счётчик скиллов в статус-баре.</summary>
    public string StatusSkillsText
    {
        get => this.statusSkillsText;
        private set => this.SetProperty(ref this.statusSkillsText, value);
    }

    /// <summary>Бейдж режима в заголовке Drawer.</summary>
    public string ModeBadgeText
    {
        get => this.modeBadgeText;
        private set => this.SetProperty(ref this.modeBadgeText, value);
    }

    /// <summary>Короткий путь текущего проекта (1 уровень у корня диска, 2 последних сегмента для глубоких путей).</summary>
    public string WorkingDirectoryShort
    {
        get => this.workingDirectoryShort;
        private set => this.SetProperty(ref this.workingDirectoryShort, value);
    }

    /// <summary>Полный путь текущего рабочего каталога проекта (для подсказки на кнопке в шапке).</summary>
    public string WorkingDirectoryFull
    {
        get => this.workingDirectoryFull;
        private set
        {
            if (this.SetProperty(ref this.workingDirectoryFull, value))
            {
                this.OpenWorkingDirectoryInExplorerCommand.NotifyCanExecuteChanged();
                this.CopyWorkingDirectoryCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>Свернуть/развернуть Drawer Menu.</summary>
    public IRelayCommand ToggleDrawerCommand { get; }

    /// <summary>Показать или скрыть правую панель хуков.</summary>
    public IRelayCommand ToggleHooksPanelCommand { get; }

    /// <summary>Циклически переключить режим темы (Как в системе → Светлая → Тёмная).</summary>
    public IRelayCommand ToggleThemeCommand { get; }

    /// <summary>Явно установить режим темы Swiss Editorial.</summary>
    public IRelayCommand<ThemeMode> SetThemeModeCommand { get; }

    /// <summary>Выбрать раздел Drawer Menu.</summary>
    public IRelayCommand<DrawerNavigationItem> SelectSectionCommand { get; }

    /// <summary>Переключиться на дочернюю сессию чата из Drawer Menu.</summary>
    public IAsyncRelayCommand<ChatSessionNavItem?> SelectChatSessionCommand { get; }

    /// <summary>Архивировать выбранную сессию чата (ПКМ → «Архивировать»).</summary>
    public IAsyncRelayCommand<ChatSessionNavItem?> ArchiveChatSessionCommand { get; }

    /// <summary>Восстановить архивный чат из Drawer Menu и открыть его (ПКМ → «Восстановить»).</summary>
    public IAsyncRelayCommand<ChatSessionNavItem?> RestoreArchivedChatSessionCommand { get; }

    /// <summary>Открыть детализацию токенов и круговую диаграмму для указанной сессии (ПКМ → «Детализация токенов»).</summary>
    public IRelayCommand<ChatSessionNavItem?> ShowSessionTokenDetailsCommand { get; }

    /// <summary>Архивировать все активные чаты.</summary>
    public IAsyncRelayCommand ArchiveAllChatsCommand { get; }

    /// <summary>Свернуть или развернуть список архивных чатов в Drawer Menu.</summary>
    public IRelayCommand ToggleArchivedSessionsCommand { get; }

    /// <summary>Открыть текущую рабочую папку проекта в проводнике Windows.</summary>
    public IRelayCommand OpenWorkingDirectoryInExplorerCommand { get; }

    /// <summary>Скопировать путь текущей рабочей папки проекта в буфер обмена.</summary>
    public IAsyncRelayCommand CopyWorkingDirectoryCommand { get; }

    /// <summary>Выбрать рабочую папку проекта для текущей сессии из верхней панели.</summary>
    public IAsyncRelayCommand ChangeWorkingDirectoryCommand { get; }

    /// <summary>Создать новую сессию.</summary>
    public IAsyncRelayCommand NewSessionCommand { get; }

    /// <summary>Открыть быстрый оверлей-пикер моделей.</summary>
    public IRelayCommand OpenModelPickerCommand { get; }

    /// <summary>Закрыть быстрый оверлей-пикер моделей.</summary>
    public IRelayCommand CloseModelPickerCommand { get; }

    /// <summary>Применить выбранную модель из быстрого пикера.</summary>
    public IRelayCommand<ModelChoiceItem?> ConfirmModelPickerCommand { get; }

    /// <summary>Повторить инициализацию при ошибке.</summary>
    public IAsyncRelayCommand RetryInitializeCommand { get; }

    /// <summary>Запускает асинхронную инициализацию <see cref="FreehandRuntime"/> и подключает все разделы.</summary>
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref this.isShuttingDown) != 0)
        {
            return;
        }

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, this.shutdownCts.Token);
        this.IsInitializing = true;
        this.InitializationError = null;
        this.StatusActivity = "Загрузка агента…";
        try
        {
            var nextRuntime = await this.CreateRuntimeInBackgroundAsync(
                this.startupOptions, this.voiceOverride, linkedCts.Token);

            if (Volatile.Read(ref this.isShuttingDown) != 0 || linkedCts.IsCancellationRequested)
            {
                await nextRuntime.DisposeAsync().ConfigureAwait(false);
                return;
            }

            await this.AttachRuntimeAsync(nextRuntime);
            this.IsInitializing = false;

            if (!string.IsNullOrWhiteSpace(this.startupOptions.InitialPrompt))
            {
                var initial = this.startupOptions.InitialPrompt;
                this.startupOptions.InitialPrompt = null;
                await this.Chat.SubmitPromptAsync(initial);
            }
        }
        catch (OperationCanceledException) when (this.shutdownCts.IsCancellationRequested)
        {
            // Приложение закрывается во время инициализации — тихо прерываем запуск.
        }
        catch (Exception ex)
        {
            var report = FreehandLogging.RecordStandaloneError(ex, "Initialize", "freehand-desktop");
            this.InitializationError = ex.Message
                + (ex.InnerException is { } inner ? $" ({inner.Message})" : string.Empty)
                + (string.IsNullOrWhiteSpace(report.ErrorLogPath)
                    ? string.Empty
                    : $"\nПодробный отчёт [{report.ErrorId}] записан в: {report.ErrorLogPath}");
            this.StatusActivity = "Ошибка запуска";
        }
        finally
        {
            this.IsInitializing = false;
        }
    }

    /// <summary>Переключает активный раздел Drawer Menu по типу.</summary>
    public void SelectSection(DrawerSection section)
    {
        var item = section == DrawerSection.Chat ? this.chatPage : this.NavigationItems.FirstOrDefault(i => i.Section == section);
        if (item is not null)
        {
            this.SelectNavItem(item);
        }
    }

    /// <summary>Синхронно освобождает ресурсы при закрытии окна без блокировки UI-потока Avalonia.</summary>
    public void ShutdownSynchronously()
    {
        Interlocked.Exchange(ref this.isShuttingDown, 1);
        try
        {
            this.shutdownCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        try
        {
            this.Chat.PrepareForShutdown();
        }
        catch
        {
            // Ошибки отмены UI-состояния не должны мешать выходу.
        }

        try
        {
            // Выполняем асинхронное освобождение в ThreadPool с ограниченным таймаутом,
            // чтобы избежать deadlock с Avalonia SynchronizationContext и зависания на внешних процессах.
            Task.Run(() => this.DisposeAsync().AsTask()).Wait(TimeSpan.FromSeconds(3));
        }
        catch
        {
            // Ошибки закрытия при завершении процесса не должны ронять выход.
        }
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        Interlocked.Exchange(ref this.isShuttingDown, 1);
        if (Interlocked.Exchange(ref this.disposed, 1) != 0)
        {
            return;
        }

        try
        {
            this.shutdownCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        this.Chat.PrepareForShutdown();
        this.Skills.Dispose();

        var currentRuntime = Interlocked.Exchange(ref this.runtime, null);
        if (currentRuntime is not null)
        {
            await currentRuntime.DisposeAsync().ConfigureAwait(false);
        }

        this.shutdownCts.Dispose();
    }

    // До первого await хост читает конфигурацию, создаёт клиентов и открывает файлы.
    // Коллекции и команды привязываем в AttachRuntimeAsync после возврата в UI.
    private Task<FreehandRuntime> CreateRuntimeInBackgroundAsync(
        FreehandStartupOptions options, VoiceInputSession? voice, CancellationToken cancellationToken) =>
        Task.Run(() => FreehandRuntime.CreateAsync(
            options,
            this.settingsBaseDirectory,
            this.AskMcpTrustHandler,
            this.Environment.AppendHookEvent,
            this.chatClientFactory,
            enableVoice: this.enableVoice,
            voiceOverride: voice,
            onHookRecord: this.HooksPanel.AppendRecord,
            cancellationToken: cancellationToken), cancellationToken);

    private async Task AttachRuntimeAsync(FreehandRuntime nextRuntime)
    {
        if (this.runtime is not null)
        {
            await this.runtime.DisposeAsync();
        }

        this.Theme.Load(nextRuntime.HomeDirectory);
        this.runtime = nextRuntime;
        this.Chat.AttachRuntime(nextRuntime);
        this.Models.AttachRuntime(nextRuntime);
        this.Sessions.AttachRuntime(nextRuntime, refresh: this.SelectedNavItem.Section == DrawerSection.Sessions);
        this.Mcp.AttachRuntime(nextRuntime);
        this.Skills.AttachRuntime(nextRuntime);
        this.Agents.AttachRuntime(nextRuntime);
        this.Voice.AttachRuntime(nextRuntime);
        if (this.SelectedNavItem.Section == DrawerSection.Voice)
        {
            this.Voice.Refresh();
        }

        this.Environment.AttachRuntime(nextRuntime);

        this.NewSessionCommand.NotifyCanExecuteChanged();
        this.OpenModelPickerCommand.NotifyCanExecuteChanged();
        this.ChangeWorkingDirectoryCommand.NotifyCanExecuteChanged();
        this.SelectChatSessionCommand.NotifyCanExecuteChanged();
        this.ArchiveChatSessionCommand.NotifyCanExecuteChanged();
        this.RestoreArchivedChatSessionCommand.NotifyCanExecuteChanged();
        this.ShowSessionTokenDetailsCommand.NotifyCanExecuteChanged();
        this.ArchiveAllChatsCommand.NotifyCanExecuteChanged();
        this.RefreshShell();
    }

    /// <summary>Переключает рабочую папку проекта для текущей активной сессии и обновляет UI.</summary>
    public async Task SwitchWorkingDirectoryAsync(string directory, CancellationToken cancellationToken = default)
    {
        if (this.runtime is null || this.Chat.IsBusy || string.IsNullOrWhiteSpace(directory))
        {
            return;
        }

        try
        {
            this.Chat.StopSpeech();
            await this.runtime.SwitchWorkingDirectoryAsync(directory, cancellationToken);
            this.Chat.RestoreWorkflow();
            this.Environment.SyncFromRuntime();
            this.RefreshAllViews();
            this.Chat.AppendSystemNotice(
                "Рабочая папка проекта изменена",
                $"Папка {this.runtime.WorkingDirectory} привязана к сессии {this.runtime.CurrentSessionName}.");
        }
        catch (Exception ex)
        {
            var report = this.runtime.RecordError(ex, "SwitchWorkingDirectory");
            this.Chat.AppendSystemNotice("Ошибка смены папки", $"{ex.Message} [{report.ErrorId}]", isError: true);
        }
    }

    private async Task ChangeWorkingDirectoryAsync()
    {
        if (this.runtime is null || this.Chat.IsBusy || this.PickFolderHandler is null)
        {
            return;
        }

        var selected = await this.PickFolderHandler();
        if (!string.IsNullOrWhiteSpace(selected))
        {
            await this.SwitchWorkingDirectoryAsync(selected);
        }
    }

    private async Task SelectChatSessionAsync(ChatSessionNavItem? item)
    {
        if (item is null || this.runtime is null || this.Chat.IsBusy)
        {
            return;
        }

        this.SelectSection(DrawerSection.Chat);
        if (string.Equals(item.SessionId, this.runtime.CurrentSessionName, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            var transcript = await this.runtime.SwitchToChatSessionAsync(item.Record);
            this.Chat.LoadSessionTranscript(item.Record, transcript);
            this.Environment.SyncFromRuntime();
            this.RefreshAllViews();
        }
        catch (Exception ex)
        {
            var report = this.runtime.RecordError(ex, "SelectChatSession");
            this.Chat.AppendSystemNotice("Ошибка переключения сессии", $"{ex.Message} [{report.ErrorId}]", isError: true);
        }
    }

    private Task ArchiveAllChatsAsync() => this.ArchiveAllChatsCoreAsync();

    private async Task<int> ArchiveAllChatsCoreAsync()
    {
        if (this.runtime is null || this.Chat.IsBusy)
        {
            return 0;
        }

        try
        {
            var archivedCount = await this.runtime.ArchiveAllChatSessionsAsync();
            this.Chat.OnAllChatsArchived(archivedCount, this.runtime);
            this.Environment.SyncFromRuntime();
            this.RefreshAllViews();
            this.Sessions.Refresh();
            return archivedCount;
        }
        catch (Exception ex)
        {
            var report = this.runtime.RecordError(ex, "ArchiveAllChats");
            this.Chat.AppendSystemNotice("Ошибка архивации чатов", $"{ex.Message} [{report.ErrorId}]", isError: true);
            return 0;
        }
    }

    private async Task ArchiveChatSessionAsync(ChatSessionNavItem? item)
    {
        if (item is null || this.runtime is null || this.Chat.IsBusy)
        {
            return;
        }

        try
        {
            var wasActive = string.Equals(item.SessionId, this.runtime.CurrentSessionName, StringComparison.OrdinalIgnoreCase);
            var archived = await this.runtime.ArchiveChatSessionAsync(item.Record);
            if (!archived)
            {
                return;
            }

            if (wasActive)
            {
                this.Chat.OnAllChatsArchived(1, this.runtime);
                this.Environment.SyncFromRuntime();
            }

            this.RefreshAllViews();
            this.Sessions.Refresh();
        }
        catch (Exception ex)
        {
            var report = this.runtime.RecordError(ex, "ArchiveChatSession");
            this.Chat.AppendSystemNotice("Ошибка архивации чата", $"{ex.Message} [{report.ErrorId}]", isError: true);
        }
    }

    private void ShowSessionTokenDetails(ChatSessionNavItem? item)
    {
        if (item is null || this.runtime is null)
        {
            return;
        }

        this.SelectSection(DrawerSection.Sessions);
        this.Sessions.OpenTokenDetailsForSession(item.SessionId, item.DirectoryPath);
    }

    private async Task RestoreArchivedChatSessionAsync(ChatSessionNavItem? item)
    {
        if (item is null || this.runtime is null || this.Chat.IsBusy)
        {
            return;
        }

        this.SelectSection(DrawerSection.Chat);
        try
        {
            var transcript = await this.runtime.UnarchiveChatSessionAsync(item.Record);
            this.Chat.LoadSessionTranscript(item.Record with { ArchivedAt = null }, transcript);
            this.Environment.SyncFromRuntime();
            this.RefreshAllViews();
        }
        catch (Exception ex)
        {
            var report = this.runtime.RecordError(ex, "RestoreArchivedChatSession");
            this.Chat.AppendSystemNotice("Ошибка восстановления чата", $"{ex.Message} [{report.ErrorId}]", isError: true);
        }
    }

    private async Task ReconfigureAsync(EnvironmentReconfigureRequest request)
    {
        var nextOptions = new FreehandStartupOptions
        {
            Provider = this.runtime?.CurrentSelection.Name ?? this.startupOptions.Provider,
            Model = this.runtime?.CurrentSelection.Connection.Model ?? this.startupOptions.Model,
            BaseUrl = this.startupOptions.BaseUrl,
            WorkingDirectory = request.WorkingDirectory,
            SessionFile = this.startupOptions.SessionFile,
            TimeoutSeconds = this.startupOptions.TimeoutSeconds,
            ContextWindow = this.startupOptions.ContextWindow,
            Thinking = this.runtime?.CurrentReasoning?.Effort?.ToString()?.ToLowerInvariant() ?? this.startupOptions.Thinking,
            NoMcp = this.startupOptions.NoMcp,
            TrustProjectMcp = this.startupOptions.TrustProjectMcp,
            NoMemory = !request.MemoryEnabled,
            UseHarness = request.UseHarness,
            WorkflowEnabled = request.WorkflowEnabled,
            OverrideAgentSettings = true,
            UseHyperlight = request.UseHyperlight,
            HyperlightBackend = request.HyperlightBackend,
            HyperlightModule = request.HyperlightModulePath,
            UseMcpSkills = this.startupOptions.UseMcpSkills,
            AutoApprove = request.AutoApproveTools,
            NoHooks = !request.HooksEnabled,
        };

        var nextRuntime = await this.CreateRuntimeInBackgroundAsync(nextOptions, null, this.shutdownCts.Token);
        if (Volatile.Read(ref this.isShuttingDown) != 0)
        {
            await nextRuntime.DisposeAsync().ConfigureAwait(false);
            return;
        }

        await this.AttachRuntimeAsync(nextRuntime);
    }

    private void SelectNavItem(DrawerNavigationItem? item)
    {
        if (item is null)
        {
            return;
        }

        foreach (var nav in this.NavigationItems)
        {
            nav.IsSelected = ReferenceEquals(nav, item);
        }

        if (item.Section != DrawerSection.Chat)
        {
            this.lastSetting = item.Section;
        }

        this.chatPage.IsSelected = item.Section == DrawerSection.Chat;
        this.Chat.SetChatVisible(this.chatPage.IsSelected);
        this.selectedNavItem = item;
        this.OnPropertyChanged(nameof(this.SelectedNavItem));
        this.OnPropertyChanged(nameof(this.ActiveSectionTitle));
        this.OnPropertyChanged(nameof(this.IsSettingsOpen));
        this.OnPropertyChanged(nameof(this.IsHooksPanelVisible));

        this.CurrentSectionViewModel = item.Section switch
        {
            DrawerSection.Chat => this.Chat,
            DrawerSection.Models => this.Models,
            DrawerSection.Sessions => this.Sessions,
            DrawerSection.Mcp => this.Mcp,
            DrawerSection.Skills => this.Skills,
            DrawerSection.Agents => this.Agents,
            DrawerSection.Voice => this.Voice,
            DrawerSection.Theme => this.Theme,
            DrawerSection.Environment or DrawerSection.Memory or DrawerSection.Cache
                or DrawerSection.Sandbox or DrawerSection.Logs => this.Environment,
            _ => this.Chat,
        };

        // Актуализируем данные при переходе в соответствующий раздел.
        switch (item.Section)
        {
            case DrawerSection.Models: this.Models.Refresh(); break;
            case DrawerSection.Sessions: this.Sessions.Refresh(); break;
            case DrawerSection.Mcp: this.Mcp.Refresh(); break;
            case DrawerSection.Skills: this.Skills.Refresh(); break;
            case DrawerSection.Agents: this.Agents.Refresh(); break;
            case DrawerSection.Voice: this.Voice.Refresh(); break;
        }
    }

    /// <summary>Применяет выбранный режим темы Swiss Editorial.</summary>
    public void SetThemeMode(ThemeMode mode)
    {
        this.CurrentThemeMode = mode;
        this.Theme.UpdateSelection(mode);
        SwissBlueThemeService.SetThemeMode(Application.Current, mode);
    }

    private void CycleThemeMode()
    {
        var next = this.currentThemeMode switch
        {
            ThemeMode.System => ThemeMode.Light,
            ThemeMode.Light => ThemeMode.Dark,
            _ => ThemeMode.System,
        };
        this.SetThemeMode(next);
    }

    private async Task StartNewSessionAsync()
    {
        this.SelectSection(DrawerSection.Chat);
        await this.Chat.ResetSessionAsync();
    }

    private void OpenModelPicker()
    {
        if (this.runtime is null)
        {
            return;
        }

        this.ModelPickerFilter = string.Empty;
        this.RefreshPickerModels();
        this.IsModelPickerOpen = true;
    }

    private void RefreshPickerModels()
    {
        this.PickerModels.Clear();
        if (this.runtime is null)
        {
            return;
        }

        var current = this.runtime.CurrentSelection;
        var query = this.modelPickerFilter.Trim();
        foreach (var choice in this.runtime.Settings.ListAvailableModels())
        {
            if (query.Length > 0
                && !choice.ProviderName.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !choice.ModelId.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !choice.ModelDisplayName.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var isCurrent = choice.ProviderName.Equals(current.Name, StringComparison.OrdinalIgnoreCase)
                && choice.ModelId == current.Connection.Model;
            this.PickerModels.Add(new ModelChoiceItem(
                choice,
                isCurrent,
                choice.ContextLimit is { } ctx ? $"ctx {StatusBar.FormatTokens(ctx)}" : "ctx —",
                choice.OutputLimit is { } outLim ? $"out {StatusBar.FormatTokens(outLim)}" : "out —",
                choice.HasCredentials ? "Готово" : "Нет ключа"));
        }

        this.SelectedPickerModel = this.PickerModels.FirstOrDefault(m => m.IsCurrent) ?? this.PickerModels.FirstOrDefault();
    }

    private void ConfirmModelPicker(ModelChoiceItem? explicitItem)
    {
        var item = explicitItem ?? this.SelectedPickerModel;
        this.IsModelPickerOpen = false;
        if (item is not null)
        {
            this.Models.SelectModelCommand.Execute(item);
        }
    }

    private void RefreshAllViews()
    {
        if (this.runtime is null)
        {
            return;
        }

        this.Models.Refresh();
        this.Mcp.Refresh();
        this.Skills.Refresh();
        this.Agents.Refresh();
        this.RefreshShell();
    }

    private void RefreshShell()
    {
        if (this.runtime is null)
        {
            return;
        }

        this.UpdateStatusBar(this.Chat.IsBusy ? this.StatusActivity : this.Chat.ReadyStatus);

        var mode = this.runtime.IsHarnessMode ? "Harness" : this.runtime.Settings.Workflow.Enabled ? "9 этапов" : "Обычный режим";
        if (this.runtime.Settings.Hyperlight.Enabled)
        {
            mode += $" + {this.runtime.Settings.Hyperlight.Backend}";
        }

        this.ModeBadgeText = mode;
        this.WorkingDirectoryFull = this.runtime.WorkingDirectory;
        this.WorkingDirectoryShort = FreehandRuntime.FormatShortProjectPath(this.runtime.WorkingDirectory);

        this.RefreshChatSessions();

        // Обновляем бейджи в Drawer Menu.
        this.SetNavBadge(DrawerSection.Mcp, this.runtime.Mcp.Statuses.Count > 0 ? $"{this.runtime.Mcp.ConnectedCount}/{this.runtime.Mcp.Statuses.Count}" : null);
        this.SetNavBadge(DrawerSection.Skills, this.runtime.Skills.Skills.Count > 0 ? this.runtime.Skills.Skills.Count.ToString(CultureInfo.InvariantCulture) : null);
        this.SetNavBadge(DrawerSection.Voice, this.Chat.IsRecordingVoice ? "REC" : null);
    }

    private void RefreshChatSessions()
    {
        var records = this.runtime?.ChatSessions.ListAll(includeArchived: true) ?? [];
        this.SyncChatSessions(this.ChatSessions, records.Where(r => !r.IsArchived), this.runtime?.CurrentSessionName);
        this.SyncChatSessions(this.ArchivedChatSessions, records.Where(r => r.IsArchived), activeId: null);

        this.OnPropertyChanged(nameof(this.HasArchivedChatSessions));
        this.OnPropertyChanged(nameof(this.ArchivedSessionsHeaderText));
        this.ArchiveAllChatsCommand.NotifyCanExecuteChanged();
    }

    private void SyncChatSessions(
        ObservableCollection<ChatSessionNavItem> items,
        IEnumerable<ChatSessionRecord> records,
        string? activeId)
    {
        // При переключении чата меняются только свойства строк. Сброс коллекции
        // пересоздал бы кнопки и потерял позицию прокрутки и фокус.
        var ids = records.Select(r => r.SessionId).ToHashSet(StringComparer.Ordinal);
        for (var i = items.Count - 1; i >= 0; i--)
        {
            if (!ids.Contains(items[i].SessionId))
            {
                items.RemoveAt(i);
            }
        }

        var index = 0;
        foreach (var record in records)
        {
            var isActive = string.Equals(record.SessionId, activeId, StringComparison.OrdinalIgnoreCase);
            if (index < items.Count && items[index].SessionId == record.SessionId)
            {
                items[index++].Refresh(record, isActive);
                continue;
            }

            // Порядок уже существующих записей постоянен, так как created_at не меняется.
            ChatSessionNavItem? navItem = null;
            navItem = new ChatSessionNavItem(
                record,
                isActive,
                showTokenDetailsCommand: new RelayCommand(() => this.ShowSessionTokenDetails(navItem)),
                archiveCommand: record.IsArchived ? null : new RelayCommand(() => _ = this.ArchiveChatSessionAsync(navItem)),
                restoreCommand: record.IsArchived ? new RelayCommand(() => _ = this.RestoreArchivedChatSessionAsync(navItem)) : null);
            items.Insert(index++, navItem);
        }
    }

    private void SetNavBadge(DrawerSection section, string? badge)
    {
        var item = this.NavigationItems.FirstOrDefault(i => i.Section == section);
        if (item is not null)
        {
            item.BadgeText = badge;
        }
    }

    private void UpdateStatusBar(string activity)
    {
        this.StatusActivity = activity;
        if (this.runtime is null)
        {
            return;
        }

        var state = this.runtime.BuildStatusBarState(activity);
        this.StatusProviderModel = $"{state.ProviderName}/{state.ModelId}";

        var usage = state.Usage;
        var contextTokens = usage?.ContextTokens ?? 0;
        var contextWindow = usage?.ContextWindow ?? state.FallbackContextWindow;
        if (contextWindow is > 0)
        {
            var ratio = contextTokens * 100.0 / contextWindow.Value;
            this.StatusContextPercent = Math.Clamp(ratio, 0, 100);
            this.StatusContextText = $"ctx {StatusBar.FormatTokens(contextTokens)}/{StatusBar.FormatTokens(contextWindow.Value)} ({Math.Min(999, (int)Math.Round(ratio))}%)";
            this.IsContextDanger = ratio >= 85;
            this.IsContextWarning = ratio >= 60 && ratio < 85;
        }
        else
        {
            this.StatusContextPercent = 0;
            this.StatusContextText = $"ctx {StatusBar.FormatTokens(contextTokens)}";
            this.IsContextDanger = false;
            this.IsContextWarning = false;
        }

        if (usage is not null)
        {
            this.StatusTokensText = usage.CachedTokens > 0
                ? $"in {StatusBar.FormatTokens(usage.InputTokens)} (cache {StatusBar.FormatTokens(usage.CachedTokens)}) out {StatusBar.FormatTokens(usage.OutputTokens)}"
                : $"in {StatusBar.FormatTokens(usage.InputTokens)} out {StatusBar.FormatTokens(usage.OutputTokens)}";
            this.StatusCostText = usage.Cost is { } cost ? $"${cost.ToString("0.00", CultureInfo.InvariantCulture)}" : string.Empty;
            this.StatusTurnText = usage.Turn > 0 ? $"ход {usage.Turn}" : string.Empty;
        }
        else
        {
            this.StatusTokensText = "in 0 out 0";
            this.StatusCostText = string.Empty;
            this.StatusTurnText = string.Empty;
        }

        this.StatusMcpText = $"MCP {state.McpConnectedCount}/{state.McpTotalCount}";
        this.StatusSkillsText = $"Skills {state.SkillCount}";
        this.SetNavBadge(DrawerSection.Voice, this.Chat.IsRecordingVoice ? "REC" : null);
    }
}
