using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;
using Freehand.Agents.Avalonia.ViewModels;

namespace Freehand.Agents.Avalonia.Views;

/// <summary>Представление раздела «Сессии и детали» с круговыми диаграммами расхода токенов.</summary>
public partial class SessionsView : UserControl
{
    /// <summary>Создаёт представление детализации сессий.</summary>
    public SessionsView()
    {
        this.InitializeComponent();
    }

    /// <inheritdoc/>
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        this.ActualThemeVariantChanged += this.OnThemeVariantChanged;
        if (this.DataContext is SessionsViewModel vm)
        {
            vm.UpdateTheme(this.ActualThemeVariant == ThemeVariant.Dark);
        }
    }

    /// <inheritdoc/>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        this.ActualThemeVariantChanged -= this.OnThemeVariantChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnThemeVariantChanged(object? sender, EventArgs e)
    {
        if (this.DataContext is SessionsViewModel vm)
        {
            vm.UpdateTheme(this.ActualThemeVariant == ThemeVariant.Dark);
        }
    }
}
