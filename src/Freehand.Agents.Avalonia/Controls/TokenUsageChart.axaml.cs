using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Freehand.Agents.Avalonia.ViewModels;
using Path = Avalonia.Controls.Shapes.Path;

namespace Freehand.Agents.Avalonia.Controls;

/// <summary>Векторные сектора и переносимая текстовая легенда на общей палитре.</summary>
public partial class TokenUsageChart : UserControl
{
    private static readonly string[] Palette = ["Swiss.DataBlue", "Swiss.DataTeal", "Swiss.DataCoral", "Swiss.DataGreen", "Swiss.DataAmber"];
    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");

    public TokenUsageChart()
    {
        this.InitializeComponent();
        this.DataContextChanged += (_, _) => this.UpdateChart();
    }

    private void UpdateChart()
    {
        this.Segments.Children.Clear();
        this.Legend.Children.Clear();
        this.TotalValue.Text = null;
        if (this.DataContext is not IReadOnlyList<TokenSlice> { Count: > 0 } slices)
        {
            return;
        }

        var total = slices.Sum(slice => (decimal)slice.Tokens);
        if (total <= 0)
        {
            return;
        }

        this.TotalValue.Text = total.ToString("N0", Russian);
        var start = 0d;
        for (var i = 0; i < slices.Count; i++)
        {
            var slice = slices[i];
            var share = (double)(slice.Tokens / total);
            var color = Palette[i % Palette.Length];
            var sector = new Path { Data = Sector(start, share), StrokeThickness = 24 };
            sector[!Path.StrokeProperty] = sector.GetResourceObservable(color).ToBinding();
            this.Segments.Children.Add(sector);
            this.Legend.Children.Add(LegendRow(slice, share, color));
            start += share;
        }
    }

    private static Geometry Sector(double start, double share)
    {
        const double center = 88;
        const double radius = 76;
        if (share >= 1)
        {
            return new EllipseGeometry(new Rect(center - radius, center - radius, 2 * radius, 2 * radius));
        }

        static Point OnCircle(double angle) => new(center + radius * Math.Sin(angle), center - radius * Math.Cos(angle));

        // Не съедаем минимальные доли зазором между секторами.
        var sweep = share * Math.Tau;
        var gap = Math.Min(2 / radius, sweep * 0.1);
        var arc = new StreamGeometry();
        using var context = arc.Open();
        context.BeginFigure(OnCircle(start * Math.Tau + gap / 2), false);
        context.ArcTo(OnCircle((start + share) * Math.Tau - gap / 2),
            new Size(radius, radius), 0, sweep - gap > Math.PI, SweepDirection.Clockwise);
        context.EndFigure(false);
        return arc;
    }

    private static Grid LegendRow(TokenSlice slice, double share, string color)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("12,*,Auto"), ColumnSpacing = 12 };
        var marker = new Border
        {
            Height = 12, CornerRadius = new CornerRadius(4), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 0, 0),
        };
        marker[!Border.BackgroundProperty] = marker.GetResourceObservable(color).ToBinding();
        var description = new StackPanel { Spacing = 4 };
        description.Children.Add(new TextBlock { Text = slice.Label, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold });
        description.Children.Add(new TextBlock
        {
            Text = slice.Tokens.ToString("N0", Russian),
            TextWrapping = TextWrapping.Wrap,
            [!TextBlock.ForegroundProperty] = description.GetResourceObservable("Swiss.InkMuted").ToBinding(),
        });
        var percent = new TextBlock
        {
            Text = share < 0.0005 ? "< 0,1 %" : (share * 100).ToString("0.#", Russian) + " %",
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Top,
        };
        Grid.SetColumn(description, 1);
        Grid.SetColumn(percent, 2);
        row.Children.Add(marker);
        row.Children.Add(description);
        row.Children.Add(percent);
        return row;
    }
}
