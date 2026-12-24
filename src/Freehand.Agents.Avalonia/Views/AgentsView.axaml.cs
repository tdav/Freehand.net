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
    private DesignerListItem? dragged;
    private Point pressedAt;
    private AgentsViewModel? watched;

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
            Dispatcher.UIThread.Post(this.Fit, DispatcherPriority.Background);
        }
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AgentsViewModel.Canvas))
        {
            Dispatcher.UIThread.Post(this.Fit, DispatcherPriority.Background);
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

    /// <summary>Открытый граф помещается в видимую часть холста: не увеличивая и не мельче читаемого — дальше панорама.</summary>
    private void Fit()
    {
        var nodes = this.watched?.Canvas?.AgentNodes.ToList();
        var size = this.Zoom.Bounds.Size;
        if (nodes is not { Count: > 0 } || size.Width <= 0)
        {
            return;
        }

        var width = nodes.Max(n => n.X) + AgentNode.CardWidth + 40;
        var height = nodes.Max(n => n.Y) + AgentNode.CardHeight + 140;
        var scale = Math.Clamp(Math.Min(size.Width / width, size.Height / height), 0.55, 1);
        this.Zoom.SetMatrix(Matrix.CreateScale(scale, scale));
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
