using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Freehand.Agents.Avalonia.Controls;
using Freehand.Agents.Avalonia.ViewModels;
using Xunit;
using ShapePath = Avalonia.Controls.Shapes.Path;

namespace Freehand.Avalonia.Tests;

public sealed class TokenUsageChartTests
{
    private const string Skill = "Подготовка отчёта об использовании инструментов проекта";
    private const string Tool = "search_in_project_documentation_and_indexed_sources_by_topic";

    private static TokenBreakdownRow ToolRow(string name, long value, string category = "Скилл") =>
        new(name, category, "research", 1, value, 0, value, 0, string.Empty);

    [Fact]
    public void Slices_KeepExactValuesAndAggregateOnlyTheSmallestEntries()
    {
        Assert.Empty(TokenSlice.Structure(0, 0, 0));
        Assert.Equal(new TokenSlice("Вход (из кэша)", 8), Assert.Single(TokenSlice.Structure(8, 10, 0)));
        Assert.Equal(new long[] { 3331, 4520, 749 }, TokenSlice.Structure(7851, 4520, 749).Select(x => x.Tokens));
        var rows = Enumerable.Range(0, 7).Select(n => ToolRow($"Скилл {n}", n)).ToArray();
        var slices = TokenSlice.Breakdown(rows);
        Assert.Equal(new long[] { 6, 5, 4, 3, 3 }, slices.Select(x => x.Tokens));
        Assert.Equal("Прочее", slices[^1].Label);
        Assert.Equal(rows.Sum(x => x.TotalTokens), slices.Sum(x => x.Tokens));
        Assert.Contains(Tool, SessionsViewModel.BuildBreakdownPieMermaid([ToolRow(Tool, 9, "MCP")]));
    }

    [Theory]
    [InlineData(384)]
    [InlineData(860)]
    public async Task Charts_ShowCompleteLegendAndUseThemeColors(int width)
    {
        var session = HeadlessUnitTestSession.GetOrStartForAssembly(typeof(TokenUsageChartTests).Assembly);
        await session.Dispatch(() =>
        {
            var structure = new TokenUsageChart { DataContext = TokenSlice.Structure(7851, 4520, 749) };
            var breakdown = new TokenUsageChart
            {
                DataContext = TokenSlice.Breakdown([ToolRow(Skill, 6750), ToolRow(Tool, 1800, "MCP"), ToolRow("bash", 50, "Оболочка")]),
            };
            var content = new StackPanel
            {
                Spacing = 16,
                Children =
                {
                    new TextBlock { Text = "Расход токенов", Classes = { "h3" } },
                    new TextBlock { Text = "Структура токенов (вход, кэш, выход)", Classes = { "label" }, TextWrapping = TextWrapping.Wrap },
                    structure,
                    new TextBlock { Text = "Распределение по скиллам, MCP и инструментам", Classes = { "label" }, TextWrapping = TextWrapping.Wrap },
                    breakdown,
                },
            };
            var window = new Window
            {
                Width = width,
                SizeToContent = SizeToContent.Height,
                Content = new Border { Classes = { "card" }, Margin = new Thickness(24), Child = content },
            };
            try
            {
                window.Show();
                foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
                {
                    window.RequestedThemeVariant = theme;
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                    var legend = breakdown.FindControl<StackPanel>("Legend")!;
                    var ring = breakdown.FindControl<Grid>("Ring")!;
                    Assert.Equal(3, legend.Children.Count);
                    Assert.True(width == 384 ? legend.Bounds.Top >= ring.Bounds.Bottom : legend.Bounds.Left >= ring.Bounds.Right);
                    var text = legend.GetVisualDescendants().OfType<TextBlock>().ToList();
                    Assert.Contains(text, label => label.Text == "Скилл · " + Skill);
                    var longLabel = Assert.Single(text, label => label.Text == "MCP · research/" + Tool);
                    Assert.Equal(TextWrapping.Wrap, longLabel.TextWrapping);
                    if (width == 384) Assert.True(longLabel.Bounds.Height > 40);

                    foreach (var chart in new[] { structure, breakdown })
                    {
                        var sectors = chart.GetVisualDescendants().OfType<ShapePath>().ToArray();
                        Assert.Equal(3, sectors.Length);
                        var colors = sectors.Select(s => Assert.IsAssignableFrom<ISolidColorBrush>(s.Stroke).Color).ToArray();
                        Assert.Equal(3, colors.Distinct().Count());
                        Assert.Equal(Color.Parse(theme == ThemeVariant.Light ? "#2758AA" : "#5B8EE6"), colors[0]);
                        foreach (var label in chart.GetVisualDescendants().OfType<TextBlock>())
                        {
                            var topLeft = label.TranslatePoint(default, chart)!.Value;
                            Assert.InRange(topLeft.X + label.Bounds.Width, 1, chart.Bounds.Width + 1);
                            Assert.InRange(topLeft.Y + label.Bounds.Height, 1, chart.Bounds.Height + 1);
                        }
                    }

                    if (Environment.GetEnvironmentVariable("FREEHAND_UI_RENDER_DIR") is { Length: > 0 } path)
                    {
                        Directory.CreateDirectory(path);
                        using var frame = window.CaptureRenderedFrame();
                        Assert.NotNull(frame);
                        frame.Save(Path.Combine(path, $"token-charts-{width}-{theme.Key}.png"), PngBitmapEncoderOptions.Default);
                    }
                }
            }
            finally
            {
                window.Close();
            }

            return Task.FromResult(true);
        }, TestContext.Current.CancellationToken);
    }
}
