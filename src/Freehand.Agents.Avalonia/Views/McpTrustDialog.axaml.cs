using Avalonia.Controls;
using Avalonia.Interactivity;
using Freehand.Agents.Host;

namespace Freehand.Agents.Avalonia.Views;

/// <summary>Модальный диалог подтверждения доверия к MCP-серверу из <c>.mcp.json</c> проекта.</summary>
public partial class McpTrustDialog : Window
{
    /// <summary>Конструктор для XAML-дизайнера.</summary>
    public McpTrustDialog()
    {
        this.InitializeComponent();
    }

    /// <summary>Создаёт диалог для конкретного запроса <see cref="McpTrustPrompt"/>.</summary>
    public McpTrustDialog(McpTrustPrompt prompt)
        : this()
    {
        this.Title = $"Доверие MCP: {prompt.ServerName}";
        this.DetailsBox.Text = prompt.FormattedQuestion.Trim();
    }

    private void OnApproveClick(object? sender, RoutedEventArgs e) => this.Close(true);

    private void OnRejectClick(object? sender, RoutedEventArgs e) => this.Close(false);
}
