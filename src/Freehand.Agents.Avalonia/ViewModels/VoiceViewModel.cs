using System.Collections.ObjectModel;
using System.Windows.Input;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Freehand.Agents.Host;
using Freehand.Tts;
using Freehand.Voice.Models;

namespace Freehand.Agents.Avalonia.ViewModels;

/// <summary>Устройство записи (микрофон) в списке раздела «Голос».</summary>
public sealed record MicDeviceViewItem(string Id, string FriendlyName, bool IsCurrent);

/// <summary>ASR-модель GigaAM в каталоге раздела «Голос».</summary>
public sealed record VoiceModelViewItem(
    ModelDescriptor Descriptor,
    string Id,
    string DisplayName,
    bool IsCurrent,
    bool IsInstalled,
    string StatusLabel,
    string ActionLabel);

/// <summary>Устройства и модели для диктовки и озвучки.</summary>
public sealed class VoiceViewModel : ObservableObject
{
    private readonly Action<Action> dispatch;
    private FreehandRuntime? runtime;
    private bool isAvailable;
    private string modelsRoot = string.Empty;
    private string currentModelId = "—";
    private string currentMicName = "—";
    private bool termsEnabled = true;
    private bool isDownloading;
    private int downloadProgressPercent;
    private string statusMessage = string.Empty;
    private string speechModelPath = string.Empty;
    private string speechStatus = string.Empty;
    private int speechProgress;
    private bool speechModelInstalled;

    /// <summary>Создаёт ViewModel голосового ввода.</summary>
    public VoiceViewModel(Action<Action>? dispatchOverride = null)
    {
        this.dispatch = dispatchOverride ?? (action => Dispatcher.UIThread.Post(action));
        this.RefreshCommand = new AsyncRelayCommand(this.RefreshAsync);
        this.SelectMicrophoneCommand = new RelayCommand<MicDeviceViewItem>(this.SelectMicrophone);
        this.SelectModelCommand = new AsyncRelayCommand<VoiceModelViewItem>(this.SelectModelAsync,
            item => this.IsAvailable && !this.IsDownloading && item is not { IsCurrent: true, IsInstalled: true });
        this.InstallSpeechCommand = new AsyncRelayCommand(this.InstallSpeechAsync);
        this.CancelSpeechInstallCommand = this.InstallSpeechCommand.CreateCancelCommand();
    }

    /// <summary>Событие изменения настроек голосового ввода.</summary>
    public event Action? VoiceChanged;

    /// <summary>Доступные микрофоны.</summary>
    public ObservableCollection<MicDeviceViewItem> Microphones { get; } = [];

    /// <summary>Каталог ASR-моделей.</summary>
    public ObservableCollection<VoiceModelViewItem> Models { get; } = [];

    /// <summary>Доступен ли голосовой ввод на текущей платформе.</summary>
    public bool IsAvailable
    {
        get => this.isAvailable;
        private set
        {
            if (this.SetProperty(ref this.isAvailable, value))
            {
                this.SelectModelCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>Каталог хранения ASR-моделей.</summary>
    public string ModelsRoot
    {
        get => this.modelsRoot;
        private set => this.SetProperty(ref this.modelsRoot, value);
    }

    /// <summary>Идентификатор активной ASR-модели.</summary>
    public string CurrentModelId
    {
        get => this.currentModelId;
        private set => this.SetProperty(ref this.currentModelId, value);
    }

    /// <summary>Название активного микрофона.</summary>
    public string CurrentMicName
    {
        get => this.currentMicName;
        private set => this.SetProperty(ref this.currentMicName, value);
    }

    /// <summary>Включён ли словарь терминов.</summary>
    public bool TermsEnabled
    {
        get => this.termsEnabled;
        private set => this.SetProperty(ref this.termsEnabled, value);
    }

    /// <summary>Идёт ли загрузка ASR-модели.</summary>
    public bool IsDownloading
    {
        get => this.isDownloading;
        private set
        {
            if (this.SetProperty(ref this.isDownloading, value))
            {
                this.SelectModelCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>Прогресс скачивания (0..100).</summary>
    public int DownloadProgressPercent
    {
        get => this.downloadProgressPercent;
        private set => this.SetProperty(ref this.downloadProgressPercent, value);
    }

    /// <summary>Статус операций голосового модуля.</summary>
    public string StatusMessage
    {
        get => this.statusMessage;
        private set => this.SetProperty(ref this.statusMessage, value);
    }

    /// <summary>Обновить список устройств и моделей.</summary>
    public IAsyncRelayCommand RefreshCommand { get; }

    /// <summary>Выбрать микрофон.</summary>
    public IRelayCommand<MicDeviceViewItem> SelectMicrophoneCommand { get; }

    /// <summary>Выбрать (и при необходимости скачать) ASR-модель.</summary>
    public IAsyncRelayCommand<VoiceModelViewItem> SelectModelCommand { get; }

    public IAsyncRelayCommand InstallSpeechCommand { get; }
    public ICommand CancelSpeechInstallCommand { get; }

    public string SpeechModelPath
    {
        get => this.speechModelPath;
        private set => this.SetProperty(ref this.speechModelPath, value);
    }

    public string SpeechStatus
    {
        get => this.speechStatus;
        private set => this.SetProperty(ref this.speechStatus, value);
    }

    public int SpeechProgress
    {
        get => this.speechProgress;
        private set => this.SetProperty(ref this.speechProgress, value);
    }

    public string SpeechActionLabel => this.speechModelInstalled
        ? "Проверить и восстановить"
        : $"Установить модель · {SupertonicModelInstaller.DownloadSize / 1_000_000} МБ";

    /// <summary>Привязывает runtime.</summary>
    public void AttachRuntime(FreehandRuntime nextRuntime)
    {
        this.RefreshCommand.Cancel();
        this.runtime = nextRuntime;
        this.StatusMessage = string.Empty;
        this.Microphones.Clear();
        this.Models.Clear();

        if (nextRuntime.Voice is not { } voice)
        {
            this.IsAvailable = false;
            this.ModelsRoot = "Недоступно";
            this.CurrentModelId = "Отключено";
            this.CurrentMicName = "—";
            this.StatusMessage = "Голосовой ввод отключён в настройках (Freehand:Voice:Enabled) или не поддерживается ОС.";
            return;
        }

        this.IsAvailable = true;
        this.ModelsRoot = voice.ModelsRoot;
        this.CurrentModelId = voice.CurrentModel.Id;
        this.CurrentMicName = voice.CurrentMic?.FriendlyName ?? "(не найден)";
        this.TermsEnabled = nextRuntime.Settings.Voice.TermsEnabled;
    }

    /// <summary>Запрашивает полный список при открытии вкладки или смене устройства.</summary>
    public void Refresh() => this.RefreshCommand.Execute(null);

    private async Task RefreshAsync(CancellationToken cancellationToken)
    {
        // Озвучка доступна и при отключённой диктовке или отсутствии микрофона.
        if (!this.InstallSpeechCommand.IsRunning)
        {
            try
            {
                var (path, installed) = await Task.Run(() =>
                    (SupertonicSynthesis.ModelsDirectory, SupertonicSynthesis.IsModelInstalled), cancellationToken);
                if (!cancellationToken.IsCancellationRequested && !this.InstallSpeechCommand.IsRunning)
                {
                    this.SpeechModelPath = path;
                    this.SetSpeechModelStatus(installed);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                this.SpeechStatus = $"Не удалось проверить каталог Supertonic 3. {ex.Message}";
            }
        }

        if (this.runtime?.Voice is not { } voice)
        {
            return;
        }

        try
        {
            // Не перечисляем WASAPI и файлы всех моделей при каждом обновлении чата.
            var (devices, installed) = await Task.Run(() => (
                voice.EnumerateMicrophones(), ModelCatalog.All.Where(voice.IsModelInstalled).ToHashSet()), cancellationToken);
            if (cancellationToken.IsCancellationRequested || !ReferenceEquals(this.runtime?.Voice, voice))
            {
                return;
            }

            this.CurrentModelId = voice.CurrentModel.Id;
            this.CurrentMicName = voice.CurrentMic?.FriendlyName ?? "(не найден)";
            this.Microphones.Clear();
            foreach (var device in devices)
            {
                this.Microphones.Add(new MicDeviceViewItem(device.Id, device.FriendlyName, voice.CurrentMic?.Id == device.Id));
            }

            this.Models.Clear();
            foreach (var model in ModelCatalog.All)
            {
                var isCurrent = model.Id == voice.CurrentModel.Id;
                var isInstalled = installed.Contains(model);
                var statusLabel = isCurrent
                    ? (isInstalled ? "Активна • установлена" : "Активна • не скачана")
                    : (isInstalled ? "Установлена" : "Требует загрузки");
                var actionLabel = isCurrent
                    ? (isInstalled ? "Активна" : "Скачать")
                    : (isInstalled ? "Выбрать" : "Скачать и выбрать");
                this.Models.Add(new VoiceModelViewItem(model, model.Id, model.DisplayName, isCurrent, isInstalled, statusLabel, actionLabel));
            }
        }
        catch (Exception ex)
        {
            if (!cancellationToken.IsCancellationRequested && ReferenceEquals(this.runtime?.Voice, voice))
            {
                this.StatusMessage = $"Не удалось обновить список устройств и моделей. {ex.Message}";
            }
        }
    }

    private void SetSpeechModelStatus(bool installed)
    {
        this.speechModelInstalled = installed;
        this.OnPropertyChanged(nameof(SpeechActionLabel));
        this.SpeechStatus = installed
            ? "Модель установлена. Озвучка работает локально."
            : "Модель не установлена. Пока она недоступна, Freehand использует системный голос.";
    }

    private async Task InstallSpeechAsync(CancellationToken cancellationToken)
    {
        this.SpeechProgress = 0;
        this.SpeechStatus = "Проверяем файлы и загружаем недостающие из репозитория Supertone на Hugging Face…";
        try
        {
            var progress = new Progress<int>(percent => this.SpeechProgress = percent);
            await SupertonicModelInstaller.InstallAsync(progress, cancellationToken);
            this.SetSpeechModelStatus(true);
        }
        catch (OperationCanceledException)
        {
            this.SpeechStatus = cancellationToken.IsCancellationRequested
                ? "Установка отменена. Проверенные файлы сохранены."
                : "Время ожидания загрузки истекло. Попробуйте ещё раз.";
        }
        catch (HttpRequestException ex)
        {
            this.SpeechStatus = ex.StatusCode is { } code
                ? $"Hugging Face вернул ошибку HTTP {(int)code}. Повторите установку позже."
                : "Не удалось подключиться к Hugging Face. Проверьте соединение и повторите установку.";
        }
        catch (UnauthorizedAccessException)
        {
            this.SpeechStatus = "Нет доступа к папке модели. Проверьте права на запись или укажите другую папку в FREEHAND_TTS_MODELS.";
        }
        catch (Exception ex)
        {
            this.SpeechStatus = $"Не удалось установить Supertonic 3. {ex.Message}";
        }
    }

    private void SelectMicrophone(MicDeviceViewItem? item)
    {
        if (this.runtime?.Voice is not { } voice || item is null)
        {
            return;
        }

        var selected = voice.SelectMicrophone(item.Id);
        if (selected is not null)
        {
            this.StatusMessage = $"✓ Выбран микрофон: {selected.FriendlyName}";
            this.Refresh();
            this.VoiceChanged?.Invoke();
        }
    }

    private async Task SelectModelAsync(VoiceModelViewItem? item)
    {
        if (this.runtime?.Voice is not { } voice || item is null || this.IsDownloading)
        {
            return;
        }

        this.IsDownloading = true;
        this.DownloadProgressPercent = 0;
        this.StatusMessage = item.IsInstalled
            ? $"Переключение на {item.Id}…"
            : $"Скачивание {item.Id} в {voice.ModelsRoot}…";
        try
        {
            var progress = new Progress<DownloadProgress>(p =>
            {
                var pct = p.TotalBytes > 0 ? Math.Min(100, (int)(p.BytesDownloaded * 100 / p.TotalBytes)) : 0;
                this.dispatch(() =>
                {
                    this.DownloadProgressPercent = pct;
                    this.StatusMessage = $"Загрузка {item.Id} ({p.FileIndex + 1}/{p.FileCount}): {pct}%";
                });
            });
            await voice.SwitchModelAsync(item.Descriptor, progress, CancellationToken.None);
            this.StatusMessage = $"✓ Активная ASR-модель: {item.Id}";
            this.Refresh();
            this.VoiceChanged?.Invoke();
        }
        catch (Exception ex)
        {
            this.StatusMessage = $"Ошибка переключения ASR-модели: {ex.Message}";
        }
        finally
        {
            this.IsDownloading = false;
        }
    }
}
