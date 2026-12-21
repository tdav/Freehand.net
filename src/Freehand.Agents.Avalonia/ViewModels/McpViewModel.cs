using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Freehand.Agents.Host;

namespace Freehand.Agents.Avalonia.ViewModels;

/// <summary>Карточка статуса и настроек одного MCP-сервера.</summary>
public sealed record McpServerViewItem(
    string Name,
    string Transport,
    bool Connected,
    bool Enabled,
    string StatusBadge,
    string SourceBadge,
    string? SourcePath,
    string EndpointPreview,
    int ToolCount,
    string ToolsPreview,
    string? Error,
    bool IsEditable,
    McpConfigScope? Scope,
    McpServerSettings? Settings)
{
    /// <summary>Подпись кнопки переключения активности.</summary>
    public string ToggleLabel => this.Enabled ? "Отключить" : "Включить";
}

/// <summary>ViewModel раздела «MCP-серверы»: статусы, инструменты, добавление/редактирование/удаление кастомных серверов и переподключение.</summary>
public sealed class McpViewModel : ObservableObject
{
    private FreehandRuntime? runtime;
    private bool isReloading;
    private string summaryText = "MCP не загружены.";
    private string statusMessage = string.Empty;

    private bool isEditorOpen;
    private bool isEditingExisting;
    private bool isJsonImportMode;
    private string? originalServerName;
    private McpConfigScope? originalServerScope;
    private string editorName = string.Empty;
    private int editorScopeIndex;
    private int editorTransportIndex;
    private string editorCommand = string.Empty;
    private string editorArgsText = string.Empty;
    private string editorWorkingDirectory = string.Empty;
    private string editorEnvText = string.Empty;
    private string editorUrl = string.Empty;
    private string editorHeadersText = string.Empty;
    private string editorTimeoutText = "30";
    private bool editorEnabled = true;
    private string editorJsonText = string.Empty;
    private string editorError = string.Empty;

    /// <summary>Создаёт ViewModel MCP-серверов.</summary>
    public McpViewModel()
    {
        this.ReloadCommand = new AsyncRelayCommand(this.ReloadAsync, () => !this.IsReloading && this.runtime is not null);
        this.RefreshCommand = new RelayCommand(this.Refresh);
        this.OpenAddEditorCommand = new RelayCommand(() => this.OpenAddEditor(jsonMode: false), () => !this.IsReloading && this.runtime is not null);
        this.OpenJsonImportCommand = new RelayCommand(() => this.OpenAddEditor(jsonMode: true), () => !this.IsReloading && this.runtime is not null);
        this.EditServerCommand = new RelayCommand<McpServerViewItem?>(this.OpenEditEditor);
        this.ToggleServerEnabledCommand = new AsyncRelayCommand<McpServerViewItem?>(this.ToggleServerEnabledAsync);
        this.DeleteServerCommand = new AsyncRelayCommand<McpServerViewItem?>(this.DeleteServerAsync);
        this.SaveEditorCommand = new AsyncRelayCommand(this.SaveEditorAsync, () => !this.IsReloading && this.runtime is not null);
        this.CancelEditorCommand = new RelayCommand(this.CloseEditor);
        this.SetEditorModeCommand = new RelayCommand<string?>(this.SetEditorMode);
    }

    /// <summary>Событие после переподключения или изменения состава MCP.</summary>
    public event Action? McpChanged;

    /// <summary>Список статусов MCP-серверов.</summary>
    public ObservableCollection<McpServerViewItem> Servers { get; } = [];

    /// <summary>Идёт ли сейчас переподключение или сохранение MCP.</summary>
    public bool IsReloading
    {
        get => this.isReloading;
        private set
        {
            if (this.SetProperty(ref this.isReloading, value))
            {
                this.ReloadCommand.NotifyCanExecuteChanged();
                this.OpenAddEditorCommand.NotifyCanExecuteChanged();
                this.OpenJsonImportCommand.NotifyCanExecuteChanged();
                this.SaveEditorCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>Сводная строка подключений.</summary>
    public string SummaryText
    {
        get => this.summaryText;
        private set => this.SetProperty(ref this.summaryText, value);
    }

    /// <summary>Сообщение о результате действия.</summary>
    public string StatusMessage
    {
        get => this.statusMessage;
        private set => this.SetProperty(ref this.statusMessage, value);
    }

    /// <summary>Открыта ли форма добавления/редактирования кастомного MCP-сервера.</summary>
    public bool IsEditorOpen
    {
        get => this.isEditorOpen;
        private set => this.SetProperty(ref this.isEditorOpen, value);
    }

    /// <summary>Редактируется ли существующий сервер (иначе — создание нового).</summary>
    public bool IsEditingExisting
    {
        get => this.isEditingExisting;
        private set
        {
            if (this.SetProperty(ref this.isEditingExisting, value))
            {
                this.OnPropertyChanged(nameof(this.EditorTitle));
            }
        }
    }

    /// <summary>Активна ли вкладка импорта из JSON.</summary>
    public bool IsJsonImportMode
    {
        get => this.isJsonImportMode;
        private set
        {
            if (this.SetProperty(ref this.isJsonImportMode, value))
            {
                this.OnPropertyChanged(nameof(this.IsFormMode));
                this.OnPropertyChanged(nameof(this.EditorTitle));
                this.OnPropertyChanged(nameof(this.SaveButtonLabel));
            }
        }
    }

    /// <summary>Активна ли обычная форма полей сервера.</summary>
    public bool IsFormMode => !this.isJsonImportMode;

    /// <summary>Заголовок диалога редактора.</summary>
    public string EditorTitle => this.isJsonImportMode
        ? "Импорт MCP-серверов из JSON"
        : this.isEditingExisting
            ? $"Редактирование MCP «{this.originalServerName}»"
            : "Добавление кастомного MCP-сервера";

    /// <summary>Подпись основной кнопки сохранения в редакторе.</summary>
    public string SaveButtonLabel => this.isJsonImportMode
        ? "Импортировать и подключить"
        : "Сохранить и подключить";

    /// <summary>Имя MCP-сервера в форме.</summary>
    public string EditorName
    {
        get => this.editorName;
        set => this.SetProperty(ref this.editorName, value);
    }

    /// <summary>Область сохранения: 0 — Глобально (~/.freehand/mcp.json), 1 — Проект (.mcp.json).</summary>
    public int EditorScopeIndex
    {
        get => this.editorScopeIndex;
        set => this.SetProperty(ref this.editorScopeIndex, value);
    }

    /// <summary>Транспорт: 0 — stdio, 1 — http/sse.</summary>
    public int EditorTransportIndex
    {
        get => this.editorTransportIndex;
        set
        {
            if (this.SetProperty(ref this.editorTransportIndex, value))
            {
                this.OnPropertyChanged(nameof(this.IsStdioTransport));
                this.OnPropertyChanged(nameof(this.IsHttpTransport));
            }
        }
    }

    /// <summary>Выбран ли транспорт stdio.</summary>
    public bool IsStdioTransport => this.editorTransportIndex == 0;

    /// <summary>Выбран ли транспорт HTTP/SSE.</summary>
    public bool IsHttpTransport => this.editorTransportIndex == 1;

    /// <summary>Команда запуска stdio-сервера.</summary>
    public string EditorCommand
    {
        get => this.editorCommand;
        set => this.SetProperty(ref this.editorCommand, value);
    }

    /// <summary>Аргументы команды (по одному на строку).</summary>
    public string EditorArgsText
    {
        get => this.editorArgsText;
        set => this.SetProperty(ref this.editorArgsText, value);
    }

    /// <summary>Рабочий каталог stdio-сервера (опционально).</summary>
    public string EditorWorkingDirectory
    {
        get => this.editorWorkingDirectory;
        set => this.SetProperty(ref this.editorWorkingDirectory, value);
    }

    /// <summary>Переменные окружения (KEY=VALUE по строкам).</summary>
    public string EditorEnvText
    {
        get => this.editorEnvText;
        set => this.SetProperty(ref this.editorEnvText, value);
    }

    /// <summary>URL HTTP/SSE-сервера.</summary>
    public string EditorUrl
    {
        get => this.editorUrl;
        set => this.SetProperty(ref this.editorUrl, value);
    }

    /// <summary>HTTP-заголовки (Header: Value по строкам).</summary>
    public string EditorHeadersText
    {
        get => this.editorHeadersText;
        set => this.SetProperty(ref this.editorHeadersText, value);
    }

    /// <summary>Таймаут подключения в секундах (строка для текстового поля).</summary>
    public string EditorTimeoutText
    {
        get => this.editorTimeoutText;
        set => this.SetProperty(ref this.editorTimeoutText, value);
    }

    /// <summary>Включён ли сервер.</summary>
    public bool EditorEnabled
    {
        get => this.editorEnabled;
        set => this.SetProperty(ref this.editorEnabled, value);
    }

    /// <summary>JSON-текст для массового импорта MCP-серверов.</summary>
    public string EditorJsonText
    {
        get => this.editorJsonText;
        set => this.SetProperty(ref this.editorJsonText, value);
    }

    /// <summary>Ошибка валидации в форме редактора.</summary>
    public string EditorError
    {
        get => this.editorError;
        private set => this.SetProperty(ref this.editorError, value);
    }

    /// <summary>Переподключить все MCP-серверы с перечиткой конфигурации.</summary>
    public IAsyncRelayCommand ReloadCommand { get; }

    /// <summary>Обновить список из текущего состояния.</summary>
    public IRelayCommand RefreshCommand { get; }

    /// <summary>Открыть форму добавления нового кастомного MCP-сервера.</summary>
    public IRelayCommand OpenAddEditorCommand { get; }

    /// <summary>Открыть диалог импорта MCP-серверов из JSON.</summary>
    public IRelayCommand OpenJsonImportCommand { get; }

    /// <summary>Открыть форму редактирования существующего кастомного MCP-сервера.</summary>
    public IRelayCommand<McpServerViewItem?> EditServerCommand { get; }

    /// <summary>Включить или отключить кастомный MCP-сервер.</summary>
    public IAsyncRelayCommand<McpServerViewItem?> ToggleServerEnabledCommand { get; }

    /// <summary>Удалить кастомный MCP-сервер.</summary>
    public IAsyncRelayCommand<McpServerViewItem?> DeleteServerCommand { get; }

    /// <summary>Сохранить или импортировать сервер и переподключить MCP.</summary>
    public IAsyncRelayCommand SaveEditorCommand { get; }

    /// <summary>Закрыть редактор без сохранения.</summary>
    public IRelayCommand CancelEditorCommand { get; }

    /// <summary>Переключить вкладку редактора между формой и импортом JSON.</summary>
    public IRelayCommand<string?> SetEditorModeCommand { get; }

    /// <summary>Привязывает runtime.</summary>
    public void AttachRuntime(FreehandRuntime nextRuntime)
    {
        this.runtime = nextRuntime;
        this.ReloadCommand.NotifyCanExecuteChanged();
        this.OpenAddEditorCommand.NotifyCanExecuteChanged();
        this.OpenJsonImportCommand.NotifyCanExecuteChanged();
        this.SaveEditorCommand.NotifyCanExecuteChanged();
        this.Refresh();
    }

    /// <summary>Обновляет отображаемые статусы и список настроенных MCP-серверов.</summary>
    public void Refresh()
    {
        this.Servers.Clear();
        if (this.runtime is null)
        {
            return;
        }

        var configuredMap = this.runtime.ListConfiguredMcpServers()
            .ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var status in this.runtime.Mcp.Statuses)
        {
            seen.Add(status.Name);
            configuredMap.TryGetValue(status.Name, out var configured);

            var isBuiltIn = status.Transport.Equals("builtin", StringComparison.OrdinalIgnoreCase);
            var sourceBadge = isBuiltIn
                ? "Встроенный"
                : FormatSourceBadge(configured?.Source);
            var scope = configured?.Source switch
            {
                McpConfigSource.Global => McpConfigScope.Global,
                McpConfigSource.Project => McpConfigScope.Project,
                _ => (McpConfigScope?)null,
            };

            this.Servers.Add(new McpServerViewItem(
                Name: status.Name,
                Transport: status.Transport,
                Connected: status.Connected,
                Enabled: configured?.Settings.Enabled ?? true,
                StatusBadge: status.Connected ? "Подключён" : "Отключён",
                SourceBadge: sourceBadge,
                SourcePath: configured?.SourcePath,
                EndpointPreview: FormatEndpointPreview(configured?.Settings, isBuiltIn),
                ToolCount: status.ToolNames.Count,
                ToolsPreview: status.ToolNames.Count > 0 ? string.Join(", ", status.ToolNames) : "Нет зарегистрированных инструментов",
                Error: status.Error,
                IsEditable: configured?.IsEditable ?? false,
                Scope: scope,
                Settings: configured?.Settings));
        }

        // Показываем также отключённые пользовательские серверы из mcp.json / .mcp.json, чтобы их можно было включить или удалить.
        foreach (var configured in configuredMap.Values.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (seen.Contains(configured.Name))
            {
                continue;
            }

            var scope = configured.Source switch
            {
                McpConfigSource.Global => McpConfigScope.Global,
                McpConfigSource.Project => McpConfigScope.Project,
                _ => (McpConfigScope?)null,
            };
            var transport = !string.IsNullOrWhiteSpace(configured.Settings.Transport)
                ? configured.Settings.Transport.Trim().ToLowerInvariant()
                : !string.IsNullOrWhiteSpace(configured.Settings.Command) ? "stdio" : "http";

            this.Servers.Add(new McpServerViewItem(
                Name: configured.Name,
                Transport: transport,
                Connected: false,
                Enabled: configured.Settings.Enabled,
                StatusBadge: configured.Settings.Enabled ? "Не запущен" : "Выключен",
                SourceBadge: FormatSourceBadge(configured.Source),
                SourcePath: configured.SourcePath,
                EndpointPreview: FormatEndpointPreview(configured.Settings, isBuiltIn: false),
                ToolCount: 0,
                ToolsPreview: configured.Settings.Enabled ? "Нажмите «Переподключить» для запуска" : "Сервер отключён в конфигурации",
                Error: null,
                IsEditable: configured.IsEditable,
                Scope: scope,
                Settings: configured.Settings));
        }

        this.SummaryText = this.Servers.Count == 0
            ? "MCP-серверы не настроены. Нажмите «+ Добавить MCP» или «Импорт JSON»."
            : $"Подключено {this.runtime.Mcp.ConnectedCount} из {this.runtime.Mcp.Statuses.Count} активных серверов • всего в списке: {this.Servers.Count} • инструментов: {this.runtime.Mcp.Tools.Count}";
    }

    private void OpenAddEditor(bool jsonMode)
    {
        this.IsEditingExisting = false;
        this.originalServerName = null;
        this.originalServerScope = null;
        this.IsJsonImportMode = jsonMode;
        this.EditorName = string.Empty;
        this.EditorScopeIndex = 0;
        this.EditorTransportIndex = 0;
        this.EditorCommand = string.Empty;
        this.EditorArgsText = string.Empty;
        this.EditorWorkingDirectory = string.Empty;
        this.EditorEnvText = string.Empty;
        this.EditorUrl = string.Empty;
        this.EditorHeadersText = string.Empty;
        this.EditorTimeoutText = "30";
        this.EditorEnabled = true;
        this.EditorJsonText = string.Empty;
        this.EditorError = string.Empty;
        this.IsEditorOpen = true;
    }

    private void OpenEditEditor(McpServerViewItem? item)
    {
        if (item is null || !item.IsEditable || item.Settings is null || item.Scope is null)
        {
            return;
        }

        var cfg = item.Settings;
        var isHttp = (cfg.Transport ?? string.Empty).Trim().ToLowerInvariant() is "http" or "sse" or "streamable-http"
            || (string.IsNullOrWhiteSpace(cfg.Command) && !string.IsNullOrWhiteSpace(cfg.Url));

        this.IsEditingExisting = true;
        this.originalServerName = item.Name;
        this.originalServerScope = item.Scope;
        this.IsJsonImportMode = false;
        this.EditorName = item.Name;
        this.EditorScopeIndex = item.Scope == McpConfigScope.Project ? 1 : 0;
        this.EditorTransportIndex = isHttp ? 1 : 0;
        this.EditorCommand = cfg.Command ?? string.Empty;
        this.EditorArgsText = string.Join(Environment.NewLine, cfg.Args);
        this.EditorWorkingDirectory = cfg.WorkingDirectory ?? string.Empty;
        this.EditorEnvText = string.Join(Environment.NewLine, cfg.Env.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value}"));
        this.EditorUrl = cfg.Url ?? string.Empty;
        this.EditorHeadersText = string.Join(Environment.NewLine, cfg.Headers.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase).Select(p => $"{p.Key}: {p.Value}"));
        this.EditorTimeoutText = cfg.TimeoutSeconds.ToString(CultureInfo.InvariantCulture);
        this.EditorEnabled = cfg.Enabled;
        this.EditorJsonText = string.Empty;
        this.EditorError = string.Empty;
        this.IsEditorOpen = true;
    }

    private void SetEditorMode(string? mode)
    {
        if (this.IsEditingExisting)
        {
            return;
        }

        this.IsJsonImportMode = string.Equals(mode, "json", StringComparison.OrdinalIgnoreCase);
        this.EditorError = string.Empty;
    }

    private void CloseEditor()
    {
        this.IsEditorOpen = false;
        this.EditorError = string.Empty;
    }

    private async Task SaveEditorAsync()
    {
        if (this.runtime is null || this.IsReloading)
        {
            return;
        }

        this.EditorError = string.Empty;
        var scope = this.EditorScopeIndex == 1 ? McpConfigScope.Project : McpConfigScope.Global;

        if (this.IsJsonImportMode)
        {
            this.IsReloading = true;
            this.StatusMessage = "Импорт MCP-серверов и подключение…";
            try
            {
                var imported = await this.runtime.ImportCustomMcpServersFromJsonAsync(this.EditorJsonText, scope);
                this.IsEditorOpen = false;
                this.Refresh();
                this.StatusMessage = $"✓ Импортировано MCP-серверов: {imported.Count} ({string.Join(", ", imported)}). Подключено {this.runtime.Mcp.ConnectedCount}/{this.runtime.Mcp.Statuses.Count}.";
                this.McpChanged?.Invoke();
            }
            catch (Exception ex)
            {
                this.EditorError = ex.Message;
                this.StatusMessage = string.Empty;
            }
            finally
            {
                this.IsReloading = false;
            }

            return;
        }

        if (!int.TryParse(this.EditorTimeoutText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var timeout))
        {
            this.EditorError = "Таймаут должен быть целым числом от 1 до 300.";
            return;
        }

        var settings = new McpServerSettings
        {
            Transport = this.IsHttpTransport ? "http" : "stdio",
            Enabled = this.EditorEnabled,
            TimeoutSeconds = timeout,
        };

        if (this.IsHttpTransport)
        {
            settings.Url = this.EditorUrl.Trim();
            foreach (var (key, value) in ParseKeyValueLines(this.EditorHeadersText, ':'))
            {
                settings.Headers[key] = value;
            }
        }
        else
        {
            settings.Command = this.EditorCommand.Trim();
            settings.Args = ParseLines(this.EditorArgsText);
            settings.WorkingDirectory = string.IsNullOrWhiteSpace(this.EditorWorkingDirectory)
                ? null
                : this.EditorWorkingDirectory.Trim();
            foreach (var (key, value) in ParseKeyValueLines(this.EditorEnvText, '='))
            {
                settings.Env[key] = value;
            }
        }

        var trimmedName = this.EditorName.Trim();
        var validationError = McpConfigStore.Validate(trimmedName, settings);
        if (validationError is not null)
        {
            this.EditorError = validationError;
            return;
        }

        this.IsReloading = true;
        this.StatusMessage = $"Сохранение MCP «{trimmedName}» и переподключение…";
        try
        {
            // Если при редактировании изменили имя или область хранения — удаляем старую запись.
            if (this.IsEditingExisting
                && this.originalServerName is not null
                && this.originalServerScope is { } oldScope
                && (!this.originalServerName.Equals(trimmedName, StringComparison.OrdinalIgnoreCase) || oldScope != scope))
            {
                var oldPath = McpConfigStore.GetFilePath(oldScope, this.runtime.HomeDirectory, this.runtime.WorkingDirectory);
                McpConfigStore.DeleteServer(oldPath, this.originalServerName);
            }

            await this.runtime.SaveCustomMcpServerAsync(trimmedName, settings, scope);
            this.IsEditorOpen = false;
            this.Refresh();
            var scopeLabel = scope == McpConfigScope.Project ? ".mcp.json проекта" : "~/.freehand/mcp.json";
            this.StatusMessage = $"✓ Сервер «{trimmedName}» сохранён в {scopeLabel}. Подключено {this.runtime.Mcp.ConnectedCount}/{this.runtime.Mcp.Statuses.Count} ({this.runtime.Mcp.Tools.Count} инстр.).";
            this.McpChanged?.Invoke();
        }
        catch (Exception ex)
        {
            this.EditorError = ex.Message;
            this.StatusMessage = string.Empty;
        }
        finally
        {
            this.IsReloading = false;
        }
    }

    private async Task ToggleServerEnabledAsync(McpServerViewItem? item)
    {
        if (this.runtime is null || this.IsReloading || item is null || !item.IsEditable || item.Scope is null)
        {
            return;
        }

        var nextEnabled = !item.Enabled;
        this.IsReloading = true;
        this.StatusMessage = nextEnabled
            ? $"Включение MCP «{item.Name}»…"
            : $"Отключение MCP «{item.Name}»…";
        try
        {
            await this.runtime.SetCustomMcpServerEnabledAsync(item.Name, item.Scope.Value, nextEnabled);
            this.Refresh();
            this.StatusMessage = nextEnabled
                ? $"✓ Сервер «{item.Name}» включён."
                : $"✓ Сервер «{item.Name}» отключён.";
            this.McpChanged?.Invoke();
        }
        catch (Exception ex)
        {
            this.StatusMessage = $"Ошибка обновления «{item.Name}»: {ex.Message}";
        }
        finally
        {
            this.IsReloading = false;
        }
    }

    private async Task DeleteServerAsync(McpServerViewItem? item)
    {
        if (this.runtime is null || this.IsReloading || item is null || !item.IsEditable || item.Scope is null)
        {
            return;
        }

        this.IsReloading = true;
        this.StatusMessage = $"Удаление MCP «{item.Name}»…";
        try
        {
            var removed = await this.runtime.DeleteCustomMcpServerAsync(item.Name, item.Scope.Value);
            this.Refresh();
            this.StatusMessage = removed
                ? $"✓ Сервер «{item.Name}» удалён. Подключено {this.runtime.Mcp.ConnectedCount}/{this.runtime.Mcp.Statuses.Count}."
                : $"Сервер «{item.Name}» не найден в файле конфигурации.";
            this.McpChanged?.Invoke();
        }
        catch (Exception ex)
        {
            this.StatusMessage = $"Ошибка удаления «{item.Name}»: {ex.Message}";
        }
        finally
        {
            this.IsReloading = false;
        }
    }

    private async Task ReloadAsync()
    {
        if (this.runtime is null || this.IsReloading)
        {
            return;
        }

        this.IsReloading = true;
        this.StatusMessage = "Перечитка конфигураций и переподключение MCP-серверов…";
        try
        {
            await this.runtime.ReloadMcpAsync();
            this.Refresh();
            this.StatusMessage = $"✓ Переподключено: {this.runtime.Mcp.ConnectedCount}/{this.runtime.Mcp.Statuses.Count} ({this.runtime.Mcp.Tools.Count} инстр.). Инструменты обновлены.";
            this.McpChanged?.Invoke();
        }
        catch (Exception ex)
        {
            this.StatusMessage = $"Ошибка переподключения: {ex.Message}";
        }
        finally
        {
            this.IsReloading = false;
        }
    }

    private static string FormatSourceBadge(McpConfigSource? source) => source switch
    {
        McpConfigSource.Global => "Глобальный",
        McpConfigSource.Project => "Проект",
        McpConfigSource.AppSettings => "appsettings",
        McpConfigSource.BuiltIn => "Встроенный",
        _ => "Конфиг",
    };

    private static string FormatEndpointPreview(McpServerSettings? settings, bool isBuiltIn)
    {
        if (isBuiltIn)
        {
            return "Встроенный провайдер Freehand";
        }

        if (settings is null)
        {
            return string.Empty;
        }

        if (!string.IsNullOrWhiteSpace(settings.Url))
        {
            return settings.Url;
        }

        if (!string.IsNullOrWhiteSpace(settings.Command))
        {
            return settings.Args.Count > 0
                ? $"{settings.Command} {string.Join(' ', settings.Args)}"
                : settings.Command;
        }

        return string.Empty;
    }

    private static List<string> ParseLines(string text) =>
        text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .ToList();

    private static List<(string Key, string Value)> ParseKeyValueLines(string text, char separator)
    {
        var result = new List<(string, string)>();
        foreach (var rawLine in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            var idx = line.IndexOf(separator);
            if (idx <= 0)
            {
                continue;
            }

            var key = line[..idx].Trim();
            var value = line[(idx + 1)..].Trim();
            if (key.Length > 0)
            {
                result.Add((key, value));
            }
        }

        return result;
    }
}
