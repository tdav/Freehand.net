using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Freehand.Agents.Host;

namespace Freehand.Agents.Avalonia.ViewModels;

/// <summary>Элемент списка сработавших хуков AGENT-HOOKS-0.1 для правой панели и детального просмотра.</summary>
public sealed class HookEventViewItem
{
    /// <summary>Создаёт элемент списка хуков на основе структурированной записи <see cref="HookEventRecord"/>.</summary>
    public HookEventViewItem(HookEventRecord record)
    {
        this.Record = record;
        this.Sequence = record.Sequence;
        this.TimeText = record.Timestamp.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
        this.Point = record.Point;
        this.Category = ResolveCategory(record.Point);
        this.Verdict = record.Verdict;
        this.ModeText = record.Enforce ? "Принуждение" : "Наблюдение";
        this.SessionIdText = string.IsNullOrWhiteSpace(record.SessionId) ? "—" : record.SessionId;
        this.Summary = string.IsNullOrWhiteSpace(record.Summary) ? "(без деталей)" : record.Summary;
        this.PayloadJson = record.PayloadJson;
        this.IsWarningOrDeny = record.Verdict is "deny" or "warning" or "host_error";
    }

    /// <summary>Исходная структурированная запись события хука.</summary>
    public HookEventRecord Record { get; }

    /// <summary>Порядковый номер события.</summary>
    public long Sequence { get; }

    /// <summary>Отформатированное время срабатывания.</summary>
    public string TimeText { get; }

    /// <summary>Имя точки перехвата (<c>input</c>, <c>pre_model_call</c>, <c>pre_tool_call</c> и т.д.).</summary>
    public string Point { get; }

    /// <summary>Категория для фильтрации в панели хуков.</summary>
    public string Category { get; }

    /// <summary>Вердикт обработчика (<c>allow</c>, <c>deny</c>, <c>warning</c>).</summary>
    public string Verdict { get; }

    /// <summary>Режим работы хуков на момент срабатывания.</summary>
    public string ModeText { get; }

    /// <summary>Идентификатор сессии или прочерк.</summary>
    public string SessionIdText { get; }

    /// <summary>Краткая однострочная сводка события.</summary>
    public string Summary { get; }

    /// <summary>Полный форматированный JSON контекста хука с замаскированными секретами.</summary>
    public string PayloadJson { get; }

    /// <summary>Является ли событие предупреждением или отказом.</summary>
    public bool IsWarningOrDeny { get; }

    /// <summary>Определяет категорию фильтра по имени точки перехвата.</summary>
    public static string ResolveCategory(string point) => point switch
    {
        "input" or "output" => "Ввод/Вывод",
        "pre_model_call" or "post_model_call" => "Модель",
        "pre_tool_call" or "post_tool_call" => "Инструменты",
        _ => "Сессия",
    };
}

/// <summary>ViewModel правой панели хуков AGENT-HOOKS-0.1 с фильтрацией и детальным просмотром JSON.</summary>
public sealed class HooksPanelViewModel : ObservableObject
{
    private const int MaxStoredEvents = 500;

    private readonly Action<Action> dispatch;
    private readonly List<HookEventViewItem> allHooks = [];
    private string selectedCategory = "Все";
    private HookEventViewItem? selectedHook;
    private string copyStatus = string.Empty;

    /// <summary>Создаёт ViewModel панели хуков.</summary>
    public HooksPanelViewModel(Action<Action>? dispatchOverride = null)
    {
        this.dispatch = dispatchOverride ?? (action => Dispatcher.UIThread.Post(action));
        this.Categories = ["Все", "Ввод/Вывод", "Модель", "Инструменты", "Сессия"];
        this.ClearCommand = new RelayCommand(this.Clear);
    }

    /// <summary>Доступные категории фильтрации хуков.</summary>
    public IReadOnlyList<string> Categories { get; }

    /// <summary>Отфильтрованный список сработавших хуков (новые сверху).</summary>
    public ObservableCollection<HookEventViewItem> FilteredHooks { get; } = [];

    /// <summary>Текущая выбранная категория фильтра.</summary>
    public string SelectedCategory
    {
        get => this.selectedCategory;
        set
        {
            if (this.SetProperty(ref this.selectedCategory, value))
            {
                this.RebuildFilteredList();
            }
        }
    }

    /// <summary>Выбранный хук для просмотра подробностей и JSON-полезной нагрузки.</summary>
    public HookEventViewItem? SelectedHook
    {
        get => this.selectedHook;
        set
        {
            if (this.SetProperty(ref this.selectedHook, value))
            {
                this.CopyStatus = string.Empty;
                this.OnPropertyChanged(nameof(this.HasSelectedHook));
            }
        }
    }

    /// <summary>Выбран ли какой-либо хук для отображения панели деталей.</summary>
    public bool HasSelectedHook => this.selectedHook is not null;

    /// <summary>Общее число собранных событий хуков.</summary>
    public int TotalCount => this.allHooks.Count;

    /// <summary>Признак пустого списка хуков.</summary>
    public bool IsEmpty => this.allHooks.Count == 0;

    /// <summary>Подпись кнопки в верхней полосе с количеством событий.</summary>
    public string HeaderBadgeText => $"Хуки ({this.TotalCount})";

    /// <summary>Краткий статус после копирования JSON.</summary>
    public string CopyStatus
    {
        get => this.copyStatus;
        set => this.SetProperty(ref this.copyStatus, value);
    }

    /// <summary>Очищает накопленный список хуков.</summary>
    public IRelayCommand ClearCommand { get; }

    /// <summary>Добавляет структурированное событие хука в панель (потокобезопасно через диспетчер UI).</summary>
    public void AppendRecord(HookEventRecord record)
    {
        this.dispatch(() =>
        {
            var item = new HookEventViewItem(record);
            this.allHooks.Insert(0, item);
            while (this.allHooks.Count > MaxStoredEvents)
            {
                var removed = this.allHooks[^1];
                this.allHooks.RemoveAt(this.allHooks.Count - 1);
                if (ReferenceEquals(this.selectedHook, removed))
                {
                    this.SelectedHook = null;
                }
            }

            if (this.MatchesFilter(item))
            {
                this.FilteredHooks.Insert(0, item);
                while (this.FilteredHooks.Count > MaxStoredEvents)
                {
                    this.FilteredHooks.RemoveAt(this.FilteredHooks.Count - 1);
                }
            }

            this.NotifyCountsChanged();
        });
    }

    /// <summary>Очищает все накопленные события хуков.</summary>
    public void Clear()
    {
        this.allHooks.Clear();
        this.FilteredHooks.Clear();
        this.SelectedHook = null;
        this.CopyStatus = string.Empty;
        this.NotifyCountsChanged();
    }

    private bool MatchesFilter(HookEventViewItem item) =>
        string.IsNullOrWhiteSpace(this.selectedCategory)
        || this.selectedCategory == "Все"
        || string.Equals(item.Category, this.selectedCategory, StringComparison.OrdinalIgnoreCase);

    private void RebuildFilteredList()
    {
        this.FilteredHooks.Clear();
        foreach (var item in this.allHooks)
        {
            if (this.MatchesFilter(item))
            {
                this.FilteredHooks.Add(item);
            }
        }

        if (this.selectedHook is not null && !this.FilteredHooks.Contains(this.selectedHook))
        {
            this.SelectedHook = null;
        }
    }

    private void NotifyCountsChanged()
    {
        this.OnPropertyChanged(nameof(this.TotalCount));
        this.OnPropertyChanged(nameof(this.IsEmpty));
        this.OnPropertyChanged(nameof(this.HeaderBadgeText));
    }
}
