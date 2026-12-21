using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Freehand.Agents.Host;

namespace Freehand.Agents.Avalonia.ViewModels;

/// <summary>Элемент списка моделей для отображения в разделе «Модели» и быстром пикере.</summary>
public sealed record ModelChoiceItem(
    ModelChoice Choice,
    bool IsCurrent,
    string ContextBadge,
    string OutputBadge,
    string CredentialsLabel);

/// <summary>ViewModel раздела «Модели»: каталог провайдеров, переключение на лету и управление Thinking.</summary>
public sealed class ModelsViewModel : ObservableObject
{
    private FreehandRuntime? runtime;
    private string filterText = string.Empty;
    private string selectedReasoningLevel = "off";
    private bool showThinking = true;
    private string currentModelSummary = "Не загружено";
    private string statusMessage = string.Empty;

    /// <summary>Создаёт ViewModel моделей.</summary>
    public ModelsViewModel()
    {
        this.ReasoningLevels = ["off", "low", "medium", "high", "extrahigh"];
        this.SelectModelCommand = new RelayCommand<ModelChoiceItem>(this.ApplyModel);
        this.RefreshCommand = new RelayCommand(this.Refresh);
    }

    /// <summary>Событие после успешного переключения модели или уровня рассуждений.</summary>
    public event Action<string, string>? ModelSwitched;

    /// <summary>Доступные уровни рассуждений модели.</summary>
    public IReadOnlyList<string> ReasoningLevels { get; }

    /// <summary>Отфильтрованный список моделей всех подключений.</summary>
    public ObservableCollection<ModelChoiceItem> FilteredModels { get; } = [];

    /// <summary>Строка поиска по провайдеру или названию модели.</summary>
    public string FilterText
    {
        get => this.filterText;
        set
        {
            if (this.SetProperty(ref this.filterText, value))
            {
                this.Refresh();
            }
        }
    }

    /// <summary>Выбранный уровень рассуждений.</summary>
    public string SelectedReasoningLevel
    {
        get => this.selectedReasoningLevel;
        set
        {
            if (this.SetProperty(ref this.selectedReasoningLevel, value) && this.runtime is not null)
            {
                try
                {
                    this.runtime.SetReasoning(value);
                    this.StatusMessage = value == "off"
                        ? "Рассуждения отключены."
                        : $"Уровень рассуждений установлен: {value}.";
                    this.ModelSwitched?.Invoke("Рассуждения", this.StatusMessage);
                }
                catch (Exception ex)
                {
                    this.StatusMessage = ex.Message;
                }
            }
        }
    }

    /// <summary>Отображать ли блоки рассуждений в ленте чата.</summary>
    public bool ShowThinking
    {
        get => this.showThinking;
        set
        {
            if (this.SetProperty(ref this.showThinking, value) && this.runtime is not null)
            {
                this.runtime.ShowThinking = value;
            }
        }
    }

    /// <summary>Сводка текущей активной модели.</summary>
    public string CurrentModelSummary
    {
        get => this.currentModelSummary;
        private set => this.SetProperty(ref this.currentModelSummary, value);
    }

    /// <summary>Сообщение о результате последнего действия.</summary>
    public string StatusMessage
    {
        get => this.statusMessage;
        private set => this.SetProperty(ref this.statusMessage, value);
    }

    /// <summary>Выбрать и применить модель.</summary>
    public IRelayCommand<ModelChoiceItem> SelectModelCommand { get; }

    /// <summary>Обновить список моделей.</summary>
    public IRelayCommand RefreshCommand { get; }

    /// <summary>Привязывает runtime и обновляет каталог.</summary>
    public void AttachRuntime(FreehandRuntime nextRuntime)
    {
        this.runtime = nextRuntime;
        this.Refresh();
    }

    /// <summary>Обновляет список моделей и текущее состояние рассуждений.</summary>
    public void Refresh()
    {
        this.FilteredModels.Clear();
        if (this.runtime is null)
        {
            return;
        }

        var current = this.runtime.CurrentSelection;
        this.CurrentModelSummary = $"{current.Name} ({current.Provider.Name}) • {current.Connection.Model}"
            + (current.ContextLimit is { } cw ? $" • контекст {StatusBar.FormatTokens(cw)}" : string.Empty)
            + (current.OutputLimit is { } ow ? $" • выход {StatusBar.FormatTokens(ow)}" : string.Empty);

        var effortName = this.runtime.CurrentReasoning?.Effort?.ToString()?.ToLowerInvariant() ?? "off";
        if (this.selectedReasoningLevel != effortName)
        {
            this.selectedReasoningLevel = effortName;
            this.OnPropertyChanged(nameof(this.SelectedReasoningLevel));
        }

        if (this.showThinking != this.runtime.ShowThinking)
        {
            this.showThinking = this.runtime.ShowThinking;
            this.OnPropertyChanged(nameof(this.ShowThinking));
        }

        var query = this.filterText.Trim();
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
            this.FilteredModels.Add(new ModelChoiceItem(
                choice,
                isCurrent,
                choice.ContextLimit is { } ctx ? $"ctx {StatusBar.FormatTokens(ctx)}" : "ctx —",
                choice.OutputLimit is { } outLim ? $"out {StatusBar.FormatTokens(outLim)}" : "out —",
                choice.HasCredentials ? "Готово" : "Нет ключа"));
        }
    }

    private void ApplyModel(ModelChoiceItem? item)
    {
        if (this.runtime is null || item is null)
        {
            return;
        }

        try
        {
            var switched = this.runtime.SwitchModel(item.Choice);
            this.StatusMessage = $"✓ Модель переключена: {switched.Name}/{switched.Connection.Model}";
            this.Refresh();
            this.ModelSwitched?.Invoke("Модель переключена", this.StatusMessage);
        }
        catch (Exception ex)
        {
            this.StatusMessage = $"Ошибка: {ex.Message}";
        }
    }
}
