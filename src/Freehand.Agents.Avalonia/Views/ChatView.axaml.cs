using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Freehand.Agents.Avalonia.Models;
using Freehand.Agents.Avalonia.ViewModels;

namespace Freehand.Agents.Avalonia.Views;

/// <summary>Представление основного чата с агентом.</summary>
public partial class ChatView : UserControl
{
    private ChatViewModel? subscribedViewModel;

    /// <summary>Создаёт представление чата.</summary>
    public ChatView()
    {
        this.InitializeComponent();
        this.SizeChanged += (_, e) => this.Classes.Set("short", e.NewSize.Height < 545);
        this.DataContextChanged += this.OnDataContextChanged;
        this.AttachedToVisualTree += (_, _) => this.Subscribe(this.DataContext as ChatViewModel);
        this.DetachedFromVisualTree += (_, _) => this.Subscribe(null);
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
