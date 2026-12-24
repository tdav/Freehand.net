using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Freehand.Agents.Avalonia.Models;
using Freehand.Agents.Avalonia.ViewModels;

namespace Freehand.Agents.Avalonia.Views;

/// <summary>Представление основного чата с агентом.</summary>
public partial class ChatView : UserControl
{
    private readonly TranslateTransform actionPosition = new();
    private Border? actionAnchor;
    private ChatViewModel? subscribedViewModel;

    /// <summary>Создаёт представление чата.</summary>
    public ChatView()
    {
        this.InitializeComponent();
        this.ActionBar.DataContext = null;
        this.ActionBar.RenderTransform = this.actionPosition;
        this.LayoutUpdated += (_, _) => this.PositionActions();
        this.MessagesScroll.ScrollChanged += (_, _) => this.PositionActions();
        this.DataContextChanged += this.OnDataContextChanged;
        this.AttachedToVisualTree += (_, _) => this.Subscribe(this.DataContext as ChatViewModel);
        this.DetachedFromVisualTree += (_, _) => this.Subscribe(null);
    }

    private void OnAnchorAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is Border { DataContext: WorkflowCard { IsActive: true } card } anchor)
        {
            this.actionAnchor = anchor;
            this.ActionBar.DataContext = card;
        }
    }

    private void OnAnchorDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (ReferenceEquals(sender, this.actionAnchor))
        {
            this.actionAnchor = null;
            this.ActionBar.DataContext = null;
        }
    }

    private void PositionActions()
    {
        if (this.actionAnchor is not { IsEffectivelyVisible: true } anchor ||
            anchor.TranslatePoint(default, this.Feed) is not { } point) return;

        // Размер места в ленте не зависит от заголовка закреплённой панели.
        // При прокрутке не пересоздаём кнопки и не теряем фокус клавиатуры.
        var height = this.ActionButtons.Bounds.Height;
        anchor.Height = height;
        // Если все варианты не помещаются даже без текста, они прокручиваются
        // вместе с лентой. Иначе закреплённая панель закрыла бы часть вариантов.
        var pinned = height + 40 < this.Feed.Bounds.Height &&
            (point.Y < 0 || point.Y + height > this.Feed.Bounds.Height + 0.5);
        this.PinnedTitle.IsVisible = pinned;
        this.actionPosition.Y = pinned ? Math.Max(0, this.Feed.Bounds.Height - this.ActionBar.Bounds.Height) : point.Y;
    }

    private void OnActionWheel(object? sender, PointerWheelEventArgs e)
    {
        // Панель находится поверх ленты, поэтому колесо над ней передаём ленте.
        this.MessagesScroll.Offset -= new Vector(0, e.Delta.Y * 50);
        e.Handled = true;
    }

    private void OnToggleMessage(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ChatMessageItem item }) item.IsExpanded = !item.IsExpanded;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
        => this.Subscribe(this.DataContext as ChatViewModel);

    private void Subscribe(ChatViewModel? next)
    {
        if (this.subscribedViewModel is not null)
        {
            if (!ReferenceEquals(this.subscribedViewModel, next)) this.subscribedViewModel.StopSpeech();
            this.subscribedViewModel.ScrollToBottomRequested -= this.ScrollToBottom;
            this.subscribedViewModel.PromptFocusRequested -= this.FocusPrompt;
        }

        this.subscribedViewModel = next;
        if (this.subscribedViewModel is not null)
        {
            this.subscribedViewModel.ScrollToBottomRequested += this.ScrollToBottom;
            this.subscribedViewModel.PromptFocusRequested += this.FocusPrompt;
            if (this.subscribedViewModel.CurrentWorkflow is not null)
            {
                this.ScrollToBottom();
                this.FocusPrompt();
            }
        }
    }

    private void FocusPrompt() => Dispatcher.UIThread.Post(() =>
    {
        if (this.subscribedViewModel is not null && this.IsEffectivelyVisible)
        {
            this.PromptInputBox.Focus();
        }
    }, DispatcherPriority.Background);

    private void ScrollToBottom()
    {
        Dispatcher.UIThread.Post(() => this.MessagesScroll?.ScrollToEnd(), DispatcherPriority.Background);
    }

    private void OnWorkflowAction(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: WorkflowAction action } || action.Command.Trim() is not ("/return" or "/edit"))
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            var input = this.MessagesScroll.GetVisualDescendants().OfType<TextBox>()
                .FirstOrDefault(box => box.Name is "WorkflowComment" or "WorkflowAnswerInput" &&
                    box.IsEffectivelyVisible && box.DataContext is WorkflowCard { IsActive: true });
            input?.Focus();
            this.MessagesScroll.ScrollToEnd();
        }, DispatcherPriority.Background);
    }

    private void OnPromptKeyDown(object? sender, KeyEventArgs e)
    {
        if (this.DataContext is not ChatViewModel vm)
        {
            return;
        }

        if (e.Key == Key.Tab && vm.HasSlashSuggestions)
        {
            if (vm.CompleteSlashCommand())
            {
                e.Handled = true;
            }

            return;
        }

        if (e.Key == Key.Enter && !e.KeyModifiers.HasFlag(KeyModifiers.Shift) && !e.KeyModifiers.HasFlag(KeyModifiers.Alt))
        {
            if (vm.SendCommand.CanExecute(null))
            {
                vm.SendCommand.Execute(null);
                e.Handled = true;
            }

            return;
        }

        if (e.Key == Key.Up && !vm.InputText.Contains('\n'))
        {
            vm.NavigateHistoryUp();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Down && !vm.InputText.Contains('\n'))
        {
            vm.NavigateHistoryDown();
            e.Handled = true;
        }
    }
}
