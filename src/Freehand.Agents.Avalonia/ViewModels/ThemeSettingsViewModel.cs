using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Freehand.Agents.Avalonia.Services;

namespace Freehand.Agents.Avalonia.ViewModels;

/// <summary>Предпросмотр темы до подтверждения. Выбор хранится в профиле Freehand.</summary>
public sealed class ThemeSettingsViewModel : ObservableObject
{
    private readonly Action<ThemeMode> preview;
    private string? settingsFile;
    private ThemeMode saved;
    private ThemeMode current;
    private string statusMessage = string.Empty;

    public ThemeSettingsViewModel(Action<ThemeMode> preview)
    {
        this.preview = preview;
        this.SaveCommand = new RelayCommand(this.Save, () => this.HasChanges);
        this.CancelCommand = new RelayCommand(() => this.preview(this.saved), () => this.HasChanges);
    }

    public bool IsSystem => this.current == ThemeMode.System;
    public bool IsLight => this.current == ThemeMode.Light;
    public bool IsDark => this.current == ThemeMode.Dark;
    public bool HasChanges => this.current != this.saved;

    public IRelayCommand SaveCommand { get; }
    public IRelayCommand CancelCommand { get; }
    public string StatusMessage
    {
        get => this.statusMessage;
        private set => this.SetProperty(ref this.statusMessage, value);
    }

    internal void Load(string home)
    {
        var path = Path.Combine(home, "desktop-theme.txt");
        if (path == this.settingsFile)
        {
            return;
        }

        this.settingsFile = path;
        this.saved = ThemeMode.System;
        try
        {
            if (File.Exists(path) && Enum.TryParse<ThemeMode>(File.ReadAllText(path).Trim(), out var mode)
                && Enum.IsDefined(mode))
            {
                this.saved = mode;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            this.preview(this.saved);
            this.StatusMessage = $"Не удалось прочитать тему. {ex.Message}";
            return;
        }

        this.preview(this.saved);
    }

    internal void UpdateSelection(ThemeMode mode)
    {
        this.current = mode;
        this.StatusMessage = this.HasChanges ? "Предпросмотр темы" : string.Empty;
        this.OnPropertyChanged(nameof(this.IsSystem));
        this.OnPropertyChanged(nameof(this.IsLight));
        this.OnPropertyChanged(nameof(this.IsDark));
        this.OnPropertyChanged(nameof(this.HasChanges));
        this.SaveCommand.NotifyCanExecuteChanged();
        this.CancelCommand.NotifyCanExecuteChanged();
    }

    private void Save()
    {
        if (this.settingsFile is null)
        {
            return;
        }

        try
        {
            File.WriteAllText(this.settingsFile, this.current.ToString());
            this.saved = this.current;
            this.UpdateSelection(this.current);
            this.StatusMessage = "Тема сохранена";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            this.StatusMessage = $"Не удалось сохранить тему. {ex.Message}";
        }
    }
}
