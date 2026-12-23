using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Freehand.Agents.Avalonia.Services;
using Freehand.Agents.Avalonia.ViewModels;
using Freehand.Agents.Avalonia.Views;
using Freehand.Agents.Host;
using Freehand.Core;
using Freehand.Tts.Audio;

namespace Freehand.Agents.Avalonia;

/// <summary>Приложение Freehand Desktop с темой Swiss Editorial.</summary>
public partial class App : Application
{
    /// <summary>Сервис дизайн-системы Swiss Editorial из встроенного <c>design.json</c>.</summary>
    public SwissBlueThemeService ThemeService { get; } = new();

    /// <inheritdoc/>
    public override void Initialize()
    {
        // Токены загружаются до подключения стилей, чтобы все DynamicResource сразу разрешились.
        this.ThemeService.ApplyTo(this);
        AvaloniaXamlLoader.Load(this);
    }

    /// <inheritdoc/>
    public override void OnFrameworkInitializationCompleted()
    {
        if (this.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            Dispatcher.UIThread.UnhandledException += (_, args) =>
            {
                FreehandLogging.RecordStandaloneError(
                    args.Exception,
                    "Dispatcher.UIThread.UnhandledException",
                    "freehand-desktop");
            };

            var viewModel = new MainWindowViewModel(Program.StartupOptions, AppContext.BaseDirectory,
                speechOutput: new SupertonicSpeechOutput());
            // Применяем сохранённую палитру до создания окна, чтобы при старте не мигала другая тема.
            viewModel.Theme.Load(FreehandPaths.Home());
            var window = new MainWindow { DataContext = viewModel };
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            desktop.MainWindow = window;
            desktop.ShutdownRequested += (_, _) => viewModel.ShutdownSynchronously();
            desktop.Exit += (_, _) => viewModel.ShutdownSynchronously();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
