using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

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
}

/// <summary>Элемент ленты диалога с агентом.</summary>
public sealed class ChatMessageItem : ObservableObject
{
    private string title;
    private string body;
    private string? meta;
    private bool isError;
    private bool isExpanded;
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
        this.isExpanded = isExpanded;
        this.ApproveCommand = new RelayCommand(() => this.ResolveApproval(true), () => this.IsApprovalPending);
        this.RejectCommand = new RelayCommand(() => this.ResolveApproval(false), () => this.IsApprovalPending);
    }

    /// <summary>Тип элемента.</summary>
    public ChatMessageKind Kind { get; }

    /// <summary>Время появления сообщения.</summary>
    public string Timestamp { get; }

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
        set => this.SetProperty(ref this.body, value);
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
        set => this.SetProperty(ref this.isExpanded, value);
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
