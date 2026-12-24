using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Freehand.Agents.Host;
using Freehand.Core.Workflows;

namespace Freehand.Agents.Avalonia.Models;

/// <summary>Тип элемента в ленте чата.</summary>
public enum ChatMessageKind
{
    /// <summary>Сообщение пользователя.</summary>
    User,

    /// <summary>Ответ ассистента.</summary>
    Assistant,

    /// <summary>Блок рассуждений модели (Thinking).</summary>
    Thinking,

    /// <summary>Выполнение команды оболочки.</summary>
    Command,

    /// <summary>Вызов инструмента (MCP / встроенного).</summary>
    Tool,

    /// <summary>Событие хука AGENT-HOOKS-0.1.</summary>
    Hook,

    /// <summary>Системное сообщение или вывод slash-команды.</summary>
    System,

    /// <summary>Ошибка выполнения.</summary>
    Error,

    /// <summary>Интерактивный запрос подтверждения вызова инструмента.</summary>
    ToolApproval,

    /// <summary>Текущий вопрос или результат этапа. Не является разрешением вызова инструмента.</summary>
    Workflow,
}

/// <summary>Элемент ленты диалога с агентом.</summary>
public sealed class ChatMessageItem : ObservableObject
{
    private string title;
    private string body;
    private string? meta;
    private bool isError;
    private bool isExpanded;
    private bool isSpeaking;
    private string? speechError;
    private bool isApprovalPending;
    private string? approvalDecisionText;
    private TaskCompletionSource<bool>? approvalCompletion;

    /// <summary>Создаёт элемент ленты диалога.</summary>
    public ChatMessageItem(
        ChatMessageKind kind,
        string title,
        string body,
        string? meta = null,
        bool isError = false,
        bool isExpanded = false)
    {
        this.Kind = kind;
        this.Timestamp = DateTime.Now.ToString("HH:mm:ss");
        this.title = title;
        this.body = body;
        this.meta = meta;
        this.isError = isError;
        this.isExpanded = isExpanded || kind == ChatMessageKind.Workflow;
        this.ApproveCommand = new RelayCommand(() => this.ResolveApproval(true), () => this.IsApprovalPending);
        this.RejectCommand = new RelayCommand(() => this.ResolveApproval(false), () => this.IsApprovalPending);
    }

    /// <summary>Тип элемента.</summary>
    public ChatMessageKind Kind { get; }

    /// <summary>Время появления сообщения.</summary>
    public string Timestamp { get; init; }

    /// <summary>Заголовок карточки.</summary>
    public string Title
    {
        get => this.title;
        set => this.SetProperty(ref this.title, value);
    }

    /// <summary>Основной текст элемента.</summary>
    public string Body
    {
        get => this.body;
        set
        {
            if (this.SetProperty(ref this.body, value))
            {
                this.OnPropertyChanged(nameof(this.AssistantMarkdown));
                this.OnPropertyChanged(nameof(this.PlainText));
                this.OnPropertyChanged(nameof(this.HasSpeech));
            }
        }
    }

    public bool ShowsMarkdown => this.IsAssistant || this.IsWorkflow;
    public bool ShowsDetails => this.IsCommand || this.IsTool || this.IsThinking || this.IsHook || this.IsToolApproval;
    public bool ShowsPlainText => this.IsUser || this.IsSystem || this.IsErrorKind;
    public string AssistantMarkdown => this.ShowsMarkdown ? this.Body : string.Empty;
    public string PlainText => this.ShowsPlainText ? this.Body : string.Empty;
    public bool CanCollapse => this.IsThinking || this.IsWorkflow;
    public bool ShowContent => !this.CanCollapse || this.IsExpanded;
    public string ExpandLabel => this.IsExpanded ? "Свернуть" : "Развернуть";

    public string? SpeechText => this.IsAssistant ? this.Body : this.Workflow?.Snapshot.SpeechText;
    public bool HasSpeech => !string.IsNullOrWhiteSpace(this.SpeechText);
    public string SpeechLabel => this.IsSpeaking ? "Остановить звук" : "Озвучить";
    public bool IsSpeaking
    {
        get => this.isSpeaking;
        internal set
        {
            if (this.SetProperty(ref this.isSpeaking, value))
            {
                this.OnPropertyChanged(nameof(this.SpeechLabel));
            }
        }
    }

    public string? SpeechError
    {
        get => this.speechError;
        internal set => this.SetProperty(ref this.speechError, value);
    }

    /// <summary>Дополнительные сведения (exit code, длительность, описание).</summary>
    public string? Meta
    {
        get => this.meta;
        set
        {
            if (this.SetProperty(ref this.meta, value))
            {
                this.OnPropertyChanged(nameof(this.HasMeta));
            }
        }
    }

    /// <summary>Есть ли дополнительные сведения.</summary>
    public bool HasMeta => !string.IsNullOrWhiteSpace(this.meta);

    /// <summary>Является ли элемент ошибкой.</summary>
    public bool IsError
    {
        get => this.isError;
        set => this.SetProperty(ref this.isError, value);
    }

    /// <summary>Развёрнут ли блок рассуждений.</summary>
    public bool IsExpanded
    {
        get => this.isExpanded;
        set
        {
            if (this.SetProperty(ref this.isExpanded, value))
            {
                this.OnPropertyChanged(nameof(this.ShowContent));
                this.OnPropertyChanged(nameof(this.ExpandLabel));
            }
        }
    }

    /// <summary>Ожидает ли запрос подтверждения решения пользователя.</summary>
    public bool IsApprovalPending
    {
        get => this.isApprovalPending;
        private set
        {
            if (this.SetProperty(ref this.isApprovalPending, value))
            {
                this.ApproveCommand.NotifyCanExecuteChanged();
                this.RejectCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>Текст принятого решения по запросу подтверждения.</summary>
    public string? ApprovalDecisionText
    {
        get => this.approvalDecisionText;
        private set => this.SetProperty(ref this.approvalDecisionText, value);
    }

    /// <summary>Команда разрешения вызова инструмента.</summary>
    public RelayCommand ApproveCommand { get; }

    /// <summary>Команда отклонения вызова инструмента.</summary>
    public RelayCommand RejectCommand { get; }

    /// <summary>Признаки типа для удобной привязки в XAML без конвертеров.</summary>
    public bool IsUser => this.Kind == ChatMessageKind.User;
    public bool IsAssistant => this.Kind == ChatMessageKind.Assistant;
    public bool IsThinking => this.Kind == ChatMessageKind.Thinking;
    public bool IsCommand => this.Kind == ChatMessageKind.Command;
    public bool IsTool => this.Kind == ChatMessageKind.Tool;
    public bool IsHook => this.Kind == ChatMessageKind.Hook;
    public bool IsSystem => this.Kind == ChatMessageKind.System;
    public bool IsErrorKind => this.Kind == ChatMessageKind.Error;
    public bool IsToolApproval => this.Kind == ChatMessageKind.ToolApproval;
    public WorkflowCard? Workflow { get; init; }
    public bool IsWorkflow => this.Workflow is not null;

    /// <summary>Создаёт карточку запроса подтверждения и возвращает <see cref="Task{TResult}"/> с решением пользователя.</summary>
    public static (ChatMessageItem Item, Task<bool> Decision) CreateApprovalRequest(string toolName, string details)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var item = new ChatMessageItem(
            ChatMessageKind.ToolApproval,
            $"Подтверждение инструмента: {toolName}",
            details)
        {
            approvalCompletion = tcs,
            IsApprovalPending = true,
        };
        return (item, tcs.Task);
    }

    /// <summary>Принимает решение по подтверждению инструмента.</summary>
    public void ResolveApproval(bool approved)
    {
        if (!this.isApprovalPending)
        {
            return;
        }

        this.IsApprovalPending = false;
        this.ApprovalDecisionText = approved ? "✓ Разрешено пользователем" : "✗ Отклонено пользователем";
        this.approvalCompletion?.TrySetResult(approved);
    }
}

/// <summary>Действия относятся к конкретной версии вопроса. Прошлые карточки доступны для чтения.</summary>
public sealed class WorkflowCard : ObservableObject
{
    private readonly Func<string, Task> send;
    private bool active;
    private bool showComment;
    private string comment = string.Empty;
    private int returnIndex;
    private WorkflowAnswer? selectedAnswer;
    private string answerText = string.Empty;

    public WorkflowCard(WorkflowSnapshot snapshot, Func<string, Task> send)
    {
        this.Snapshot = snapshot;
        this.send = send;
        this.active = !snapshot.Completed;
        this.Actions = snapshot.Options.Select(choice => new WorkflowAction(
            choice.Label, choice.Command, new AsyncRelayCommand(() => this.ChooseAsync(choice.Command), () => this.IsActive))).ToList();
        if (snapshot.StageNumber > 0 && this.Actions.Any(a => a.Command.Trim() == "/return"))
        {
            this.ReturnStages = Enumerable.Range(1, snapshot.StageNumber)
                .Select(number => $"{number}. {StagePolicy.At(number).Name}").ToList();
            this.returnIndex = StagePolicy.At(snapshot.StageNumber).Author - 1;
        }

        this.ReturnCommand = new AsyncRelayCommand(
            () => this.CanReturn()
                ? this.send(this.ReturnStages.Count == 0
                    ? "/return " + this.Comment.Trim()
                    : $"/return {this.ReturnIndex + 1} {this.Comment.Trim()}")
                : Task.CompletedTask,
            this.CanReturn);
        this.CancelCommentCommand = new RelayCommand(() => this.ShowComment = false);
        this.SaveAnswerCommand = new AsyncRelayCommand(
            () => this.CanSaveAnswer()
                ? this.send($"/edit {this.SelectedAnswer!.Key} {this.AnswerText.Trim()}")
                : Task.CompletedTask,
            this.CanSaveAnswer);
        this.CancelEditCommand = new RelayCommand(() => this.SelectedAnswer = null);
    }

    public WorkflowSnapshot Snapshot { get; }
    public string Text => this.Snapshot.DisplayText ?? this.Snapshot.Text;
    public string RoleLabel => this.Snapshot.Role switch
    {
        "planner" => "Планировщик",
        "interviewer" => "Интервьюер",
        "researcher" => "Исследователь",
        "specifier" => "Автор спецификации",
        "verifier" => "Проверяющий",
        "coder" => "Разработчик",
        "workflow" => "Управление задачами",
        _ => this.Snapshot.Role,
    };
    public IReadOnlyList<WorkflowAction> Actions { get; }
    public IAsyncRelayCommand ReturnCommand { get; }
    public IRelayCommand CancelCommentCommand { get; }
    public IAsyncRelayCommand SaveAnswerCommand { get; }
    public IRelayCommand CancelEditCommand { get; }
    public int AnswerTextCaret { get; set => this.SetProperty(ref field, value); }
    public int CommentCaret { get; set => this.SetProperty(ref field, value); }
    public WorkflowCard? ActiveEditor => this.IsActive ? this : null;
    public bool ShowAnswerEditor => this.SelectedAnswer is not null;
    public IReadOnlyList<WorkflowAction>? VisibleActions => this.ShowActions ? this.Actions : null;
    public bool ShowActions => this.IsActive && !this.ShowComment && !this.ShowAnswerEditor;
    public IReadOnlyList<string> ReturnStages { get; } = [];
    public bool HasReturnStages => this.ReturnStages.Count > 0;

    public int ReturnIndex
    {
        get => this.returnIndex;
        set
        {
            if (this.SetProperty(ref this.returnIndex, value))
            {
                this.ReturnCommand.NotifyCanExecuteChanged();
            }
        }
    }

    private bool CanReturn() => this.IsActive && this.ShowComment && !string.IsNullOrWhiteSpace(this.Comment)
        && (!this.HasReturnStages || (this.ReturnIndex >= 0 && this.ReturnIndex < this.ReturnStages.Count));

    public WorkflowAnswer? SelectedAnswer
    {
        get => this.selectedAnswer;
        set
        {
            if (this.SetProperty(ref this.selectedAnswer, value))
            {
                this.AnswerText = value?.Value ?? string.Empty;
                this.OnPropertyChanged(nameof(this.ShowAnswerEditor));
                this.OnPropertyChanged(nameof(this.ShowActions));
                this.OnPropertyChanged(nameof(this.VisibleActions));
                this.SaveAnswerCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string AnswerText
    {
        get => this.answerText;
        set
        {
            if (this.SetProperty(ref this.answerText, value))
            {
                this.SaveAnswerCommand.NotifyCanExecuteChanged();
            }
        }
    }

    private bool CanSaveAnswer() => this.IsActive && this.SelectedAnswer is { } answer
        && !string.IsNullOrWhiteSpace(this.AnswerText) && this.AnswerText.Trim() != answer.Value;

    public bool IsActive
    {
        get => this.active;
        set
        {
            if (this.SetProperty(ref this.active, value))
            {
                this.OnPropertyChanged(nameof(this.ShowActions));
                this.OnPropertyChanged(nameof(this.VisibleActions));
                this.OnPropertyChanged(nameof(this.ActiveEditor));
                foreach (var action in this.Actions)
                {
                    action.Invoke.NotifyCanExecuteChanged();
                }

                if (!value)
                {
                    this.ShowComment = false;
                    this.SelectedAnswer = null;
                }
                this.ReturnCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool ShowComment
    {
        get => this.showComment;
        private set
        {
            if (this.SetProperty(ref this.showComment, value))
            {
                this.OnPropertyChanged(nameof(this.ShowActions));
                this.OnPropertyChanged(nameof(this.VisibleActions));
                this.ReturnCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string Comment
    {
        get => this.comment;
        set
        {
            if (this.SetProperty(ref this.comment, value))
            {
                this.ReturnCommand.NotifyCanExecuteChanged();
            }
        }
    }

    private Task ChooseAsync(string command)
    {
        if (!this.ShowActions)
        {
            return Task.CompletedTask;
        }

        if (command.Trim() == "/edit" && !this.Snapshot.IsBuilder)
        {
            this.SelectedAnswer = this.Snapshot.EditableAnswers?.FirstOrDefault();
            return Task.CompletedTask;
        }

        if (command.Trim() == "/return")
        {
            this.ShowComment = true;
            return Task.CompletedTask;
        }

        return this.send(command);
    }
}

public sealed record WorkflowAction(string Label, string Command, IAsyncRelayCommand Invoke)
{
    public string Hint => this.Command.Trim() == "/edit" ? this.Label : this.Command;
    public bool IsPrimary => this.Command is "/approve" or "/resume" or "сохранить" or "новое";
    public bool IsDanger => this.Command == "/stop";
}
