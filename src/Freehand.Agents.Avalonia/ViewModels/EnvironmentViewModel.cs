using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Freehand.Agents.Avalonia.Services;
using Freehand.Agents.Host;

namespace Freehand.Agents.Avalonia.ViewModels;

/// <summary>Параметры перезапуска агента из настроек.</summary>
public sealed record EnvironmentReconfigureRequest(
    string WorkingDirectory,
    bool UseHarness,
    bool UseHyperlight,
    string HyperlightBackend,
    string? HyperlightModulePath,
    bool HooksEnabled,
    bool AutoApproveTools,
    bool MemoryEnabled,
    bool WorkflowEnabled);

/// <summary>Параметры проекта и агентов, память, кэш, песочница и хуки.</summary>
public sealed class EnvironmentViewModel : ObservableObject
{
    private readonly Action<Action> dispatch;
    private FreehandRuntime? runtime;
    private string workingDirectory = string.Empty;
    private string homeDirectory = string.Empty;
    private string sessionName = string.Empty;
    private string logsDirectory = string.Empty;
    private string errorLogFilePath = string.Empty;
    private string detailsDbPath = string.Empty;
    private bool useHarness;
    private bool workflowEnabled;
    private string projectPrompt = string.Empty;
    private string savedPrompt = string.Empty;
    private EnvironmentReconfigureRequest? savedSettings;
    private bool useHyperlight;
    private string hyperlightBackend = "python";
    private string hyperlightModulePath = string.Empty;
    private bool hooksEnabled = true;
    private bool hooksEnforce;
    private bool autoApproveTools;
    private bool memoryEnabled = true;
    private string globalMemoryPath = string.Empty;
    private string projectMemoryPath = string.Empty;
    private string globalMemoryText = string.Empty;
    private string projectMemoryText = string.Empty;
    private string cacheStatus = "IMemoryCache активен (0 ключей)";
    private string kvCommandInput = "list";
    private string kvOutput = string.Empty;
    private string statusMessage = string.Empty;
    private bool isApplying;

    /// <summary>Создаёт ViewModel среды и памяти.</summary>
    public EnvironmentViewModel(Action<Action>? dispatchOverride = null)
    {
        this.dispatch = dispatchOverride ?? (action => Dispatcher.UIThread.Post(action));
        this.HyperlightBackends = ["python", "js", "wasm"];
        this.BrowseFolderCommand = new AsyncRelayCommand(this.BrowseFolderAsync);
        this.ApplyAndRestartCommand = new AsyncRelayCommand(this.ApplyAndRestartAsync, () => !this.IsApplying && this.HasChanges);
        this.CancelChangesCommand = new RelayCommand(this.CancelChanges, () => !this.IsApplying && this.HasChanges);
        this.ReloadMemoryCommand = new RelayCommand(this.LoadMemoryFiles);
        this.SaveGlobalMemoryCommand = new RelayCommand(this.SaveGlobalMemory);
        this.SaveProjectMemoryCommand = new RelayCommand(this.SaveProjectMemory);
        this.RunKvCommand = new AsyncRelayCommand(this.RunKvAsync, () => this.runtime is not null);
        this.ClearHooksCommand = new RelayCommand(() => this.HookEvents.Clear());
        this.OpenLogsFolderCommand = new RelayCommand(
            () =>
            {
                if (!string.IsNullOrWhiteSpace(this.LogsDirectory))
                {
                    LocalFilePathService.OpenInExplorer(this.LogsDirectory);
                }
            },
            () => !string.IsNullOrWhiteSpace(this.LogsDirectory));
        this.CopyLastErrorCommand = new AsyncRelayCommand(this.CopyLastErrorAsync, () => this.runtime is not null);
    }

    /// <summary>Диалог выбора рабочей папки, предоставляемый окном Avalonia.</summary>
    public Func<Task<string?>>? PickFolderHandler { get; set; }

    /// <summary>Обработчик копирования текста в буфер обмена, предоставляемый окном Avalonia.</summary>
    public Func<string, Task>? CopyTextHandler { get; set; }

    /// <summary>Обработчик пересоздания runtime с новыми параметрами среды.</summary>
    public Func<EnvironmentReconfigureRequest, Task>? ReconfigureHandler { get; set; }

    /// <summary>Поддерживаемые бэкенды Hyperlight.</summary>
    public IReadOnlyList<string> HyperlightBackends { get; }

    /// <summary>Живой журнал событий хуков AGENT-HOOKS-0.1.</summary>
    public ObservableCollection<string> HookEvents { get; } = [];

    /// <summary>Рабочий каталог проекта.</summary>
    public string WorkingDirectory
    {
        get => this.workingDirectory;
        set
        {
            if (this.SetProperty(ref this.workingDirectory, value))
            {
                this.LoadProjectPrompt();
            }
        }
    }

    /// <summary>Домашний каталог Freehand (<c>FREEHAND_HOME</c>).</summary>
    public string HomeDirectory
    {
        get => this.homeDirectory;
        private set => this.SetProperty(ref this.homeDirectory, value);
    }

    /// <summary>Имя активной сессии.</summary>
    public string SessionName
    {
        get => this.sessionName;
        private set => this.SetProperty(ref this.sessionName, value);
    }

    /// <summary>Каталог журналов Serilog.</summary>
    public string LogsDirectory
    {
        get => this.logsDirectory;
        private set
        {
            if (this.SetProperty(ref this.logsDirectory, value))
            {
                this.OpenLogsFolderCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>Путь к сегодняшнему файлу детализированных ошибок Serilog (<c>errors-YYYYMMDD.log</c>).</summary>
    public string ErrorLogFilePath
    {
        get => this.errorLogFilePath;
        private set => this.SetProperty(ref this.errorLogFilePath, value);
    }

    /// <summary>Путь к SQLite-базе детализаций.</summary>
    public string DetailsDbPath
    {
        get => this.detailsDbPath;
        private set => this.SetProperty(ref this.detailsDbPath, value);
    }

    /// <summary>Режим <c>Microsoft.Agents.AI.Harness</c>.</summary>
    public bool UseHarness
    {
        get => this.useHarness;
        set => this.SetProperty(ref this.useHarness, value);
    }

    /// <summary>Проходить девять этапов с подтверждением пользователя.</summary>
    public bool WorkflowEnabled
    {
        get => this.workflowEnabled;
        set => this.SetProperty(ref this.workflowEnabled, value);
    }

    /// <summary>Инструкции пользователя для новых задач данного проекта.</summary>
    public string ProjectPrompt
    {
        get => this.projectPrompt;
        set => this.SetProperty(ref this.projectPrompt, value ?? string.Empty);
    }

    /// <summary>Отличия формы от настроек активного агента и сохранённого текста проекта.</summary>
    public bool HasChanges => this.savedSettings is not null &&
        (this.ProjectPrompt != this.savedPrompt || this.RequiresRestart);

    public string ApplyButtonText => this.RequiresRestart ? "Применить и перезапустить" : "Применить";

    private bool RequiresRestart => this.savedSettings is not null && this.Snapshot() != this.savedSettings;

    /// <summary>Песочница Hyperlight (<c>execute_code</c>).</summary>
    public bool UseHyperlight
    {
        get => this.useHyperlight;
        set => this.SetProperty(ref this.useHyperlight, value);
    }

    /// <summary>Бэкенд Hyperlight.</summary>
    public string HyperlightBackend
    {
        get => this.hyperlightBackend;
        set => this.SetProperty(ref this.hyperlightBackend, value);
    }

    /// <summary>Путь к <c>.wasm</c>/<c>.aot</c> модулю для Hyperlight.</summary>
    public string HyperlightModulePath
    {
        get => this.hyperlightModulePath;
        set => this.SetProperty(ref this.hyperlightModulePath, value);
    }

    /// <summary>Включены ли хуки AGENT-HOOKS-0.1.</summary>
    public bool HooksEnabled
    {
        get => this.hooksEnabled;
        set => this.SetProperty(ref this.hooksEnabled, value);
    }

    /// <summary>Применяются ли вердикты хуков (<c>Freehand:Hooks:Enforce</c>).</summary>
    public bool HooksEnforce
    {
        get => this.hooksEnforce;
        private set => this.SetProperty(ref this.hooksEnforce, value);
    }

    /// <summary>Автоодобрение инструментов в режиме Harness.</summary>
    public bool AutoApproveTools
    {
        get => this.autoApproveTools;
        set => this.SetProperty(ref this.autoApproveTools, value);
    }

    /// <summary>Включена ли двухуровневая память <c>MEMORY.md</c>.</summary>
    public bool MemoryEnabled
    {
        get => this.memoryEnabled;
        set => this.SetProperty(ref this.memoryEnabled, value);
    }

    /// <summary>Путь к глобальному <c>MEMORY.md</c>.</summary>
    public string GlobalMemoryPath
    {
        get => this.globalMemoryPath;
        private set => this.SetProperty(ref this.globalMemoryPath, value);
    }

    /// <summary>Путь к проектному <c>MEMORY.md</c>.</summary>
    public string ProjectMemoryPath
    {
        get => this.projectMemoryPath;
        private set => this.SetProperty(ref this.projectMemoryPath, value);
    }

    /// <summary>Содержимое глобального <c>MEMORY.md</c>.</summary>
    public string GlobalMemoryText
    {
        get => this.globalMemoryText;
        set => this.SetProperty(ref this.globalMemoryText, value);
    }

    /// <summary>Содержимое проектного <c>MEMORY.md</c>.</summary>
    public string ProjectMemoryText
    {
        get => this.projectMemoryText;
        set => this.SetProperty(ref this.projectMemoryText, value);
    }

    /// <summary>Статус локального кэша <c>IMemoryCache</c>.</summary>
    public string CacheStatus
    {
        get => this.cacheStatus;
        private set => this.SetProperty(ref this.cacheStatus, value);
    }

    /// <summary>Аргументы команды <c>kv</c> (например, <c>list</c>, <c>get mykey</c>, <c>set k v</c>).</summary>
    public string KvCommandInput
    {
        get => this.kvCommandInput;
        set => this.SetProperty(ref this.kvCommandInput, value);
    }

    /// <summary>Вывод последней команды <c>kv</c>.</summary>
    public string KvOutput
    {
        get => this.kvOutput;
        private set => this.SetProperty(ref this.kvOutput, value);
    }

    /// <summary>Статусное сообщение раздела.</summary>
    public string StatusMessage
    {
        get => this.statusMessage;
        private set => this.SetProperty(ref this.statusMessage, value);
    }

    /// <summary>Идёт ли перезапуск runtime с новыми настройками.</summary>
    public bool IsApplying
    {
        get => this.isApplying;
        private set
        {
            if (this.SetProperty(ref this.isApplying, value))
            {
                this.ApplyAndRestartCommand.NotifyCanExecuteChanged();
                this.CancelChangesCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>Выбрать папку проекта через диалог ОС.</summary>
    public IAsyncRelayCommand BrowseFolderCommand { get; }

    /// <summary>Применить изменения и перезапустить агента.</summary>
    public IAsyncRelayCommand ApplyAndRestartCommand { get; }

    /// <summary>Отменить правки режима работы и промпта, ещё не применённые к проекту.</summary>
    public IRelayCommand CancelChangesCommand { get; }

    /// <summary>Перечитать файлы <c>MEMORY.md</c> с диска.</summary>
    public IRelayCommand ReloadMemoryCommand { get; }

    /// <summary>Сохранить глобальный <c>MEMORY.md</c>.</summary>
    public IRelayCommand SaveGlobalMemoryCommand { get; }

    /// <summary>Сохранить проектный <c>MEMORY.md</c>.</summary>
    public IRelayCommand SaveProjectMemoryCommand { get; }

    /// <summary>Выполнить команду локального кэша <c>IMemoryCache</c>.</summary>
    public IAsyncRelayCommand RunKvCommand { get; }

    /// <summary>Очистить ленту событий хуков.</summary>
    public IRelayCommand ClearHooksCommand { get; }

    /// <summary>Открыть каталог журналов Serilog в проводнике.</summary>
    public IRelayCommand OpenLogsFolderCommand { get; }

    /// <summary>Скопировать последний детализированный отчёт об ошибке в буфер обмена.</summary>
    public IAsyncRelayCommand CopyLastErrorCommand { get; }

    /// <summary>Привязывает runtime и заполняет поля среды.</summary>
    public void AttachRuntime(FreehandRuntime nextRuntime)
    {
        this.StatusMessage = string.Empty;
        this.runtime = nextRuntime;
        this.HomeDirectory = nextRuntime.HomeDirectory;
        this.SetProperty(ref this.workingDirectory, nextRuntime.WorkingDirectory, nameof(this.WorkingDirectory));
        this.SessionName = nextRuntime.CurrentSessionName;
        this.LogsDirectory = nextRuntime.LogsDirectory;
        this.ErrorLogFilePath = nextRuntime.ErrorLogFilePath;
        this.DetailsDbPath = nextRuntime.DetailsDatabasePath;
        this.UseHarness = nextRuntime.Settings.Harness.Enabled;
        this.WorkflowEnabled = nextRuntime.Settings.Workflow.Enabled;
        this.UseHyperlight = nextRuntime.Settings.Hyperlight.Enabled;
        this.HyperlightBackend = nextRuntime.Settings.Hyperlight.Backend;
        this.HyperlightModulePath = nextRuntime.Settings.Hyperlight.ModulePath ?? string.Empty;
        this.HooksEnabled = nextRuntime.Settings.Hooks.Enabled;
        this.HooksEnforce = nextRuntime.Settings.Hooks.Enforce;
        this.AutoApproveTools = nextRuntime.Settings.Harness.AutoApproveAllTools;
        this.MemoryEnabled = nextRuntime.Settings.Memory.Enabled;
        this.savedSettings = this.Snapshot();
        this.LoadProjectPrompt();
        this.GlobalMemoryPath = nextRuntime.Settings.Memory.GlobalPath ?? string.Empty;
        this.ProjectMemoryPath = nextRuntime.Settings.Memory.ProjectPath ?? string.Empty;

        this.CacheStatus = $"IMemoryCache активен (в памяти процесса • ключей: {nextRuntime.MemoryCache.Count})";

        this.RunKvCommand.NotifyCanExecuteChanged();
        this.CopyLastErrorCommand.NotifyCanExecuteChanged();
        this.LoadMemoryFiles();
    }

    /// <summary>Синхронизирует рабочую папку, сессию и файлы памяти с текущим состоянием runtime без сброса журнала хуков.</summary>
    public void SyncFromRuntime()
    {
        if (this.runtime is null)
        {
            return;
        }

        if (this.savedSettings is { } saved && saved.WorkingDirectory != this.runtime.WorkingDirectory)
        {
            this.savedSettings = saved with { WorkingDirectory = this.runtime.WorkingDirectory };
            this.WorkingDirectory = this.runtime.WorkingDirectory;
            this.NotifyChanges();
        }
        this.SessionName = this.runtime.CurrentSessionName;
        this.GlobalMemoryPath = this.runtime.Settings.Memory.GlobalPath ?? string.Empty;
        this.ProjectMemoryPath = this.runtime.Settings.Memory.ProjectPath ?? string.Empty;
        this.CacheStatus = $"IMemoryCache активен (в памяти процесса • ключей: {this.runtime.MemoryCache.Count})";
        this.LoadMemoryFiles();
    }

    /// <summary>Добавляет строку сработавшего хука в журнал раздела.</summary>
    public void AppendHookEvent(string line)
    {
        this.dispatch(() =>
        {
            this.HookEvents.Add(line);
            while (this.HookEvents.Count > 300)
            {
                this.HookEvents.RemoveAt(0);
            }
        });
    }

    private async Task BrowseFolderAsync()
    {
        if (this.PickFolderHandler is null)
        {
            return;
        }

        var selected = await this.PickFolderHandler();
        if (!string.IsNullOrWhiteSpace(selected))
        {
            this.WorkingDirectory = selected;
        }
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(WorkingDirectory) or nameof(ProjectPrompt) or nameof(UseHarness)
            or nameof(WorkflowEnabled) or nameof(UseHyperlight) or nameof(HyperlightBackend)
            or nameof(HyperlightModulePath) or nameof(HooksEnabled) or nameof(AutoApproveTools)
            or nameof(MemoryEnabled))
        {
            this.NotifyChanges();
        }
    }

    private void NotifyChanges()
    {
        this.OnPropertyChanged(nameof(this.HasChanges));
        this.OnPropertyChanged(nameof(this.ApplyButtonText));
        this.ApplyAndRestartCommand.NotifyCanExecuteChanged();
        this.CancelChangesCommand.NotifyCanExecuteChanged();
    }

    private EnvironmentReconfigureRequest Snapshot() => new(
        this.WorkingDirectory,
        this.UseHarness,
        this.UseHyperlight,
        this.HyperlightBackend,
        string.IsNullOrWhiteSpace(this.HyperlightModulePath) ? null : this.HyperlightModulePath.Trim(),
        this.HooksEnabled,
        this.AutoApproveTools,
        this.MemoryEnabled,
        this.WorkflowEnabled);

    private void LoadProjectPrompt()
    {
        this.savedPrompt = string.Empty;
        if (this.runtime is not null && Directory.Exists(this.WorkingDirectory))
        {
            try
            {
                this.savedPrompt = ProjectPromptStore.Load(this.HomeDirectory, this.WorkingDirectory);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                this.StatusMessage = $"Не удалось прочитать промпт проекта. {ex.Message}";
            }
        }

        this.ProjectPrompt = this.savedPrompt;
        this.NotifyChanges();
    }

    private void CancelChanges()
    {
        if (this.savedSettings is not { } saved || this.IsApplying) return;
        this.WorkingDirectory = saved.WorkingDirectory;
        this.UseHarness = saved.UseHarness;
        this.WorkflowEnabled = saved.WorkflowEnabled;
        this.UseHyperlight = saved.UseHyperlight;
        this.HyperlightBackend = saved.HyperlightBackend;
        this.HyperlightModulePath = saved.HyperlightModulePath ?? string.Empty;
        this.HooksEnabled = saved.HooksEnabled;
        this.AutoApproveTools = saved.AutoApproveTools;
        this.MemoryEnabled = saved.MemoryEnabled;
        this.ProjectPrompt = this.savedPrompt;
        this.StatusMessage = "Изменения отменены.";
    }

    private async Task ApplyAndRestartAsync()
    {
        if (this.runtime is null || this.IsApplying || !this.HasChanges)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(this.WorkingDirectory) || !Directory.Exists(this.WorkingDirectory))
        {
            this.StatusMessage = $"Каталог не существует: {this.WorkingDirectory}";
            return;
        }

        var restart = this.RequiresRestart;
        var prompt = this.ProjectPrompt;
        var savePrompt = prompt != this.savedPrompt;
        this.IsApplying = true;
        this.StatusMessage = restart ? "Перезапуск агента с новыми параметрами…" : "Сохранение промпта…";
        try
        {
            var project = Path.GetFullPath(this.WorkingDirectory);
            if (restart)
            {
                if (this.ReconfigureHandler is null)
                {
                    this.StatusMessage = "Перезапуск агента недоступен.";
                    return;
                }

                await this.ReconfigureHandler(this.Snapshot() with { WorkingDirectory = project });
            }

            if (savePrompt)
            {
                // Перезапуск повторно вызывает AttachRuntime и заполняет редактор с диска.
                this.ProjectPrompt = prompt;
                ProjectPromptStore.Save(this.HomeDirectory, project, prompt);
                this.savedPrompt = string.IsNullOrWhiteSpace(prompt) ? string.Empty : prompt;
                this.ProjectPrompt = this.savedPrompt;
                this.NotifyChanges();
            }

            this.StatusMessage = restart ? "Параметры применены, агент перезапущен." : "Промпт сохранён для новых задач.";
        }
        catch (Exception ex)
        {
            var report = this.runtime?.RecordError(ex, "ApplyAndRestart")
                ?? FreehandLogging.RecordStandaloneError(ex, "ApplyAndRestart", "freehand-desktop");
            this.StatusMessage = $"Не удалось применить настройки. {ex.Message} [{report.ErrorId}]";
        }
        finally
        {
            this.IsApplying = false;
        }
    }

    private void LoadMemoryFiles()
    {
        this.GlobalMemoryText = ReadFileSafe(this.GlobalMemoryPath);
        this.ProjectMemoryText = ReadFileSafe(this.ProjectMemoryPath);
    }

    private void SaveGlobalMemory() => this.SaveMemoryFile(this.GlobalMemoryPath, this.GlobalMemoryText, "глобальная память");

    private void SaveProjectMemory() => this.SaveMemoryFile(this.ProjectMemoryPath, this.ProjectMemoryText, "память проекта");

    private void SaveMemoryFile(string path, string content, string label)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            this.StatusMessage = $"Путь для «{label}» не задан.";
            return;
        }

        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(path, content);
            this.StatusMessage = $"✓ Сохранено ({label}): {path}";
        }
        catch (Exception ex)
        {
            var report = this.runtime?.RecordError(ex, "SaveMemoryFile", new Dictionary<string, string?> { ["Path"] = path });
            this.StatusMessage = $"Ошибка записи {path}: {ex.Message}" + (report is not null ? $" [{report.ErrorId}]" : string.Empty);
        }
    }

    private async Task CopyLastErrorAsync()
    {
        if (this.runtime is null)
        {
            return;
        }

        var latest = this.runtime.LastErrorReport;
        if (latest is null)
        {
            this.StatusMessage = $"Ошибок в текущей сессии не было. Файл журнала: {this.runtime.ErrorLogFilePath}";
            return;
        }

        if (this.CopyTextHandler is not null)
        {
            await this.CopyTextHandler(latest.FormattedText);
        }
        else if (LocalFilePathService.CopyToClipboardOverride is { } testOverride)
        {
            testOverride(latest.FormattedText);
        }

        this.StatusMessage = $"✓ Отчёт об ошибке [{latest.ErrorId}] скопирован в буфер обмена.";
    }

    private async Task RunKvAsync()
    {
        if (this.runtime is null)
        {
            return;
        }

        var parts = this.KvCommandInput.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            parts = ["--help"];
        }

        var (exitCode, stdout, stderr) = await this.runtime.RunKvCommandAsync(parts);
        this.KvOutput = $"[exit {exitCode}]\n{stdout}{(string.IsNullOrWhiteSpace(stderr) ? string.Empty : "\n" + stderr)}".Trim();
        this.CacheStatus = $"IMemoryCache активен (в памяти процесса • ключей: {this.runtime.MemoryCache.Count})";
    }

    private static string ReadFileSafe(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return string.Empty;
        }

        try
        {
            return File.ReadAllText(path);
        }
        catch
        {
            return string.Empty;
        }
    }
}
