using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Freehand.Agents.Avalonia.Services;
using Freehand.Agents.Avalonia.ViewModels;
using Freehand.Agents.Host;

namespace Freehand.Agents.Avalonia.Views;

/// <summary>Главное окно приложения с боковым <see cref="DrawerPage"/> и глобальными горячими клавишами.</summary>
public partial class MainWindow : Window
{
    private bool initialized;
    private bool restoreHooksAfterCompact;

    private double lastHooksColumnWidth = 320;

    /// <summary>Создаёт главное окно.</summary>
    public MainWindow()
    {
        this.InitializeComponent();
        this.Opened += this.OnWindowOpened;
        this.Closed += this.OnWindowClosed;
        this.SizeChanged += this.OnWindowSizeChanged;
        this.AddHandler(KeyDownEvent, this.OnGlobalKeyDown, RoutingStrategies.Tunnel);
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            && ReferenceEquals(desktop.MainWindow, this))
        {
            if (this.DataContext is MainWindowViewModel vm)
            {
                vm.ShutdownSynchronously();
            }

            desktop.Shutdown();
        }
    }

    private void OnWindowSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        var compact = e.NewSize.Width < 760;
        // На узком экране карточка и ввод должны оставаться читаемыми. Пользователь
        // по-прежнему может вручную открыть панель хуков кнопкой в заголовке.
        if (this.DataContext is MainWindowViewModel vm && e.NewSize.Width > 0)
        {
            if (compact && (e.PreviousSize.Width >= 760 || e.PreviousSize.Width == 0))
            {
                this.restoreHooksAfterCompact = vm.IsHooksPanelOpen;
                vm.IsHooksPanelOpen = false;
            }
            else if (!compact && this.restoreHooksAfterCompact)
            {
                vm.IsHooksPanelOpen = true;
                this.restoreHooksAfterCompact = false;
            }
        }

        if (this.RootDrawer is not null)
        {
            this.RootDrawer.DisplayMode = compact ? SplitViewDisplayMode.Overlay : SplitViewDisplayMode.CompactInline;
        }

        if (this.StatusKeycapsPanel is not null)
        {
            this.StatusKeycapsPanel.IsVisible = e.NewSize.Width >= 980;
        }

        if (this.StatusExtrasPanel is not null)
        {
            this.StatusExtrasPanel.IsVisible = e.NewSize.Width >= 760;
        }
    }

    private async void OnWindowOpened(object? sender, EventArgs e)
    {
        if (this.initialized || this.DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        this.initialized = true;
        vm.ExitRequested += () => Dispatcher.UIThread.Post(this.Close);
        vm.PickFolderHandler = this.PickFolderAsync;
        vm.CopyTextHandler = text => LocalFilePathService.CopyToClipboardAsync(this, text);
        vm.Chat.CopyTextHandler = text => LocalFilePathService.CopyToClipboardAsync(this, text);
        vm.Environment.CopyTextHandler = text => LocalFilePathService.CopyToClipboardAsync(this, text);
        vm.Environment.PickFolderHandler = this.PickFolderAsync;
        vm.Skills.PickFolderHandler = this.PickFolderAsync;
        vm.AskMcpTrustHandler = this.AskMcpTrustAsync;
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(MainWindowViewModel.IsHooksPanelOpen))
            {
                Dispatcher.UIThread.Post(() => this.UpdateHooksColumnWidth(vm.IsHooksPanelOpen));
            }
        };
        this.UpdateHooksColumnWidth(vm.IsHooksPanelOpen);

        if (vm.Runtime is null)
        {
            await vm.InitializeAsync();
        }
    }

    private void UpdateHooksColumnWidth(bool isOpen)
    {
        if (this.WorkspaceGrid is null || this.WorkspaceGrid.ColumnDefinitions.Count < 3)
        {
            return;
        }

        var hooksColumn = this.WorkspaceGrid.ColumnDefinitions[2];
        if (isOpen)
        {
            var width = this.lastHooksColumnWidth >= 240 ? this.lastHooksColumnWidth : 320;
            hooksColumn.MinWidth = 240;
            hooksColumn.Width = new GridLength(width, GridUnitType.Pixel);
        }
        else
        {
            if (hooksColumn.Width.IsAbsolute && hooksColumn.Width.Value >= 240)
            {
                this.lastHooksColumnWidth = hooksColumn.Width.Value;
            }

            hooksColumn.MinWidth = 0;
            hooksColumn.Width = new GridLength(0, GridUnitType.Pixel);
        }
    }

    private async Task<string?> PickFolderAsync()
    {
        var folders = await this.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Выберите рабочий каталог проекта Freehand",
            AllowMultiple = false,
        });
        return folders.Count > 0 ? folders[0].Path.LocalPath : null;
    }

    private async Task<bool> AskMcpTrustAsync(McpTrustPrompt prompt)
    {
        return await Dispatcher.UIThread.InvokeAsync(async () =>
        {
            var dialog = new McpTrustDialog(prompt);
            return await dialog.ShowDialog<bool>(this);
        });
    }

    private void OnGlobalKeyDown(object? sender, KeyEventArgs e)
    {
        if (this.DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        if (vm.IsModelPickerOpen)
        {
            if (e.Key == Key.Escape)
            {
                vm.CloseModelPickerCommand.Execute(null);
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Enter)
            {
                vm.ConfirmModelPickerCommand.Execute(null);
                e.Handled = true;
                return;
            }
        }

        // Ctrl+B — свернуть/развернуть Drawer Menu.
        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.B)
        {
            vm.ToggleDrawerCommand.Execute(null);
            e.Handled = true;
            return;
        }

        // Ctrl+P или Ctrl+M — быстрый выбор AI-модели.
        if (e.KeyModifiers == KeyModifiers.Control && (e.Key == Key.P || e.Key == Key.M))
        {
            vm.OpenModelPickerCommand.Execute(null);
            Dispatcher.UIThread.Post(() => this.ModelPickerSearchBox?.Focus());
            e.Handled = true;
            return;
        }

        // Ctrl+N — новая чистая сессия.
        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.N)
        {
            if (vm.NewSessionCommand.CanExecute(null))
            {
                vm.NewSessionCommand.Execute(null);
                e.Handled = true;
            }

            return;
        }

        // Alt+D — локальный голосовой ввод.
        if (e.KeyModifiers == KeyModifiers.Alt && e.Key == Key.D)
        {
            if (vm.Chat.ToggleVoiceCommand.CanExecute(null))
            {
                vm.Chat.ToggleVoiceCommand.Execute(null);
                e.Handled = true;
            }

            return;
        }

        // Esc — прерывание выполняемой задачи.
        if (e.Key == Key.Escape && vm.Chat.IsBusy)
        {
            vm.Chat.CancelTaskCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnModelPickerDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (this.DataContext is MainWindowViewModel vm)
        {
            vm.ConfirmModelPickerCommand.Execute(null);
        }
    }
}
