using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Freehand.Agents;
using Freehand.Agents.Avalonia.Models;
using Freehand.Agents.Avalonia.Services;
using Freehand.Agents.Host;
using Freehand.Core.Designer;
using Freehand.Tts.Audio;
using Freehand.Voice.Models;
using Microsoft.Extensions.AI;

namespace Freehand.Agents.Avalonia.ViewModels;

/// <summary>ViewModel основного раздела «Чат»: стриминг агента, slash-команды, голос и подтверждения инструментов.</summary>
public sealed partial class ChatViewModel : ObservableObject
{
    private static readonly string[] BuiltInSlashCommands =
        ["/help", "/model", "/thinking", "/voice", "/mcp", "/skills", "/skill", "/context", "/details", "/logs", "/archive", "/clear", "/exit"];

    private readonly Action<Action> dispatch;
    private readonly List<string> inputHistory = [];
    private FreehandRuntime? runtime;
    private int historyIndex;
    private string inputText = string.Empty;
    private int caretIndex;
    private bool isBusy;
    private bool isRecordingVoice;
    private bool isStoppingVoice;
    private bool isDownloadingVoiceModel;
    private string voiceStatusText = string.Empty;
    private int voiceDownloadPercent;
    private double voiceLevelPercent;
    private bool playCompletionBeep = true;
    private TaskCompletionSource<bool>? voiceStopSignal;
    private Task? activeVoiceTask;
    private CancellationTokenSource? voiceCancellation;
    private bool IsStartingVoice
    {
        get;
        set
        {
            if (!this.SetProperty(ref field, value)) return;
            this.ToggleVoiceCommand.NotifyCanExecuteChanged();
            this.ToggleSpeechCommand.NotifyCanExecuteChanged();
            this.SendCommand.NotifyCanExecuteChanged();
            this.OnPropertyChanged(nameof(this.IsVoiceOverlayVisible));
        }
    }

    /// <summary>Создаёт ViewModel чата.</summary>
    public ChatViewModel(Action<Action>? dispatchOverride = null, ISpeechOutput? speechOutput = null)
    {
        this.dispatch = dispatchOverride ?? (action => Dispatcher.UIThread.Post(action));
        this.speechOutput = speechOutput;
        this.ToggleSpeechCommand = new RelayCommand<ChatMessageItem>(this.ToggleSpeech, this.CanSpeak);
        this.SendCommand = new AsyncRelayCommand(this.SendAsync, () => !this.IsBusy && !this.IsStartingVoice && this.runtime is not null);
        this.CancelTaskCommand = new RelayCommand(this.CancelTask, () => this.IsBusy);
        this.ToggleVoiceCommand = new RelayCommand<WorkflowCard>(
            this.ToggleVoice,
            _ => !this.IsStartingVoice && !this.IsStoppingVoice
                && (this.IsRecordingVoice || (this.IsVoiceAvailable && !this.IsBusy && !this.IsDownloadingVoiceModel)));
        this.ApplySuggestionCommand = new RelayCommand<string>(this.ApplySuggestion);
        this.NewSessionCommand = new AsyncRelayCommand(this.ResetSessionAsync, () => !this.IsBusy && this.runtime is not null);
    }

    /// <summary>Вызывается при изменении состояния runtime (модель, токены, MCP, активность).</summary>
    public event Action<string>? ActivityChanged;

    /// <summary>Вызывается, когда нужно обновить все панели после смены модели/сессии/MCP.</summary>
    public event Action? RuntimeStateChanged;

    /// <summary>Вызывается при запросе открытия быстрого выбора модели (<c>/model</c>).</summary>
    public event Action? ModelPickerRequested;

    /// <summary>Вызывается при запросе закрытия приложения (<c>/exit</c>).</summary>
    public event Action? ExitRequested;

    /// <summary>Вызывается при появлении нового сообщения для прокрутки ленты вниз.</summary>
    public event Action? ScrollToBottomRequested;

    /// <summary>Обработчик архивации всех активных чатов (подключается из <see cref="MainWindowViewModel"/>).</summary>
    public Func<Task<int>>? ArchiveAllHandler { get; set; }

    /// <summary>Обработчик копирования текста в буфер обмена (подключается из <c>MainWindow</c>).</summary>
    public Func<string, Task>? CopyTextHandler { get; set; }

    /// <summary>Лента сообщений и событий агента.</summary>
    public ObservableCollection<ChatMessageItem> Messages { get; } = [];

    /// <summary>Подсказки slash-команд при вводе <c>/</c>.</summary>
    public ObservableCollection<string> SlashSuggestions { get; } = [];

    /// <summary>Показывать ли панель подсказок slash-команд.</summary>
    public bool HasSlashSuggestions => this.SlashSuggestions.Count > 0;

    /// <summary>Текст поля ввода задачи.</summary>
    public string InputText
    {
        get => this.inputText;
        set
        {
            if (this.SetProperty(ref this.inputText, value))
            {
                this.UpdateSlashSuggestions();
            }
        }
    }

    /// <summary>Позиция курсора в поле ввода.</summary>
    public int CaretIndex
    {
        get => this.caretIndex;
        set => this.SetProperty(ref this.caretIndex, value);
    }

    /// <summary>Идёт ли выполнение задачи агента.</summary>
    public bool IsBusy
    {
        get => this.isBusy;
        private set
        {
            if (this.SetProperty(ref this.isBusy, value))
            {
                this.SendCommand.NotifyCanExecuteChanged();
                this.CancelTaskCommand.NotifyCanExecuteChanged();
                this.ToggleVoiceCommand.NotifyCanExecuteChanged();
                this.NewSessionCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>Доступен ли локальный голосовой ввод.</summary>
    public bool IsVoiceAvailable => this.runtime?.Voice is not null;

    /// <summary>Идёт ли запись голоса.</summary>
    public bool IsRecordingVoice
    {
        get => this.isRecordingVoice;
        private set
        {
            if (this.SetProperty(ref this.isRecordingVoice, value))
            {
                this.ToggleSpeechCommand.NotifyCanExecuteChanged();
                this.ToggleVoiceCommand.NotifyCanExecuteChanged();
                this.OnPropertyChanged(nameof(this.IsVoiceOverlayVisible));
                this.OnPropertyChanged(nameof(this.VoiceButtonLabel));
                this.OnPropertyChanged(nameof(this.VoiceButtonTooltip));
            }
        }
    }

    /// <summary>Идёт ли остановка записи и финальное распознавание речи.</summary>
    public bool IsStoppingVoice
    {
        get => this.isStoppingVoice;
        private set
        {
            if (this.SetProperty(ref this.isStoppingVoice, value))
            {
                this.ToggleSpeechCommand.NotifyCanExecuteChanged();
                this.ToggleVoiceCommand.NotifyCanExecuteChanged();
                this.OnPropertyChanged(nameof(this.IsVoiceOverlayVisible));
                this.OnPropertyChanged(nameof(this.VoiceButtonLabel));
                this.OnPropertyChanged(nameof(this.VoiceButtonTooltip));
            }
        }
    }

    /// <summary>Идёт ли скачивание ASR-модели.</summary>
    public bool IsDownloadingVoiceModel
    {
        get => this.isDownloadingVoiceModel;
        private set
        {
            if (this.SetProperty(ref this.isDownloadingVoiceModel, value))
            {
                this.ToggleVoiceCommand.NotifyCanExecuteChanged();
                this.OnPropertyChanged(nameof(this.IsVoiceOverlayVisible));
            }
        }
    }

    /// <summary>Показывать ли панель состояния голосового ввода.</summary>
    public bool IsVoiceOverlayVisible => this.IsStartingVoice || this.IsRecordingVoice || this.IsStoppingVoice || this.IsDownloadingVoiceModel;

    /// <summary>Подпись единой кнопки голосового ввода («Старт» / «Стоп»).</summary>
    public string VoiceButtonLabel => this.IsStoppingVoice
        ? "Распознавание…"
        : this.IsRecordingVoice ? "Стоп" : "Старт";

    /// <summary>Подсказка единой кнопки голосового ввода.</summary>
    public string VoiceButtonTooltip => this.IsRecordingVoice
        ? "Стоп голосового ввода (Alt+D)"
        : "Старт голосового ввода (Alt+D)";

    /// <summary>Текст состояния записи/загрузки голоса.</summary>
    public string VoiceStatusText
    {
        get => this.voiceStatusText;
        private set => this.SetProperty(ref this.voiceStatusText, value);
    }

    /// <summary>Прогресс загрузки ASR-модели (0..100).</summary>
    public int VoiceDownloadPercent
    {
        get => this.voiceDownloadPercent;
        private set => this.SetProperty(ref this.voiceDownloadPercent, value);
    }

    /// <summary>Уровень сигнала микрофона (0..100) для визуального индикатора.</summary>
    public double VoiceLevelPercent
    {
        get => this.voiceLevelPercent;
        private set => this.SetProperty(ref this.voiceLevelPercent, value);
    }

    /// <summary>Подавать ли звуковой сигнал после завершения задачи (как в OpenCode TUI).</summary>
    public bool PlayCompletionBeep
    {
        get => this.playCompletionBeep;
        set => this.SetProperty(ref this.playCompletionBeep, value);
    }

    /// <summary>Отправить задачу или slash-команду.</summary>
    public IAsyncRelayCommand SendCommand { get; }

    /// <summary>Прервать текущую задачу агента.</summary>
    public IRelayCommand CancelTaskCommand { get; }

    /// <summary>Единая кнопка переключения голосовой диктовки: старт / стоп (Alt+D).</summary>
    public IRelayCommand<WorkflowCard> ToggleVoiceCommand { get; }

    /// <summary>Ожидает завершения текущей голосовой диктовки (удобно для тестов и корректного завершения).</summary>
    public Task WaitForVoiceCompletionAsync() => this.activeVoiceTask ?? Task.CompletedTask;

    /// <summary>Подставить выбранную slash-команду в поле ввода.</summary>
    public IRelayCommand<string> ApplySuggestionCommand { get; }

    /// <summary>Начать новую чистую сессию (/clear).</summary>
    public IAsyncRelayCommand NewSessionCommand { get; }

    /// <summary>Привязывает активный <see cref="FreehandRuntime"/> и добавляет приветственный баннер.</summary>
    public void AttachRuntime(FreehandRuntime nextRuntime, bool clearMessages = true)
    {
        this.StopSpeech();
        this.CancelVoiceInput();
        this.runtime = nextRuntime;
        this.OnPropertyChanged(nameof(this.IsVoiceAvailable));
        this.SendCommand.NotifyCanExecuteChanged();
        this.ToggleVoiceCommand.NotifyCanExecuteChanged();
        this.NewSessionCommand.NotifyCanExecuteChanged();
        this.UpdateSlashSuggestions();

        if (clearMessages)
        {
            this.Messages.Clear();
        }

        var workflowEnabled = nextRuntime.Settings.Workflow.Enabled;
        var modeLabel = nextRuntime.IsHarnessMode || workflowEnabled ? "Microsoft.Agents.AI.Harness" : "Freehand";
        var sandboxLabel = nextRuntime.Settings.Hyperlight.Enabled
            ? $" • Hyperlight ({nextRuntime.Settings.Hyperlight.Backend})"
            : string.Empty;
        var voiceLabel = nextRuntime.Voice is not null
            ? $"\nГолос: Alt+D ({nextRuntime.Voice.CurrentModel.Id}, микрофон: {nextRuntime.Voice.CurrentMic?.FriendlyName ?? "не найден"})"
            : string.Empty;
        var summary = $"Режим: {modeLabel}{sandboxLabel}\n"
            + $"Модель: {nextRuntime.CurrentSelection.Name}/{nextRuntime.CurrentSelection.Connection.Model}\n"
            + $"Проект: {nextRuntime.WorkingDirectory}\n"
            + $"MCP: {nextRuntime.Mcp.ConnectedCount}/{nextRuntime.Mcp.Statuses.Count} серверов ({nextRuntime.Mcp.Tools.Count} инстр.) • Скиллы: {nextRuntime.Skills.Skills.Count} • Сессия: {nextRuntime.CurrentSessionName}"
            + voiceLabel
            + (workflowEnabled ? "\n" + WorkflowConsole.Introduction : "\nВведите задачу, /help для команд.")
            + "\nAlt+D для голосового ввода или Ctrl+P / Ctrl+M для выбора модели.";

        this.AddMessage(new ChatMessageItem(ChatMessageKind.System, "Freehand Desktop", summary));

        foreach (var status in nextRuntime.Mcp.Statuses.Where(s => !s.Connected))
        {
            this.AddMessage(new ChatMessageItem(
                ChatMessageKind.System,
                $"MCP «{status.Name}» не подключён",
                status.Error ?? "Ошибка подключения",
                status.Transport));
        }

        foreach (var notice in nextRuntime.StartupNotices)
        {
            this.AddMessage(new ChatMessageItem(ChatMessageKind.System, "Уведомление", notice));
        }

        this.RestoreWorkflow();
    }

    /// <summary>Добавляет системное уведомление в ленту (например, при переключении модели из другого раздела).</summary>
    public void AppendSystemNotice(string title, string body, bool isError = false)
    {
        this.dispatch(() =>
        {
            this.AddMessage(new ChatMessageItem(isError ? ChatMessageKind.Error : ChatMessageKind.System, title, body, isError: isError));
        });
    }

    /// <summary>Восстанавливает ленту сообщений из <c>context.json</c> выбранной дочерней сессии.</summary>
    public void LoadSessionTranscript(ChatSessionRecord record, IReadOnlyList<StoredChatMessage> messages)
    {
        this.StopSpeech();
        this.Messages.Clear();
        var modelLabel = this.runtime?.CurrentSelection.Connection.Model ?? "Ассистент";
        var summary = $"Сессия: {record.Title} ({record.SessionId})\n"
            + $"Проект: {record.WorkingDirectory}\n"
            + (messages.Count > 0
                ? $"Восстановлено сообщений: {messages.Count}."
                : "История сообщений пока пуста — введите задачу.");
        this.AddMessage(new ChatMessageItem(ChatMessageKind.System, "Дочерняя сессия", summary));

        foreach (var message in messages)
        {
            if (string.Equals(message.Role, "user", StringComparison.OrdinalIgnoreCase))
            {
                this.AddMessage(new ChatMessageItem(ChatMessageKind.User, "Вы", message.Text));
                continue;
            }

            if (!string.IsNullOrWhiteSpace(message.Thinking) && this.runtime?.ShowThinking != false)
            {
                this.AddMessage(new ChatMessageItem(
                    ChatMessageKind.Thinking,
                    "💭 Рассуждения",
                    message.Thinking,
                    isExpanded: false));
            }

            if (!string.IsNullOrWhiteSpace(message.Text))
            {
                this.AddMessage(new ChatMessageItem(ChatMessageKind.Assistant, modelLabel, message.Text));
            }
        }

        this.RestoreWorkflow();
    }

    /// <summary>Запускает скилл с указанной задачей из раздела «Скиллы» или slash-команды.</summary>
    public async Task RunSkillAsync(string skillName, string taskText)
    {
        if (this.runtime is null || this.IsBusy)
        {
            return;
        }

        if (!this.runtime.TryBuildSkillPrompt(skillName, taskText, out var skill, out var prompt) || skill is null)
        {
            this.AddMessage(new ChatMessageItem(
                ChatMessageKind.System,
                "Скилл не найден",
                $"Скилл «{skillName}» не найден. Откройте раздел «Скиллы» или введите /skills."));
            return;
        }

        this.AddMessage(new ChatMessageItem(
            ChatMessageKind.User,
            $"Скилл /{skill.Name}",
            string.IsNullOrWhiteSpace(taskText) ? "(активирован)" : taskText));
        await this.RunAgentTaskAsync(prompt);
    }

    /// <summary>Выполняет задачу напрямую (например, из флага <c>-p</c> при старте).</summary>
    public async Task SubmitPromptAsync(string prompt)
    {
        var trimmed = prompt.Trim();
        if (trimmed.Length == 0 || this.runtime is null || this.IsBusy)
        {
            return;
        }

        this.InputText = trimmed;
        await this.SendAsync();
    }

    /// <summary>Прерывает текущую задачу агента.</summary>
    public void CancelTask()
    {
        this.workflowCancellation?.Cancel();
        this.runtime?.CancelCurrent();
    }

    /// <summary>Переход назад по истории введённых команд.</summary>
    public void NavigateHistoryUp()
    {
        if (this.inputHistory.Count == 0 || this.historyIndex <= 0)
        {
            return;
        }

        this.historyIndex--;
        this.InputText = this.inputHistory[this.historyIndex];
        this.CaretIndex = this.InputText.Length;
    }

    /// <summary>Переход вперёд по истории введённых команд.</summary>
    public void NavigateHistoryDown()
    {
        if (this.historyIndex < this.inputHistory.Count - 1)
        {
            this.historyIndex++;
            this.InputText = this.inputHistory[this.historyIndex];
            this.CaretIndex = this.InputText.Length;
        }
        else if (this.historyIndex == this.inputHistory.Count - 1)
        {
            this.historyIndex = this.inputHistory.Count;
            this.InputText = string.Empty;
            this.CaretIndex = 0;
        }
    }

    /// <summary>Дополняет slash-команду по Tab.</summary>
    public bool CompleteSlashCommand()
    {
        if (this.SlashSuggestions.Count == 0)
        {
            return false;
        }

        this.ApplySuggestion(this.SlashSuggestions[0]);
        return true;
    }

    /// <summary>Сбрасывает сессию агента и очищает ленту чата.</summary>
    public async Task ResetSessionAsync()
    {
        if (this.runtime is null || this.IsBusy)
        {
            return;
        }

        this.StopSpeech();
        var sessionName = await this.runtime.ResetSessionAsync();
        this.Messages.Clear();
        this.AttachRuntime(this.runtime, clearMessages: false);
        this.AddMessage(new ChatMessageItem(ChatMessageKind.System, "Новая сессия", $"Начата чистая сессия: {sessionName}"));
        this.RuntimeStateChanged?.Invoke();
    }

    /// <summary>Очищает ленту после архивации всех активных чатов и выводит итоговое уведомление.</summary>
    public void OnAllChatsArchived(int archivedCount, FreehandRuntime currentRuntime)
    {
        this.Messages.Clear();
        this.AttachRuntime(currentRuntime, clearMessages: false);
        var details = archivedCount > 0
            ? $"✓ В архив перенесено чатов: {archivedCount}. Начата чистая сессия: {currentRuntime.CurrentSessionName}"
            : $"Активных чатов для архивации не было. Текущая сессия: {currentRuntime.CurrentSessionName}";
        this.AddMessage(new ChatMessageItem(ChatMessageKind.System, "Архив чатов", details));
    }

    /// <summary>Безопасно прерывает незавершённые операции чата (голос, ожидания подтверждения инструментов, текущую задачу) перед выходом.</summary>
    public void PrepareForShutdown()
    {
        this.SetChatVisible(false);
        this.CancelVoiceInput();

        foreach (var message in this.Messages)
        {
            if (message.IsApprovalPending)
            {
                message.ResolveApproval(false);
            }
        }

        this.CancelTask();
    }

    private async Task SendAsync()
    {
        if (this.runtime is null || this.IsBusy)
        {
            return;
        }

        // Если пользователь нажал «Отправить» / Enter во время диктовки, сначала корректно останавливаем запись микрофона.
        if (this.IsRecordingVoice || this.IsStoppingVoice)
        {
            if (this.IsRecordingVoice)
            {
                this.ToggleVoice();
            }

            if (this.activeVoiceTask is { } voiceTask)
            {
                await voiceTask;
            }
        }

        var trimmed = this.InputText.Trim();
        if (trimmed.Length == 0)
        {
            return;
        }

        this.StopSpeech();
        this.InputText = string.Empty;
        this.CaretIndex = 0;

        if (this.inputHistory.Count == 0 || this.inputHistory[^1] != trimmed)
        {
            this.inputHistory.Add(trimmed);
        }

        this.historyIndex = this.inputHistory.Count;

        if (trimmed is "exit" or "/exit" or "quit" or "/quit")
        {
            this.ExitRequested?.Invoke();
            return;
        }

        if (this.runtime.Settings.Workflow.Enabled && (!trimmed.StartsWith('/') || WorkflowCoordinator.IsCommand(trimmed)))
        {
            await this.RunWorkflowAsync(trimmed);
            return;
        }

        if (trimmed.StartsWith('/'))
        {
            var handled = await this.HandleSlashCommandAsync(trimmed);
            if (handled)
            {
                return;
            }
        }

        this.runtime.UpdateCurrentSessionTitleIfDefault(trimmed);
        this.RuntimeStateChanged?.Invoke();
        this.AddMessage(new ChatMessageItem(ChatMessageKind.User, "Вы", trimmed));
        await this.RunAgentTaskAsync(trimmed);
    }

    private async Task RunAgentTaskAsync(string prompt)
    {
        if (this.runtime is null)
        {
            return;
        }

        this.IsBusy = true;
        ChatMessageItem? activeCommand = null;
        ChatMessageItem? activeTool = null;

        try
        {
            var succeeded = await this.runtime.ExecuteTaskAsync(
                prompt,
                ev => this.dispatch(() =>
                {
                    switch (ev)
                    {
                        case RuntimeActivityEvent activity:
                            this.ActivityChanged?.Invoke(activity.Activity);
                            break;

                        case RuntimeThinkingEvent thinking:
                            this.AddMessage(new ChatMessageItem(
                                ChatMessageKind.Thinking,
                                "💭 Рассуждения",
                                thinking.Text,
                                isExpanded: false));
                            break;

                        case RuntimeTextEvent text:
                            this.AddMessage(new ChatMessageItem(
                                ChatMessageKind.Assistant,
                                this.runtime.CurrentSelection.Connection.Model,
                                text.Text));
                            break;

                        case RuntimeCommandStartedEvent cmdStarted:
                            activeCommand = new ChatMessageItem(
                                ChatMessageKind.Command,
                                $"$ {cmdStarted.Command.ReplaceLineEndings(" ↵ ")}",
                                cmdStarted.Description ?? "Выполнение команды оболочки…",
                                "выполняется…");
                            this.AddMessage(activeCommand);
                            break;

                        case RuntimeCommandFinishedEvent cmdFinished:
                            if (activeCommand is not null)
                            {
                                if (cmdFinished.ExitCode is { } code)
                                {
                                    activeCommand.Meta = string.Create(
                                        CultureInfo.InvariantCulture,
                                        $"exit {code}, {cmdFinished.DurationSeconds:0.0}s{(cmdFinished.TimedOut ? ", таймаут" : "")}");
                                    activeCommand.IsError = code != 0 || cmdFinished.TimedOut;
                                }
                                else
                                {
                                    activeCommand.Meta = cmdFinished.RefusalText ?? "отклонено";
                                    activeCommand.IsError = true;
                                }

                                activeCommand = null;
                            }

                            break;

                        case RuntimeToolStartedEvent toolStarted:
                            activeTool = new ChatMessageItem(
                                ChatMessageKind.Tool,
                                $"⚙ {toolStarted.ToolName}",
                                toolStarted.ArgumentsSummary ?? string.Empty,
                                "выполняется…");
                            this.AddMessage(activeTool);
                            break;

                        case RuntimeToolFinishedEvent toolFinished:
                            if (activeTool is not null)
                            {
                                activeTool.Meta = string.Create(
                                    CultureInfo.InvariantCulture,
                                    $"{(toolFinished.IsError ? "ошибка" : "ok")}, {toolFinished.DurationSeconds:0.0}s");
                                activeTool.IsError = toolFinished.IsError;
                                activeTool = null;
                            }

                            break;

                        case RuntimeContextEditedEvent edited:
                            this.AddMessage(new ChatMessageItem(
                                ChatMessageKind.System,
                                "Контекст обновлён",
                                $"Сообщений в контексте: {edited.MessagesBefore} → {edited.MessagesAfter}"));
                            break;

                        case RuntimeUsageEvent:
                            this.RuntimeStateChanged?.Invoke();
                            break;

                        case RuntimeHookEvent:
                            // События хуков отображаются в правой панели HooksPanel и не засоряют основную ленту чата.
                            break;

                        case RuntimeNoticeEvent notice:
                            this.AddMessage(new ChatMessageItem(
                                notice.IsError ? ChatMessageKind.Error : ChatMessageKind.System,
                                notice.IsError ? "Ошибка" : "Статус",
                                notice.Message,
                                isError: notice.IsError));
                            break;
                    }
                }),
                approvalRequest => this.RequestToolApprovalAsync(approvalRequest));

            if (succeeded)
            {
                this.dispatch(() =>
                {
                    this.AddMessage(new ChatMessageItem(ChatMessageKind.System, "Готово", "✓ Задача завершена."));
                });

                if (this.PlayCompletionBeep && OperatingSystem.IsWindows())
                {
                    _ = Task.Run(() =>
                    {
                        if (!OperatingSystem.IsWindows())
                        {
                            return;
                        }

                        try
                        {
                            for (var i = 0; i < 2; i++)
                            {
                                Console.Beep(880, 90);
                                if (i == 0)
                                {
                                    Thread.Sleep(80);
                                }
                            }
                        }
                        catch
                        {
                            // Звуковой сигнал опционален и не должен нарушать работу GUI.
                        }
                    });
                }
            }
        }
        finally
        {
            this.IsBusy = false;
            this.ActivityChanged?.Invoke("Готов");
            this.RuntimeStateChanged?.Invoke();
        }
    }

    private Task<bool> RequestToolApprovalAsync(ToolApprovalRequestContent request)
    {
        var toolName = request.ToolCall is FunctionCallContent fc ? fc.Name : request.ToolCall.CallId;
        var details = request.ToolCall is FunctionCallContent { Arguments: { Count: > 0 } args }
            ? JsonSerializer.Serialize(args)
            : $"Идентификатор вызова: {request.ToolCall.CallId}";

        var (item, decisionTask) = ChatMessageItem.CreateApprovalRequest(toolName, details);
        this.dispatch(() => this.AddMessage(item));
        return decisionTask;
    }

    private async Task<bool> HandleSlashCommandAsync(string input)
    {
        if (this.runtime is null)
        {
            return false;
        }

        var space = input.IndexOf(' ');
        var cmd = (space < 0 ? input : input[..space]).ToLowerInvariant();
        var arg = space < 0 ? string.Empty : input[(space + 1)..].Trim();

        switch (cmd)
        {
            case "/help":
                this.AddMessage(new ChatMessageItem(
                    ChatMessageKind.System,
                    "Команды и горячие клавиши",
                    "Alt+D — голосовой ввод (старт/стоп диктовки)\n"
                    + "Ctrl+P / Ctrl+M — быстрый выбор AI-модели\n"
                    + "Ctrl+B — свернуть/развернуть Drawer Menu\n"
                    + "Ctrl+N — новая чистая сессия\n"
                    + "/model [имя] — переключить модель\n"
                    + "/thinking [off|low|medium|high|extrahigh|show|hide] — рассуждения модели\n"
                    + "/voice [status|devices|mic|models|model] — управление голосовым вводом\n"
                    + "/mcp [reload | add <имя> stdio|http ... | remove <имя>] — управление MCP-серверами\n"
                    + "/skills и /skill <имя> [задача] — список и запуск скиллов\n"
                    + "/<имя графа> <задача> — запуск графа из раздела «Агенты»\n"
                    + (this.runtime.Settings.Workflow.Enabled ? WorkflowConsole.Help + "\n" : string.Empty)
                    + "/context [compact|tools|flows|reset-limit] — детализация промпта, координатор и компакция\n"
                    + "/details [имя|full|commands|all|history|db] — детализация сессий\n"
                    + "/logs [copy|open] — пути к логам Serilog и последний отчёт об ошибке\n"
                    + "/archive — архивировать все чаты\n"
                    + "/clear — начать новую чистую сессию\n"
                    + "/exit — выйти из приложения"));
                return true;

            case "/model":
                if (string.IsNullOrWhiteSpace(arg))
                {
                    this.ModelPickerRequested?.Invoke();
                }
                else
                {
                    try
                    {
                        var switched = this.runtime.SwitchModelByQuery(arg);
                        if (switched is null)
                        {
                            this.AddMessage(new ChatMessageItem(ChatMessageKind.System, "Модель не найдена", $"Модель «{arg}» не найдена. Нажмите Ctrl+P / Ctrl+M для списка."));
                        }
                        else
                        {
                            this.AddMessage(new ChatMessageItem(
                                ChatMessageKind.System,
                                "Модель переключена",
                                $"✓ {switched.Name}/{switched.Connection.Model}"
                                + (switched.ContextLimit is { } cw ? $" (контекст {StatusBar.FormatTokens(cw)})" : string.Empty)));
                            this.RuntimeStateChanged?.Invoke();
                        }
                    }
                    catch (Exception ex)
                    {
                        var report = this.runtime.RecordError(ex, "SwitchModel", new Dictionary<string, string?> { ["Query"] = arg });
                        this.AddMessage(new ChatMessageItem(ChatMessageKind.Error, "Ошибка переключения модели", $"{ex.Message} [{report.ErrorId}]", isError: true));
                    }
                }

                return true;

            case "/thinking":
                if (string.IsNullOrWhiteSpace(arg))
                {
                    var effort = this.runtime.CurrentReasoning?.Effort?.ToString() ?? "выкл";
                    this.AddMessage(new ChatMessageItem(
                        ChatMessageKind.System,
                        "Рассуждения (Thinking)",
                        $"Режим: {effort}, отображение: {(this.runtime.ShowThinking ? "вкл" : "скрыто")}.\nИспользование: /thinking on|off|low|medium|high|extrahigh|show|hide"));
                }
                else if (arg.Equals("hide", StringComparison.OrdinalIgnoreCase))
                {
                    this.runtime.ShowThinking = false;
                    this.AddMessage(new ChatMessageItem(ChatMessageKind.System, "Рассуждения", "Отображение рассуждений скрыто (/thinking show — вернуть)."));
                    this.RuntimeStateChanged?.Invoke();
                }
                else if (arg.Equals("show", StringComparison.OrdinalIgnoreCase))
                {
                    this.runtime.ShowThinking = true;
                    this.AddMessage(new ChatMessageItem(ChatMessageKind.System, "Рассуждения", "Отображение рассуждений включено."));
                    this.RuntimeStateChanged?.Invoke();
                }
                else
                {
                    try
                    {
                        var parsed = this.runtime.SetReasoning(arg);
                        this.AddMessage(new ChatMessageItem(
                            ChatMessageKind.System,
                            "Рассуждения",
                            parsed is not null
                                ? $"✓ Режим рассуждений включён: {parsed.Effort}"
                                : "Режим рассуждений отключён."));
                        this.RuntimeStateChanged?.Invoke();
                    }
                    catch (ArgumentException ex)
                    {
                        this.AddMessage(new ChatMessageItem(ChatMessageKind.Error, "Неверный уровень", ex.Message, isError: true));
                    }
                }

                return true;

            case "/voice":
                await this.HandleVoiceSlashCommandAsync(arg);
                return true;

            case "/mcp":
                await this.HandleMcpSlashCommandAsync(arg);
                return true;

            case "/skills":
                if (arg.StartsWith("install", StringComparison.OrdinalIgnoreCase))
                {
                    await this.HandleSkillsInstallSlashCommandAsync(arg["install".Length..].Trim());
                    return true;
                }

                var skills = this.runtime.Skills.Skills;
                if (skills.Count == 0)
                {
                    this.AddMessage(new ChatMessageItem(
                        ChatMessageKind.System,
                        "Скиллы",
                        "Скиллы не найдены. Установите их командой /skills install <github-url|папка> или в разделе «Скиллы»."));
                }
                else
                {
                    var sbSkills = new StringBuilder();
                    foreach (var sk in skills)
                    {
                        var cat = !string.IsNullOrWhiteSpace(sk.Category) ? $" [{sk.Category}]" : string.Empty;
                        sbSkills.AppendLine($"/{sk.Name}{cat} — {sk.Description}");
                    }

                    this.AddMessage(new ChatMessageItem(ChatMessageKind.System, $"Скиллы ({skills.Count})", sbSkills.ToString().TrimEnd()));
                }

                return true;

            case "/skill":
                if (string.IsNullOrWhiteSpace(arg))
                {
                    this.AddMessage(new ChatMessageItem(ChatMessageKind.System, "Скилл", "Укажите имя скилла: /skill <имя> [задача]"));
                    return true;
                }

                var sp = arg.IndexOf(' ');
                var skillName = sp < 0 ? arg : arg[..sp];
                var skillTask = sp < 0 ? string.Empty : arg[(sp + 1)..].Trim();
                await this.RunSkillAsync(skillName, skillTask);
                return true;

            case "/context":
                if (arg.Equals("compact", StringComparison.OrdinalIgnoreCase))
                {
                    var compactResult = this.runtime.CompactCurrentContext();
                    this.AddMessage(new ChatMessageItem(ChatMessageKind.System, "Компактификация контекста", compactResult));
                    this.RuntimeStateChanged?.Invoke();
                    return true;
                }

                if (arg.Equals("tools", StringComparison.OrdinalIgnoreCase))
                {
                    var snap = this.runtime.ToolCatalog.GetSnapshot();
                    var sbTools = new StringBuilder();
                    sbTools.AppendLine(string.Create(
                        CultureInfo.InvariantCulture,
                        $"Режим каталога MCP: {(snap.IsOnDemandMode ? "on-demand (отложенная загрузка)" : "прямой")}"));
                    sbTools.AppendLine(string.Create(
                        CultureInfo.InvariantCulture,
                        $"Всего внешних инструментов: {snap.TotalExternalTools} (≈{snap.TotalExternalTokens:N0} ток.)"));
                    sbTools.AppendLine(string.Create(
                        CultureInfo.InvariantCulture,
                        $"Активно сейчас: {snap.ActiveExternalTools} (≈{snap.ActiveExternalTokens:N0} ток.), экономия: ≈{snap.SavedTokens:N0} ток."));
                    if (snap.ActiveToolNames.Count > 0)
                    {
                        sbTools.AppendLine($"Активные: {string.Join(", ", snap.ActiveToolNames)}");
                    }

                    if (snap.Servers.Count > 0)
                    {
                        sbTools.AppendLine("По серверам:");
                        foreach (var (serverName, toolCount, estTokens) in snap.Servers)
                        {
                            sbTools.AppendLine(string.Create(
                                CultureInfo.InvariantCulture,
                                $"  • {serverName}: {toolCount} инстр. (≈{estTokens:N0} ток.)"));
                        }
                    }

                    this.AddMessage(new ChatMessageItem(ChatMessageKind.System, "Каталог MCP-инструментов", sbTools.ToString().TrimEnd()));
                    return true;
                }

                if (arg.Equals("flows", StringComparison.OrdinalIgnoreCase))
                {
                    this.AddMessage(new ChatMessageItem(ChatMessageKind.System, "Координатор потоков LLM", this.runtime.Coordinator.FormatStatusReport()));
                    return true;
                }

                if (arg.Equals("reset-limit", StringComparison.OrdinalIgnoreCase))
                {
                    var profile = this.runtime.CurrentSelection.ToEndpointProfile();
                    var cleared = this.runtime.Coordinator.BudgetManager.ResetLearnedPrefillLimit(profile.EndpointKey, profile.ModelId);
                    this.AddMessage(new ChatMessageItem(
                        ChatMessageKind.System,
                        "Лимит prefill",
                        cleared
                            ? $"Адаптивный потолок prefill сброшен для {profile.ModelId}."
                            : $"Для {profile.ModelId} адаптивный потолок prefill не был установлен."));
                    return true;
                }

                var usage = this.runtime.GetCurrentUsage();
                var sbCtx = new StringBuilder();
                sbCtx.AppendLine($"Модель: {this.runtime.CurrentSelection.Name}/{this.runtime.CurrentSelection.Connection.Model}");
                sbCtx.AppendLine($"Сессия: {(this.runtime.Session is FreehandSession fs ? fs.Directory : "HarnessAgent (in-memory)")}");
                sbCtx.AppendLine(usage is not null
                    ? $"Токены: контекст {usage.ContextTokens:N0}{(usage.ContextWindow is { } ctxWindow ? $" / {ctxWindow:N0}" : "")}, "
                        + $"всего in {usage.InputTokens:N0} (cache {usage.CachedTokens:N0}), out {usage.OutputTokens:N0}, ходов {usage.Turn}"
                    : "Токены: ходов ещё не было.");

                if (this.runtime.Coordinator.LastPromptBreakdown is { } lastBreakdown)
                {
                    sbCtx.AppendLine();
                    sbCtx.AppendLine("Детализация последнего промпта:");
                    sbCtx.AppendLine(lastBreakdown.FormatDetailedReport());
                }

                sbCtx.AppendLine();
                sbCtx.AppendLine(this.runtime.Coordinator.FormatStatusReport());
                sbCtx.AppendLine("Подкоманды: /context compact | /context tools | /context flows | /context reset-limit");
                this.AddMessage(new ChatMessageItem(ChatMessageKind.System, "Контекст, промпт и координатор", sbCtx.ToString().TrimEnd()));
                return true;

            case "/details":
                this.ShowDetailsSlashCommand(arg);
                return true;

            case "/logs":
                await this.HandleLogsSlashCommandAsync(arg);
                return true;

            case "/archive":
                if (this.ArchiveAllHandler is not null)
                {
                    await this.ArchiveAllHandler();
                }
                else
                {
                    var count = await this.runtime.ArchiveAllChatSessionsAsync();
                    this.OnAllChatsArchived(count, this.runtime);
                    this.RuntimeStateChanged?.Invoke();
                }

                return true;

            case "/clear":
                await this.ResetSessionAsync();
                return true;

            default:
                var candidate = cmd[1..];
                if (this.runtime.Skills.TryGet(candidate, out _))
                {
                    await this.RunSkillAsync(candidate, arg);
                    return true;
                }

                // Графы читаются с диска в момент команды; доверие и схему проверяет сам запуск — тот же, что у кнопки «Запустить».
                if (WorkflowGraphStore.Discover(this.runtime.WorkingDirectory, this.runtime.HomeDirectory)
                    .FirstOrDefault(g => g.Name.Equals(candidate, StringComparison.OrdinalIgnoreCase)) is { } graph)
                {
                    if (arg.Length == 0)
                    {
                        this.AddMessage(new ChatMessageItem(ChatMessageKind.System, $"Граф {graph.Name}", $"Укажите задачу: /{graph.Name} <задача>"));
                        return true;
                    }

                    await this.RunGraphAsync(graph, AgentStore.Discover(this.runtime.WorkingDirectory, this.runtime.HomeDirectory), arg);
                    return true;
                }

                this.AddMessage(new ChatMessageItem(
                    ChatMessageKind.System,
                    "Неизвестная команда",
                    $"Неизвестная команда «{cmd}». Введите /help для списка команд."));
                return true;
        }
    }

    private async Task HandleSkillsInstallSlashCommandAsync(string arg)
    {
        if (this.runtime is null)
        {
            return;
        }

        var parts = SplitCommandTokens(arg);
        var target = SkillInstallTarget.System;
        var cursor = 0;
        if (cursor < parts.Count && parts[cursor].Equals("--project", StringComparison.OrdinalIgnoreCase))
        {
            target = SkillInstallTarget.Project;
            cursor++;
        }
        else if (cursor < parts.Count && parts[cursor].Equals("--system", StringComparison.OrdinalIgnoreCase))
        {
            target = SkillInstallTarget.System;
            cursor++;
        }

        var source = cursor < parts.Count ? string.Join(' ', parts.Skip(cursor)) : string.Empty;
        if (string.IsNullOrWhiteSpace(source))
        {
            this.AddMessage(new ChatMessageItem(
                ChatMessageKind.System,
                "Установка скиллов",
                "Использование:\n"
                + "  /skills install <github-url|owner/repo|путь-к-папке>\n"
                + "  /skills install --project <github-url|owner/repo|путь-к-папке>\n"
                + "Также можно выбрать и установить скиллы визуально в разделе «Скиллы» → «Установить скиллы…»."));
            return;
        }

        try
        {
            using var discovery = await this.runtime.DiscoverSkillsFromSourceAsync(source, target);
            if (discovery.Candidates.Count == 0)
            {
                this.AddMessage(new ChatMessageItem(
                    ChatMessageKind.System,
                    "Установка скиллов",
                    $"В источнике «{discovery.SourceLabel}» скиллы (SKILL.md) не найдены."));
                return;
            }

            var result = this.runtime.InstallSkills(discovery.Candidates, target, overwriteExisting: true);
            this.RuntimeStateChanged?.Invoke();

            var lines = new StringBuilder();
            lines.AppendLine($"Источник: {discovery.SourceLabel}");
            lines.AppendLine($"Папка установки: {result.TargetDirectory}");
            if (result.InstalledNames.Count > 0)
            {
                lines.AppendLine($"✓ Установлено ({result.InstalledNames.Count}): {string.Join(", ", result.InstalledNames)}");
            }

            if (result.UpdatedNames.Count > 0)
            {
                lines.AppendLine($"↻ Обновлено ({result.UpdatedNames.Count}): {string.Join(", ", result.UpdatedNames)}");
            }

            if (result.SkippedNames.Count > 0)
            {
                lines.AppendLine($"• Пропущено ({result.SkippedNames.Count}): {string.Join(", ", result.SkippedNames)}");
            }

            this.AddMessage(new ChatMessageItem(ChatMessageKind.System, "Скиллы установлены", lines.ToString().TrimEnd()));
        }
        catch (Exception ex)
        {
            var report = this.runtime.RecordError(ex, "InstallSkills", new Dictionary<string, string?> { ["Source"] = source });
            this.AddMessage(new ChatMessageItem(ChatMessageKind.Error, "Ошибка установки скиллов", $"{ex.Message} [{report.ErrorId}]", isError: true));
        }
    }

    private async Task HandleMcpSlashCommandAsync(string arg)
    {
        if (this.runtime is null)
        {
            return;
        }

        var parts = SplitCommandTokens(arg);
        var sub = parts.Count == 0 ? string.Empty : parts[0].ToLowerInvariant();

        if (sub == "add")
        {
            var scope = McpConfigScope.Global;
            var cursor = 1;
            if (cursor < parts.Count && parts[cursor].Equals("--project", StringComparison.OrdinalIgnoreCase))
            {
                scope = McpConfigScope.Project;
                cursor++;
            }
            else if (cursor < parts.Count && parts[cursor].Equals("--global", StringComparison.OrdinalIgnoreCase))
            {
                scope = McpConfigScope.Global;
                cursor++;
            }

            if (parts.Count - cursor < 3)
            {
                this.AddMessage(new ChatMessageItem(
                    ChatMessageKind.System,
                    "Добавление MCP",
                    "Использование:\n"
                    + "  /mcp add [--project] <имя> stdio <команда> [аргументы…]\n"
                    + "  /mcp add [--project] <имя> http <url>\n"
                    + "Также можно добавить сервер через вкладку «MCP» → «+ Добавить MCP» или «Импорт JSON»."));
                return;
            }

            var name = parts[cursor];
            var transport = parts[cursor + 1].ToLowerInvariant();
            var settings = new McpServerSettings();
            if (transport is "http" or "sse" or "streamable-http")
            {
                settings.Transport = "http";
                settings.Url = parts[cursor + 2];
            }
            else if (transport == "stdio")
            {
                settings.Transport = "stdio";
                settings.Command = parts[cursor + 2];
                for (var i = cursor + 3; i < parts.Count; i++)
                {
                    settings.Args.Add(parts[i]);
                }
            }
            else
            {
                this.AddMessage(new ChatMessageItem(
                    ChatMessageKind.Error,
                    "Неизвестный транспорт MCP",
                    $"Ожидается stdio или http, получено «{transport}».",
                    isError: true));
                return;
            }

            try
            {
                this.ActivityChanged?.Invoke($"Подключение MCP «{name}»…");
                await this.runtime.SaveCustomMcpServerAsync(name, settings, scope);
                this.ActivityChanged?.Invoke("Готов");
                this.RuntimeStateChanged?.Invoke();

                var scopeLabel = scope == McpConfigScope.Project ? ".mcp.json проекта" : "~/.freehand/mcp.json";
                var status = this.runtime.Mcp.Statuses.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                var details = status switch
                {
                    { Connected: true } => $"✓ Сервер «{name}» сохранён в {scopeLabel} и подключён ({status.ToolNames.Count} инстр.): {string.Join(", ", status.ToolNames)}",
                    { Connected: false } => $"Сервер «{name}» сохранён в {scopeLabel}, но не подключён: {status.Error}",
                    _ => $"✓ Сервер «{name}» сохранён в {scopeLabel}.",
                };
                this.AddMessage(new ChatMessageItem(ChatMessageKind.System, "MCP-сервер добавлен", details));
            }
            catch (Exception ex)
            {
                this.ActivityChanged?.Invoke("Готов");
                var report = this.runtime.RecordError(ex, "AddMcpServer", new Dictionary<string, string?> { ["ServerName"] = name });
                this.AddMessage(new ChatMessageItem(ChatMessageKind.Error, "Ошибка добавления MCP", $"{ex.Message} [{report.ErrorId}]", isError: true));
            }

            return;
        }

        if (sub is "remove" or "rm" or "del" or "delete")
        {
            if (parts.Count < 2)
            {
                this.AddMessage(new ChatMessageItem(ChatMessageKind.System, "Удаление MCP", "Использование: /mcp remove <имя>"));
                return;
            }

            var name = parts[1];
            this.ActivityChanged?.Invoke($"Удаление MCP «{name}»…");
            var removedProject = await this.runtime.DeleteCustomMcpServerAsync(name, McpConfigScope.Project);
            var removedGlobal = !removedProject && await this.runtime.DeleteCustomMcpServerAsync(name, McpConfigScope.Global);
            this.ActivityChanged?.Invoke("Готов");
            this.RuntimeStateChanged?.Invoke();

            if (removedProject || removedGlobal)
            {
                var where = removedProject ? ".mcp.json проекта" : "~/.freehand/mcp.json";
                this.AddMessage(new ChatMessageItem(ChatMessageKind.System, "MCP-сервер удалён", $"✓ Сервер «{name}» удалён из {where}."));
            }
            else
            {
                this.AddMessage(new ChatMessageItem(ChatMessageKind.System, "MCP-сервер не найден", $"Кастомный сервер «{name}» не найден в mcp.json / .mcp.json."));
            }

            return;
        }

        if (sub == "reload")
        {
            this.ActivityChanged?.Invoke("Подключение MCP…");
            await this.runtime.ReloadMcpAsync();
            this.ActivityChanged?.Invoke("Готов");
            this.RuntimeStateChanged?.Invoke();
        }

        var sbMcp = new StringBuilder();
        if (this.runtime.Mcp.Statuses.Count == 0)
        {
            sbMcp.Append("MCP-серверы не настроены. Добавьте сервер командой /mcp add <имя> stdio|http ... или в разделе «MCP».");
        }
        else
        {
            sbMcp.AppendLine($"Подключено: {this.runtime.Mcp.ConnectedCount}/{this.runtime.Mcp.Statuses.Count} ({this.runtime.Mcp.Tools.Count} инстр.)");
            foreach (var s in this.runtime.Mcp.Statuses)
            {
                sbMcp.AppendLine(s.Connected
                    ? $"● {s.Name} ({s.Transport}, {s.ToolNames.Count} инстр.): {string.Join(", ", s.ToolNames)}"
                    : $"○ {s.Name} ({s.Transport}) — {s.Error}");
            }
        }

        this.AddMessage(new ChatMessageItem(ChatMessageKind.System, "MCP-серверы", sbMcp.ToString().TrimEnd()));
    }

    private static List<string> SplitCommandTokens(string input)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;
        char quoteChar = '\0';

        foreach (var ch in input)
        {
            if (inQuotes)
            {
                if (ch == quoteChar)
                {
                    inQuotes = false;
                }
                else
                {
                    current.Append(ch);
                }
            }
            else if (ch is '"' or '\'')
            {
                inQuotes = true;
                quoteChar = ch;
            }
            else if (char.IsWhiteSpace(ch))
            {
                if (current.Length > 0)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                }
            }
            else
            {
                current.Append(ch);
            }
        }

        if (current.Length > 0)
        {
            tokens.Add(current.ToString());
        }

        return tokens;
    }

    private async Task HandleLogsSlashCommandAsync(string arg)
    {
        if (this.runtime is null)
        {
            return;
        }

        var sub = arg.Trim().ToLowerInvariant();
        if (sub == "open")
        {
            LocalFilePathService.OpenInExplorer(this.runtime.LogsDirectory);
            this.AddMessage(new ChatMessageItem(
                ChatMessageKind.System,
                "Папка логов",
                $"Открыта папка логов: {this.runtime.LogsDirectory}"));
            return;
        }

        if (sub == "copy")
        {
            var latest = this.runtime.LastErrorReport;
            if (latest is null)
            {
                this.AddMessage(new ChatMessageItem(
                    ChatMessageKind.System,
                    "Отчёт об ошибке",
                    $"В текущей сессии ошибок не зафиксировано.\nФайл журнала ошибок: {this.runtime.ErrorLogFilePath}"));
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

            this.AddMessage(new ChatMessageItem(
                ChatMessageKind.System,
                "Отчёт скопирован",
                $"✓ Отчёт об ошибке [{latest.ErrorId}] скопирован в буфер обмена — можно сразу вставить и отправить."));
            return;
        }

        var sb = new StringBuilder();
        sb.AppendLine($"Папка логов: {this.runtime.LogsDirectory}");
        sb.AppendLine($"Журнал ошибок (подробный): {this.runtime.ErrorLogFilePath}");
        sb.AppendLine($"Основной журнал: {this.runtime.MainLogFilePath}");
        sb.AppendLine("Команды: /logs copy (скопировать последнюю ошибку) · /logs open (открыть папку логов)");
        if (this.runtime.LastErrorReport is { } report)
        {
            sb.AppendLine();
            sb.AppendLine(report.FormattedText);
        }
        else
        {
            sb.AppendLine("В текущей сессии ошибок пока не зафиксировано.");
        }

        this.AddMessage(new ChatMessageItem(ChatMessageKind.System, "Журналы Serilog", sb.ToString().TrimEnd()));
    }

    private void ShowDetailsSlashCommand(string arg)
    {
        if (this.runtime is null)
        {
            return;
        }

        var store = new SessionDetailsStore(this.runtime.DetailsDatabasePath);
        var words = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var command = words.Length == 0 ? string.Empty : words[0].ToLowerInvariant();
        if (command == "db")
        {
            this.AddMessage(new ChatMessageItem(ChatMessageKind.System, "База детализаций", store.DatabasePath));
            return;
        }

        if (command == "all")
        {
            var saved = 0;
            foreach (var (dir, next) in SessionDetails.ListSessions(this.runtime.SessionsRoot))
            {
                store.Save(SessionDetails.Analyze(dir, next, this.runtime.LogsDirectory, this.runtime.BuildToolServerMap()), DateTime.Now);
                saved++;
            }

            this.AddMessage(new ChatMessageItem(ChatMessageKind.System, "Индексация сессий", $"Сохранено сессий: {saved}. База: {store.DatabasePath}"));
            this.RuntimeStateChanged?.Invoke();
            return;
        }

        if (command == "history")
        {
            DateTime? from = words.Length > 1 && DateTime.TryParseExact(words[1], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var pf) ? pf : null;
            DateTime? to = words.Length > 2 && DateTime.TryParseExact(words[2], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var pt) ? pt.AddDays(1) : null;
            var lines = SessionDetails.RenderHistory(
                store.DatabasePath,
                from,
                to,
                store.History(from, to),
                store.ToolTotals(from, to),
                store.SkillTotals(from, to));
            this.AddMessage(new ChatMessageItem(ChatMessageKind.System, "История детализаций", string.Join('\n', lines)));
            return;
        }

        var includeDetails = command == "full";
        var commandsOnly = command is "commands" or "cmd";
        var requested = (includeDetails || commandsOnly)
            ? (words.Length > 1 ? words[1] : null)
            : (words.Length > 0 ? words[0] : null);
        var currentName = this.runtime.Session is FreehandSession fs ? Path.GetFileName(fs.Directory) : null;
        var found = SessionDetails.FindSession(this.runtime.SessionsRoot, currentName, requested);
        SessionReport? report = null;
        if (found is { } target)
        {
            report = SessionDetails.Analyze(target.Directory, target.NextName, this.runtime.LogsDirectory, this.runtime.BuildToolServerMap());
            store.Save(report, DateTime.Now);
        }
        else if (requested is not null)
        {
            report = store.Get(requested);
        }

        if (report is null)
        {
            this.AddMessage(new ChatMessageItem(ChatMessageKind.System, "Детализация", "Сессия не найдена. Откройте раздел «Сессии» в Drawer Menu."));
            return;
        }

        var rendered = commandsOnly ? SessionDetails.RenderCommands(report) : SessionDetails.Render(report, includeDetails);
        this.AddMessage(new ChatMessageItem(ChatMessageKind.System, $"Детализация {report.Name}", string.Join('\n', rendered)));
    }

    private async Task HandleVoiceSlashCommandAsync(string arg)
    {
        if (this.runtime?.Voice is not { } voice)
        {
            this.AddMessage(new ChatMessageItem(ChatMessageKind.System, "Голосовой ввод", "Голосовой ввод отключён или недоступен на этой платформе."));
            return;
        }

        var parts = arg.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var sub = parts.Length > 0 ? parts[0].ToLowerInvariant() : "status";
        var rest = parts.Length > 1 ? parts[1] : string.Empty;

        switch (sub)
        {
            case "status":
                var installed = voice.IsCurrentModelAvailable ? "установлена" : "не скачана";
                this.AddMessage(new ChatMessageItem(
                    ChatMessageKind.System,
                    "Голосовой ввод (Alt+D)",
                    $"Каталог моделей: {voice.ModelsRoot}\n"
                    + $"ASR-модель: {voice.CurrentModel.Id} ({installed})\n"
                    + $"Микрофон: {voice.CurrentMic?.FriendlyName ?? "(не найден)"}\n"
                    + "Подкоманды: /voice devices | /voice mic <номер|имя> | /voice models | /voice model <id>"));
                return;

            case "devices":
                var devices = voice.EnumerateMicrophones();
                var text = devices.Count == 0
                    ? "Активные микрофоны не найдены."
                    : string.Join('\n', devices.Select((d, i) => $"{(voice.CurrentMic?.Id == d.Id ? "●" : " ")} {i + 1}. {d.FriendlyName}"));
                this.AddMessage(new ChatMessageItem(ChatMessageKind.System, $"Микрофоны ({devices.Count})", text));
                return;

            case "mic":
                var selected = string.IsNullOrWhiteSpace(rest) ? null : voice.SelectMicrophone(rest);
                this.AddMessage(new ChatMessageItem(
                    ChatMessageKind.System,
                    "Микрофон",
                    selected is null ? $"Микрофон «{rest}» не найден." : $"✓ Выбран микрофон: {selected.FriendlyName}"));
                this.RuntimeStateChanged?.Invoke();
                return;

            case "models":
                var modelsText = string.Join('\n', ModelCatalog.All.Select(m =>
                    $"{(m.Id == voice.CurrentModel.Id ? "●" : " ")} {m.Id} — {m.DisplayName} [{(voice.IsModelInstalled(m) ? "установлена" : "не скачана")}]"));
                this.AddMessage(new ChatMessageItem(ChatMessageKind.System, "ASR-модели", modelsText));
                return;

            case "model":
                var target = string.IsNullOrWhiteSpace(rest) ? null : ModelCatalog.TryFind(rest);
                if (target is null)
                {
                    this.AddMessage(new ChatMessageItem(ChatMessageKind.System, "ASR-модель", $"Неизвестная ASR-модель «{rest}»."));
                    return;
                }

                this.IsDownloadingVoiceModel = true;
                this.VoiceDownloadPercent = 0;
                this.VoiceStatusText = $"Загрузка ASR {target.Id}…";
                try
                {
                    var progress = new Progress<DownloadProgress>(p =>
                    {
                        var pct = p.TotalBytes > 0 ? Math.Min(100, (int)(p.BytesDownloaded * 100 / p.TotalBytes)) : 0;
                        this.dispatch(() =>
                        {
                            this.VoiceDownloadPercent = pct;
                            this.VoiceStatusText = $"Загрузка ASR ({p.FileIndex + 1}/{p.FileCount}): {pct}%";
                        });
                    });
                    await voice.SwitchModelAsync(target, progress, CancellationToken.None);
                    this.AddMessage(new ChatMessageItem(ChatMessageKind.System, "ASR-модель", $"✓ Активная ASR-модель: {target.Id}"));
                    this.RuntimeStateChanged?.Invoke();
                }
                catch (Exception ex)
                {
                    var report = this.runtime.RecordError(ex, "SwitchVoiceModel", new Dictionary<string, string?> { ["ModelId"] = target.Id });
                    this.AddMessage(new ChatMessageItem(ChatMessageKind.Error, "Ошибка ASR", $"{ex.Message} [{report.ErrorId}]", isError: true));
                }
                finally
                {
                    this.IsDownloadingVoiceModel = false;
                }

                return;

            default:
                this.AddMessage(new ChatMessageItem(ChatMessageKind.System, "Голос", $"Неизвестная подкоманда «{sub}». Доступно: status, devices, mic, models, model."));
                return;
        }
    }

    private void CancelVoiceInput() => this.voiceCancellation?.Cancel();

    private void ToggleVoice(WorkflowCard? target = null)
    {
        if (this.IsRecordingVoice)
        {
            this.IsStoppingVoice = true;
            this.IsRecordingVoice = false;
            this.VoiceStatusText = "Распознавание…";
            this.voiceStopSignal?.TrySetResult(true);
            return;
        }

        if (this.voiceCancellation is not null || !this.ToggleVoiceCommand.CanExecute(target)) return;
        if (target is not null && (!target.IsActive || !(target.ShowAnswerEditor || target.ShowComment))) return;

        this.StopSpeech();
        this.activeVoiceTask = this.RunVoiceDictationAsync(target);
    }

    private async Task RunVoiceDictationAsync(WorkflowCard? target)
    {
        var host = this.runtime;
        if (host?.Voice is not { } voice) return;

        var selected = target?.SelectedAnswer;
        string ReadText() => target is null ? this.InputText : selected is null ? target.Comment : target.AnswerText;
        int ReadCaret() => target is null ? this.CaretIndex : selected is null ? target.CommentCaret : target.AnswerTextCaret;
        var original = ReadText();
        var cursor = Math.Clamp(ReadCaret(), 0, original.Length);
        var lastText = original;
        using var cancellation = new CancellationTokenSource();
        this.voiceCancellation = cancellation;
        var token = cancellation.Token;
        var stop = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        this.voiceStopSignal = stop;

        void WriteText(string value, int position)
        {
            if (token.IsCancellationRequested || ReadText() != lastText) return;
            lastText = value;
            if (target is null)
            {
                this.InputText = value;
                this.CaretIndex = position;
            }
            else if (selected is null)
            {
                target.Comment = value;
                target.CommentCaret = position;
            }
            else
            {
                target.AnswerText = value;
                target.AnswerTextCaret = position;
            }
        }

        void Insert(string text)
        {
            var (value, position) = FreehandRuntime.InsertVoiceText(original[..cursor], original[cursor..], text);
            WriteText(value, position);
        }

        void OnPreview(string text) => this.dispatch(() =>
        {
            if (ReferenceEquals(this.voiceCancellation, cancellation) && this.IsRecordingVoice) Insert(text);
        });

        void OnEditorChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (target is not { IsActive: true } ||
                (selected is null ? !target.ShowComment : !ReferenceEquals(selected, target.SelectedAnswer)))
                cancellation.Cancel();
        }

        if (target is not null) target.PropertyChanged += OnEditorChanged;
        voice.PreviewChanged += OnPreview;
        this.IsStartingVoice = true;
        var started = false;
        try
        {
            if (!voice.IsCurrentModelAvailable && !await this.DownloadCurrentVoiceModelAsync(token)) return;
            this.VoiceStatusText = "Подключение микрофона…";
            await voice.StartDictationAsync(token);
            started = true;
            token.ThrowIfCancellationRequested();
            this.IsRecordingVoice = true;
            this.IsStartingVoice = false;
            var clock = Stopwatch.StartNew();
            this.ActivityChanged?.Invoke("● Запись голоса…");

            while (!stop.Task.IsCompleted)
            {
                token.ThrowIfCancellationRequested();
                this.VoiceLevelPercent = Math.Clamp((voice.CurrentRmsDb + 60.0) / 60.0 * 100.0, 0.0, 100.0);
                this.VoiceStatusText = $"● Запись {clock.Elapsed:mm\\:ss} · Для остановки нажмите микрофон или Alt+D";
                await Task.WhenAny(stop.Task, Task.Delay(80, token));
            }

            token.ThrowIfCancellationRequested();
            this.ActivityChanged?.Invoke("Распознавание речи…");
            var finalText = await Task.Run(() => voice.StopDictationAsync());
            Insert(finalText);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (started) await voice.CancelDictationAsync();
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested) return;
            var report = host.RecordError(ex, "VoiceDictation");
            this.AddMessage(new ChatMessageItem(ChatMessageKind.Error, started ? "Ошибка голосового ввода" : "Ошибка микрофона",
                $"{ex.Message} [{report.ErrorId}]", isError: true));
            WriteText(original, cursor);
        }
        finally
        {
            if (target is not null) target.PropertyChanged -= OnEditorChanged;
            voice.PreviewChanged -= OnPreview;
            this.voiceStopSignal = null;
            this.voiceCancellation = null;
            this.IsStartingVoice = false;
            this.IsRecordingVoice = false;
            this.IsStoppingVoice = false;
            this.VoiceLevelPercent = 0;
            if (!this.IsBusy) this.ActivityChanged?.Invoke(this.ReadyStatus);
        }
    }

    private async Task<bool> DownloadCurrentVoiceModelAsync(CancellationToken token)
    {
        if (this.runtime?.Voice is not { } voice)
        {
            return false;
        }

        this.IsDownloadingVoiceModel = true;
        this.VoiceDownloadPercent = 0;
        this.VoiceStatusText = $"Скачивание ASR-модели {voice.CurrentModel.Id}…";
        try
        {
            var progress = new Progress<DownloadProgress>(p =>
            {
                var pct = p.TotalBytes > 0 ? Math.Min(100, (int)(p.BytesDownloaded * 100 / p.TotalBytes)) : 0;
                this.dispatch(() =>
                {
                    if (token.IsCancellationRequested || !this.IsDownloadingVoiceModel) return;
                    this.VoiceDownloadPercent = pct;
                    this.VoiceStatusText = $"Загрузка ASR ({p.FileIndex + 1}/{p.FileCount}): {pct}%";
                });
            });
            await voice.EnsureModelAvailableAsync(progress, token);
            token.ThrowIfCancellationRequested();
            this.AddMessage(new ChatMessageItem(ChatMessageKind.System, "Голос готов", $"✓ ASR-модель {voice.CurrentModel.Id} загружена."));
            this.RuntimeStateChanged?.Invoke();
            return true;
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested) return false;
            var report = this.runtime.RecordError(ex, "DownloadVoiceModel", new Dictionary<string, string?> { ["ModelId"] = voice.CurrentModel.Id });
            this.AddMessage(new ChatMessageItem(ChatMessageKind.Error, "Ошибка загрузки ASR", $"{ex.Message} [{report.ErrorId}]", isError: true));
            return false;
        }
        finally
        {
            this.IsDownloadingVoiceModel = false;
        }
    }

    private void ApplySuggestion(string? command)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            return;
        }

        this.InputText = command + " ";
        this.CaretIndex = this.InputText.Length;
    }

    private void UpdateSlashSuggestions()
    {
        this.SlashSuggestions.Clear();
        if (!this.inputText.StartsWith('/') || this.inputText.Contains(' ') || this.inputText.Contains('\n'))
        {
            this.OnPropertyChanged(nameof(this.HasSlashSuggestions));
            return;
        }

        IEnumerable<string> candidates = BuiltInSlashCommands;
        if (this.runtime is not null)
        {
            if (this.runtime.Settings.Workflow.Enabled)
            {
                candidates = candidates.Concat(WorkflowConsole.Commands);
            }

            candidates = candidates.Concat(this.runtime.Skills.Skills.Select(s => "/" + s.Name));
        }

        foreach (var match in candidates.Where(c => c.StartsWith(this.inputText, StringComparison.OrdinalIgnoreCase)).Take(8))
        {
            this.SlashSuggestions.Add(match);
        }

        this.OnPropertyChanged(nameof(this.HasSlashSuggestions));
    }

    private void AddMessage(ChatMessageItem item)
    {
        if (item.IsUser || item.IsAssistant) this.StopSpeech();
        this.Messages.Add(item);
        this.ScrollToBottomRequested?.Invoke();
    }
}
