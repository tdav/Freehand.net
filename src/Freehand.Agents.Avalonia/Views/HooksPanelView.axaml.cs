using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Freehand.Agents.Avalonia.ViewModels;

namespace Freehand.Agents.Avalonia.Views;

/// <summary>Правая боковая панель с лентой хуков AGENT-HOOKS-0.1 и инспектором их JSON-подробностей.</summary>
public partial class HooksPanelView : UserControl
{
    private HooksPanelViewModel? subscribedVm;

    /// <summary>Создаёт панель хуков.</summary>
    public HooksPanelView()
    {
        this.InitializeComponent();
        this.DataContextChanged += this.OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (this.subscribedVm is not null)
        {
            this.subscribedVm.PropertyChanged -= this.OnViewModelPropertyChanged;
            this.subscribedVm = null;
        }

        if (this.DataContext is HooksPanelViewModel vm)
        {
            this.subscribedVm = vm;
            vm.PropertyChanged += this.OnViewModelPropertyChanged;
            this.UpdateDetailsRowHeight(vm.HasSelectedHook);
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(HooksPanelViewModel.HasSelectedHook) && sender is HooksPanelViewModel vm)
        {
            Dispatcher.UIThread.Post(() => this.UpdateDetailsRowHeight(vm.HasSelectedHook));
        }
    }

    private void UpdateDetailsRowHeight(bool hasSelected)
    {
        if (this.HooksSplitGrid is null || this.HooksSplitGrid.RowDefinitions.Count < 3)
        {
            return;
        }

        var detailsRow = this.HooksSplitGrid.RowDefinitions[2];
        if (hasSelected)
        {
            detailsRow.MinHeight = 180;
            detailsRow.Height = new GridLength(1, GridUnitType.Star);
        }
        else
        {
            detailsRow.MinHeight = 0;
            detailsRow.Height = new GridLength(0, GridUnitType.Pixel);
        }
    }

    private async void OnCopyJsonClicked(object? sender, RoutedEventArgs e)
    {
        if (this.DataContext is not HooksPanelViewModel vm || vm.SelectedHook is null)
        {
            return;
        }

        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null)
        {
            return;
        }

        await clipboard.SetTextAsync(vm.SelectedHook.PayloadJson);
        vm.CopyStatus = "Скопировано";
    }
}
