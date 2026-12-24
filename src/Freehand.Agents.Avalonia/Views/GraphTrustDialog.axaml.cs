using System.Globalization;
using System.Text;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Freehand.Agents.Host;
using Freehand.Core.Designer;

namespace Freehand.Agents.Avalonia.Views;

/// <summary>Строка о разрешении: название и значение.</summary>
/// <param name="Name">Название.</param>
/// <param name="Value">Значение.</param>
/// <param name="IsWarning">Выделить: на это стоит посмотреть до согласия.</param>
public sealed record GraphTrustLine(string Name, string Value, bool IsWarning = false);

/// <summary>Узел графа в диалоге доверия.</summary>
public sealed record GraphTrustRow(string Title, string Danger, IReadOnlyList<GraphTrustLine> Lines);

/// <summary>Модальный вопрос о доверии к графу и агентам из рабочей папки.</summary>
public partial class GraphTrustDialog : Window
{
    /// <summary>Конструктор для XAML-дизайнера.</summary>
    public GraphTrustDialog()
    {
        this.InitializeComponent();
    }

    /// <summary>Создаёт диалог для графа.</summary>
    public GraphTrustDialog(GraphTrustPrompt prompt)
        : this()
    {
        this.Heading.Text = $"Граф «{prompt.Graph.Name}» просит разрешение на запуск";
        this.Nodes.ItemsSource = prompt.Nodes.Select(node =>
        {
            var agent = node.Agent;
            var projectSkills = prompt.ProjectSkills.Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            List<GraphTrustLine> lines =
            [
                new("Доступ", agent.Tools.Count == 0 ? "без инструментов" : string.Join(", ", agent.Tools.Select(t => t switch
                {
                    AgentTools.FileRead => "чтение файлов",
                    AgentTools.FileWrite => "запись файлов",
                    AgentTools.Shell => "оболочка (без ограничений)",
                    AgentTools.Sandbox => "код в песочнице",
                    AgentTools.WebSearch => "поиск в сети",
                    _ when t.StartsWith(AgentTools.McpPrefix, StringComparison.Ordinal) => "MCP " + t[AgentTools.McpPrefix.Length..],
                    _ => t,
                }))),
                new("Подтверждение", agent.Approval == AgentApproval.Ask ? "спрашивает перед каждым действием, кроме чтения" : "выполняет сразу, без вопросов"),
                new("Папки", agent.Tools.Contains(AgentTools.Shell) ? "не ограничены (оболочка)"
                    : agent.Folders.Count == 0 ? "вся рабочая папка" : string.Join(", ", agent.Folders)),
            ];
            // Другая модель — это, возможно, другой поставщик: содержимое проекта уйдёт ему.
            var (own, chat) = (node.Model, prompt.ChatModel);
            // Адрес сверяется отдельно: чат мог быть запущен со своим --base-url, а агент берёт адрес из настроек.
            var sameName = own.Name.Equals(chat.Name, StringComparison.OrdinalIgnoreCase);
            var sameConnection = sameName && own.Provider.Name == chat.Provider.Name && own.Connection.BaseUrl == chat.Connection.BaseUrl;
            var differs = !sameConnection || own.Connection.Model != chat.Connection.Model;
            lines.Add(new("Модель",
                (string.IsNullOrWhiteSpace(agent.Model) ? "как в чате" : $"{own.Name}/{own.Connection.Model}")
                + (!differs ? "" : sameConnection ? " — не та, что в чате"
                    : $" — {(sameName ? $"другой адрес, {own.Connection.BaseUrl?.ToString() ?? "по умолчанию"}" : "другое подключение")}: туда уйдут задача и файлы, которые прочитает агент"),
                differs));
            if (agent.Tools.Contains(AgentTools.Sandbox))
            {
                lines.Add(new("Сайты песочницы", agent.Sites.Count == 0 ? "сети нет" : string.Join(", ", agent.Sites)));
            }
            else if (agent.Sites.Count > 0)
            {
                lines.Add(new("Сайты", string.Join(", ", agent.Sites)));
            }

            if (agent.Skills.Count > 0)
            {
                lines.Add(new("Скиллы", string.Join(", ", agent.Skills.Select(s => projectSkills.Contains(s.Trim()) ? s + " (из проекта)" : s))));
            }

            if (agent.FilePath is { } file)
            {
                lines.Add(new("Файл", file));
            }

            return new GraphTrustRow(
                Visible($"{agent.Name} ({node.NodeId}) · {(agent.IsProject ? "агент проекта" : "ваш агент")}"),
                agent.Tools.Contains(AgentTools.Shell)
                    ? agent.Approval == AgentApproval.Auto
                        ? "Полный доступ к компьютеру без вопросов"
                        : "Полный доступ к компьютеру, с вопросом перед каждой командой"
                    : "",
                [.. lines.Select(l => l with { Value = Visible(l.Value) })]);
        }).ToList();
    }

    /// <summary>Файлы чужие: невидимые символы и смена направления письма показали бы не то, что в них написано.</summary>
    private static string Visible(string text) => string.Concat(text.EnumerateRunes().Select(r =>
        Rune.GetUnicodeCategory(r) is UnicodeCategory.Format or UnicodeCategory.Control ? $"\\u{r.Value:x4}" : r.ToString()));

    private void OnTrustClick(object? sender, RoutedEventArgs e) => this.Close(true);

    private void OnCancelClick(object? sender, RoutedEventArgs e) => this.Close(false);
}
