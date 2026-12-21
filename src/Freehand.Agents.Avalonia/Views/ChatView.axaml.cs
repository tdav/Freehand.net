using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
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
        this.DataContextChanged += this.OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (this.subscribedViewModel is not null)
        {
            this.subscribedViewModel.ScrollToBottomRequested -= this.ScrollToBottom;
        }

        this.subscribedViewModel = this.DataContext as ChatViewModel;
        if (this.subscribedViewModel is not null)
        {
            this.subscribedViewModel.ScrollToBottomRequested += this.ScrollToBottom;
        }
    }

    private void ScrollToBottom()
    {
        Dispatcher.UIThread.Post(() => this.MessagesScroll?.ScrollToEnd(), DispatcherPriority.Background);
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
