namespace Freehand.Core.Designer;

/// <summary>Как агент подтверждает действия: спрашивает человека или выполняет выданное сразу.</summary>
public enum AgentApproval
{
    /// <summary>Запрос одобрения в чате перед каждым действием.</summary>
    Ask,

    /// <summary>Автоодобрение выданных инструментов.</summary>
    Auto,
}

/// <summary>Агент дизайнера: файл <c>AGENT.md</c> — заголовок с настройками и системный промпт в теле.</summary>
/// <param name="Name">Имя из <c>[a-z0-9-]</c>; оно же имя папки агента.</param>
/// <param name="Description">Краткое описание для карточки узла.</param>
/// <param name="Prompt">Системный промпт (тело файла).</param>
/// <param name="Skills">Имена скиллов, доступных агенту.</param>
/// <param name="Model">Модель; <see langword="null"/> — модель чата.</param>
/// <param name="Tools">Выданные инструменты — значения <see cref="AgentTools"/>.</param>
/// <param name="Approval">Способ подтверждения действий.</param>
/// <param name="Folders">Папки, которыми ограничены файловые инструменты и песочница; пусто — вся рабочая папка.</param>
/// <param name="Sites">Домены, которыми ограничена сеть песочницы; пусто — без ограничения.</param>
/// <param name="FilePath">Полный путь к <c>AGENT.md</c>, если агент прочитан с диска или сохранён.</param>
/// <param name="IsProject">Агент лежит в рабочей папке (<c>.freehand/agents</c>), а не в домашней.</param>
/// <param name="Error">Почему файл не разобран; такой агент показывается с ошибкой и не запускается.</param>
public sealed record AgentDefinition(
    string Name,
    string Description,
    string Prompt,
    IReadOnlyList<string> Skills,
    string? Model,
    IReadOnlyList<string> Tools,
    AgentApproval Approval,
    IReadOnlyList<string> Folders,
    IReadOnlyList<string> Sites,
    string? FilePath = null,
    bool IsProject = false,
    string? Error = null);

/// <summary>Значения ключа <c>tools</c> в заголовке <c>AGENT.md</c>.</summary>
public static class AgentTools
{
    /// <summary>Значения ключа <c>tools</c>; <see cref="McpPrefix"/> продолжается именем MCP-сервера.</summary>
    public const string FileRead = "file-read", FileWrite = "file-write", Shell = "shell",
        Sandbox = "sandbox", WebSearch = "web-search", McpPrefix = "mcp:";

    /// <summary>Значение допустимо: одно из пяти названных либо <c>mcp:&lt;сервер&gt;</c> с непустым именем сервера.</summary>
    public static bool IsKnown(string tool) =>
        tool is FileRead or FileWrite or Shell or Sandbox or WebSearch
        || (tool.StartsWith(McpPrefix, StringComparison.Ordinal) && tool.Length > McpPrefix.Length);
}
