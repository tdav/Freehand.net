using System.Text.Json.Serialization;

namespace Freehand.Core.Designer;

/// <summary>Вид условия связи: отчёт отправителя содержит текст или не содержит (без учёта регистра).</summary>
public enum EdgeConditionKind
{
    /// <summary>Связь срабатывает, если отчёт содержит текст.</summary>
    Contains,

    /// <summary>Связь срабатывает, если отчёт не содержит текста.</summary>
    NotContains,
}

/// <summary>Условие связи.</summary>
/// <param name="Kind">Вид условия.</param>
/// <param name="Text">Искомый текст; пустой — ошибка схемы <c>empty-condition</c>.</param>
public sealed record EdgeCondition(EdgeConditionKind Kind, string Text);

/// <summary>Узел графа — агент на холсте. Один агент может стоять в графе несколько раз под разными <paramref name="Id"/>.</summary>
/// <param name="Id">Идентификатор узла, уникальный в графе.</param>
/// <param name="Agent">Имя агента (<see cref="AgentDefinition.Name"/>).</param>
/// <param name="X">Положение на холсте по горизонтали.</param>
/// <param name="Y">Положение на холсте по вертикали.</param>
public sealed record GraphNode(string Id, string Agent, double X, double Y);

/// <summary>Связь: отчёт узла <paramref name="From"/> идёт на вход узлу <paramref name="To"/>.</summary>
/// <param name="From">Id узла-отправителя.</param>
/// <param name="To">Id узла-получателя.</param>
/// <param name="Condition">Условие срабатывания; <see langword="null"/> — всегда.</param>
/// <param name="MaxRepeats">Предел проходов по связи; задан — связь считается возвратом.</param>
public sealed record GraphEdge(string From, string To, EdgeCondition? Condition = null, int? MaxRepeats = null);

/// <summary>Граф дизайнера: файл <c>&lt;имя&gt;.json</c> с узлами и связями.</summary>
/// <param name="Name">Имя графа; оно же имя файла и команда чата <c>/&lt;имя&gt;</c>.</param>
/// <param name="Nodes">Узлы.</param>
/// <param name="Edges">Связи; на связь ссылаются по её номеру в этом списке.</param>
/// <param name="FilePath">Полный путь к файлу, если граф прочитан с диска или сохранён.</param>
/// <param name="IsProject">Граф лежит в рабочей папке (<c>.freehand/workflows</c>), а не в домашней.</param>
/// <param name="Error">Почему файл не разобран; такой граф показывается с ошибкой и не открывается.</param>
public sealed record WorkflowGraph(
    string Name,
    IReadOnlyList<GraphNode> Nodes,
    IReadOnlyList<GraphEdge> Edges,
    [property: JsonIgnore] string? FilePath = null,
    [property: JsonIgnore] bool IsProject = false,
    [property: JsonIgnore] string? Error = null);
