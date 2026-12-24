using Freehand.Core.Designer;

namespace Freehand.Agents.Host;

/// <summary>Событие запуска графа. Поток событий всегда кончается ровно одним <see cref="RunFinished"/>.</summary>
/// <param name="NodeId">Узел, к которому относится событие; у <see cref="RunFinished"/> — <see langword="null"/>.</param>
public abstract record GraphRunEvent(string? NodeId);

/// <summary>Узел начал работу.</summary>
/// <param name="NodeId">Id узла.</param>
/// <param name="Agent">Имя агента узла.</param>
/// <param name="Attempt">Который раз узел работает в этом запуске, с единицы.</param>
public sealed record NodeStarted(string NodeId, string Agent, int Attempt) : GraphRunEvent(NodeId);

/// <summary>Узел закончил работу.</summary>
/// <param name="NodeId">Id узла.</param>
/// <param name="Report">Полный отчёт, без усечения.</param>
public sealed record NodeCompleted(string NodeId, string Report) : GraphRunEvent(NodeId);

/// <summary>Сработала связь: отчёт отправителя ушёл получателю.</summary>
/// <param name="From">Id узла-отправителя.</param>
/// <param name="To">Id узла-получателя.</param>
/// <param name="RepeatsLeft">Сколько проходов осталось после этого; <see langword="null"/> — у связи нет предела.</param>
public sealed record EdgeFired(string From, string To, int? RepeatsLeft) : GraphRunEvent(From);

/// <summary>Запуск закончен; все его узлы к этому моменту остановлены.</summary>
/// <param name="Status">Чем кончился запуск.</param>
/// <param name="Message">Русский текст для человека.</param>
/// <param name="Results">Итоги — последние отчёты узлов, после которых не сработала ни одна связь; при неуспехе — полученные до него.</param>
public sealed record RunFinished(GraphRunStatus Status, string Message, IReadOnlyList<(string NodeId, string Report)> Results) : GraphRunEvent((string?)null);

/// <summary>Чем кончился запуск графа.</summary>
public enum GraphRunStatus
{
    /// <summary>Граф отработал.</summary>
    Completed,

    /// <summary>Связь исчерпала предел повторов.</summary>
    RepeatLimit,

    /// <summary>Узел завершился ошибкой, схема неисполнима или отказал движок.</summary>
    NodeFailed,

    /// <summary>Узел не дождался безусловного входа.</summary>
    Starved,

    /// <summary>Запуск отменён вызывающим.</summary>
    Cancelled,
}

/// <summary>Запускает агента узла и возвращает его отчёт.</summary>
public delegate Task<string> NodeInvoker(GraphNode node, AgentDefinition agent, string input, CancellationToken ct);
