using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Freehand.Agents.Host;

namespace Freehand.Agents.Avalonia.Models;

/// <summary>Раздел навигации бокового Drawer Menu.</summary>
public enum DrawerSection
{
    /// <summary>Основной чат с агентом.</summary>
    Chat,

    /// <summary>Выбор AI-моделей и рассуждений.</summary>
    Models,

    /// <summary>Сессии и детализация из SQLite.</summary>
    Sessions,

    /// <summary>MCP-серверы и инструменты.</summary>
    Mcp,

    /// <summary>Каталог скиллов SKILL.md.</summary>
    Skills,

    /// <summary>Голосовой ввод (MyASR / GigaAM).</summary>
    Voice,

    /// <summary>Среда, проект, память MEMORY.md, кэш IMemoryCache и хуки.</summary>
    Environment,
}

/// <summary>Пункт навигации в боковом Drawer Menu.</summary>
public sealed class DrawerNavigationItem : ObservableObject
{
    private bool isSelected;
    private string? badgeText;

    /// <summary>Создаёт элемент меню Drawer.</summary>
    public DrawerNavigationItem(DrawerSection section, string title, string shortHint, string iconPathData)
    {
        this.Section = section;
        this.Title = title;
        this.ShortHint = shortHint;
        this.IconGeometry = Geometry.Parse(iconPathData);
    }

    /// <summary>Целевой раздел.</summary>
    public DrawerSection Section { get; }

    /// <summary>Название пункта меню.</summary>
    public string Title { get; }

    /// <summary>Краткая подсказка (тултип в компактном режиме).</summary>
    public string ShortHint { get; }

    /// <summary>Векторная иконка для <c>PathIcon</c>.</summary>
    public Geometry IconGeometry { get; }

    /// <summary>Активен ли данный раздел сейчас.</summary>
    public bool IsSelected
    {
        get => this.isSelected;
        set => this.SetProperty(ref this.isSelected, value);
    }

    /// <summary>Короткий бейдж справа (например, «2/3» для MCP или «●» при записи голоса).</summary>
    public string? BadgeText
    {
        get => this.badgeText;
        set
        {
            if (this.SetProperty(ref this.badgeText, value))
            {
                this.OnPropertyChanged(nameof(this.HasBadge));
            }
        }
    }

    /// <summary>Показывать ли бейдж.</summary>
    public bool HasBadge => !string.IsNullOrWhiteSpace(this.badgeText);

    /// <summary>Является ли этот пункт разделом «Чат» (под ним отображаются дочерние сессии).</summary>
    public bool IsChatSection => this.Section == DrawerSection.Chat;
}

/// <summary>Элемент дочерней сессии чата в боковом Drawer Menu под разделом «Чат».</summary>
public sealed class ChatSessionNavItem : ObservableObject
{
    private bool isActive;
    private string title;
    private string workingDirectory;
    private string workingDirectoryShort;

    /// <summary>Создаёт элемент навигации для дочерней сессии чата.</summary>
    public ChatSessionNavItem(
        ChatSessionRecord record,
        bool isActive,
        IRelayCommand? showTokenDetailsCommand = null,
        IRelayCommand? archiveCommand = null,
        IRelayCommand? restoreCommand = null)
    {
        this.Record = record;
        this.SessionId = record.SessionId;
        this.DirectoryPath = record.DirectoryPath;
        this.title = record.Title;
        this.workingDirectory = record.WorkingDirectory;
        this.workingDirectoryShort = FreehandRuntime.FormatShortProjectPath(record.WorkingDirectory);
        this.isActive = isActive;
        this.ShowTokenDetailsCommand = showTokenDetailsCommand;
        this.ArchiveCommand = archiveCommand;
        this.RestoreCommand = restoreCommand;
    }

    /// <summary>Исходная запись дочерней сессии в SQLite.</summary>
    public ChatSessionRecord Record { get; }

    /// <summary>Открыть детализацию токенов и круговые диаграммы этой сессии.</summary>
    public IRelayCommand? ShowTokenDetailsCommand { get; }

    /// <summary>Перенести эту сессию в архив.</summary>
    public IRelayCommand? ArchiveCommand { get; }

    /// <summary>Восстановить эту сессию из архива.</summary>
    public IRelayCommand? RestoreCommand { get; }

    /// <summary>Идентификатор сессии.</summary>
    public string SessionId { get; }

    /// <summary>Каталог файлов сессии.</summary>
    public string DirectoryPath { get; }

    /// <summary>Отображаемое название дочерней сессии.</summary>
    public string Title
    {
        get => this.title;
        set => this.SetProperty(ref this.title, value);
    }

    /// <summary>Полный путь рабочей папки проекта этой сессии.</summary>
    public string WorkingDirectory
    {
        get => this.workingDirectory;
        set
        {
            if (this.SetProperty(ref this.workingDirectory, value))
            {
                this.WorkingDirectoryShort = FreehandRuntime.FormatShortProjectPath(value);
                this.OnPropertyChanged(nameof(this.TooltipText));
            }
        }
    }

    /// <summary>Короткое отображение рабочей папки проекта этой сессии (1–2 уровня).</summary>
    public string WorkingDirectoryShort
    {
        get => this.workingDirectoryShort;
        private set => this.SetProperty(ref this.workingDirectoryShort, value);
    }

    /// <summary>Активна ли данная дочерняя сессия сейчас.</summary>
    public bool IsActive
    {
        get => this.isActive;
        set => this.SetProperty(ref this.isActive, value);
    }

    /// <summary>Подсказка с полным названием, идентификатором и путём проекта.</summary>
    public string TooltipText => $"{this.Title}\nПапка: {this.WorkingDirectory}\nID: {this.SessionId}";
}
