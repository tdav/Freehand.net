using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Freehand.Agents.Avalonia.ViewModels;

namespace Freehand.Agents.Avalonia.Views;

/// <summary>Представление раздела «Агенты»: холст графа и жесты мыши и клавиатуры.</summary>
public partial class AgentsView : UserControl
{
    /// <summary>Мельче этого подписи карточки (12 px) читаются плохо.</summary>
    private const double MinReadableScale = 0.85;
    private const double Gap = 24;

    private DesignerListItem? dragged;
    private Point pressedAt;
    private AgentsViewModel? watched;
    private object? placed;

    /// <summary>Создаёт представление дизайнера агентов.</summary>
    public AgentsView()
    {
        this.InitializeComponent();

        // Клик по узлу сам фокус не берёт, а без фокуса Delete до холста не доходит.
        this.Zoom.AddHandler(PointerPressedEvent, (_, _) => this.Zoom.Focus(), RoutingStrategies.Tunnel);
        this.Zoom.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Delete && this.DataContext is AgentsViewModel vm)
            {
                vm.DeleteSelectionCommand.Execute(null);
                e.Handled = true;
            }
        };

        // Перетаскивание агента из списка на холст; обычный щелчок по кнопке это не затрагивает.
        this.AgentList.AddHandler(PointerPressedEvent, (_, e) =>
        {
            this.dragged = (e.Source as StyledElement)?.DataContext as DesignerListItem;
            this.pressedAt = e.GetPosition(this);
        }, RoutingStrategies.Tunnel);
        this.AgentList.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            var item = this.dragged;
            this.dragged = null;
            var moved = e.GetPosition(this) - this.pressedAt;
            var over = e.GetPosition(this.Zoom);
            if (item is not null && this.DataContext is AgentsViewModel vm && this.Zoom.IsVisible
                && Math.Abs(moved.X) + Math.Abs(moved.Y) > 8 && new Rect(this.Zoom.Bounds.Size).Contains(over))
            {
                var at = e.GetPosition(this.Drawing);
                vm.AddNode(item, at.X - (AgentNode.CardWidth / 2), at.Y - (AgentNode.CardHeight / 2));
            }
        }, RoutingStrategies.Bubble, handledEventsToo: true);

        // Узкое окно: боковые колонки уступают место холсту, иначе кнопки под ним не помещаются.
        this.SizeChanged += (_, e) =>
        {
            this.Layout.ColumnDefinitions[0].Width = new GridLength(Math.Clamp(e.NewSize.Width * 0.22, 145, 170));
            this.Layout.ColumnDefinitions[2].Width = new GridLength(Math.Clamp(e.NewSize.Width * 0.34, 230, 280));
        };

        this.ActualThemeVariantChanged += (_, _) => this.ApplyThemeBrushes();
        this.DataContextChanged += (_, _) => this.Watch();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        this.ApplyThemeBrushes();
        this.Watch();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (this.watched is not null)
        {
            this.watched.PropertyChanged -= this.OnViewModelChanged;
            this.watched = null;
        }
    }

    private void Watch()
    {
        if (this.watched == this.DataContext)
        {
            return;
        }

        if (this.watched is not null)
        {
            this.watched.PropertyChanged -= this.OnViewModelChanged;
        }

        this.watched = this.DataContext as AgentsViewModel;
        if (this.watched is not null)
        {
            this.watched.PropertyChanged += this.OnViewModelChanged;
            Dispatcher.UIThread.Post(this.Place, DispatcherPriority.Background);
        }
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AgentsViewModel.Canvas))
        {
            Dispatcher.UIThread.Post(this.Place, DispatcherPriority.Background);
        }

        // Подтверждение и ошибка стоят внизу карточки: докручиваем до них.
        var shown = e.PropertyName switch
        {
            nameof(AgentsViewModel.IsConfirmingDelete) when this.watched!.IsConfirmingDelete => this.DeleteConfirmation,
            nameof(AgentsViewModel.ErrorText) when this.watched!.ErrorText.Length > 0 => (Control)this.DesignerError,
            _ => null,
        };
        if (shown is not null)
        {
            Dispatcher.UIThread.Post(shown.BringIntoView, DispatcherPriority.Background);
        }
    }

    /// <summary>
    /// Ставит открытый граф в видимую часть холста: в натуральную величину, по центру, а не помещающийся — от левого
    /// верхнего края. Уменьшает лишь тогда, когда граф целиком встанет не мельче <see cref="MinReadableScale"/>:
    /// иначе текст карточек не читается, и лучше панорама. Только при смене графа — сдвиг пользователя сохраняется.
    /// </summary>
    private void Place()
    {
        var canvas = this.watched?.Canvas;
        var size = this.Zoom.Bounds.Size;
        var key = (object?)canvas?.SourcePath ?? canvas;
        if (canvas is null || Equals(key, this.placed) || size.Width <= 0 || !canvas.AgentNodes.Any())
        {
            return;
        }

        this.placed = key;
        var nodes = canvas.AgentNodes.ToList();
        var (left, top) = (nodes.Min(n => n.X), nodes.Min(n => n.Y));
        var width = nodes.Max(n => n.X) + AgentNode.CardWidth - left;
        // Под нижним рядом идёт дуга возврата с подписью.
        var height = nodes.Max(n => n.Y) + AgentNode.CardHeight - top + (canvas.Links.Any(l => l.MaxRepeats is not null) ? 100 : 0);
        var fit = Math.Min((size.Width - (2 * Gap)) / width, (size.Height - (2 * Gap)) / height);
        var scale = fit is < 1 and >= MinReadableScale ? fit : 1;
        var x = Math.Max(Gap, (size.Width - (width * scale)) / 2) - (left * scale);
        var y = Math.Max(Gap, (size.Height - (height * scale)) / 2) - (top * scale);
        this.Zoom.SetMatrix(new Matrix(scale, 0, 0, scale, x, y));
    }

    /// <summary>Кисти выделения и отказа связи библиотека берёт по своим ключам: подставляем кисти темы.</summary>
    private void ApplyThemeBrushes()
    {
        foreach (var (key, source) in new[]
        {
            ("ConnectorLabelBackgroundBrush", "Swiss.Surface"),
            ("ConnectorLabelBorderBrush", "Swiss.Border"),
            ("GuideLineBrush", "Swiss.Primary500"),
        })
        {
            if (this.TryFindResource(source, this.ActualThemeVariant, out var brush))
            {
                this.Resources[key] = brush;
            }
        }
    }
}
