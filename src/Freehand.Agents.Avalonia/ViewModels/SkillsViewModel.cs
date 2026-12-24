using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Freehand.Agents.Host;
using Freehand.Core;

namespace Freehand.Agents.Avalonia.ViewModels;

/// <summary>Карточка скилла для отображения в разделе «Скиллы».</summary>
public sealed record SkillViewItem(
    SkillDefinition Definition,
    string Name,
    string Description,
    string CategoryBadge,
    string ChainText,
    string TagsText);

/// <summary>Найденный кандидат скилла для выбора в установщике.</summary>
public sealed class InstallSkillCandidateItem : ObservableObject
{
    private readonly Action onSelectionChanged;
    private bool isSelected;

    /// <summary>Создаёт элемент списка найденных скиллов.</summary>
    public InstallSkillCandidateItem(DiscoveredSkillCandidate candidate, Action onSelectionChanged)
    {
        this.Candidate = candidate;
        this.onSelectionChanged = onSelectionChanged;
        this.isSelected = true;
    }

    /// <summary>Описание найденного скилла.</summary>
    public DiscoveredSkillCandidate Candidate { get; }

    /// <summary>Выбран ли скилл для установки.</summary>
    public bool IsSelected
    {
        get => this.isSelected;
        set
        {
            if (this.SetProperty(ref this.isSelected, value))
            {
                this.onSelectionChanged();
            }
        }
    }

    /// <summary>Имя скилла.</summary>
    public string Name => this.Candidate.Name;

    /// <summary>Описание скилла.</summary>
    public string Description => this.Candidate.Description;

    /// <summary>Относительный путь внутри репозитория или папки.</summary>
    public string RelativePath => this.Candidate.RelativePath;

    /// <summary>Категория скилла.</summary>
    public string CategoryBadge => string.IsNullOrWhiteSpace(this.Candidate.Category) ? "general" : this.Candidate.Category;

    /// <summary>Установлен ли уже скилл с таким именем в целевой папке.</summary>
    public bool AlreadyInstalled => this.Candidate.AlreadyInstalled;

    /// <summary>Бейдж статуса установки.</summary>
    public string StatusBadge => this.Candidate.AlreadyInstalled ? "установлен" : "новый";
}

/// <summary>ViewModel раздела «Скиллы»: поиск, просмотр <c>SKILL.md</c>, запуск скилла в чате и установка из GitHub/папки.</summary>
public sealed class SkillsViewModel : ObservableObject, IDisposable
{
    private FreehandRuntime? runtime;
    private SkillDiscoveryResult? activeDiscovery;
    private string filterText = string.Empty;
    private SkillViewItem? selectedSkill;
    private string selectedSkillBody = string.Empty;
    private string skillTaskInput = string.Empty;
    private bool isInstallerOpen;
    private string installSourceInput = string.Empty;
    private int selectedInstallTargetIndex;
    private bool overwriteExistingSkills = true;
    private bool isSearchingSkills;
    private bool isInstallingSkills;
    private string installerStatusText = string.Empty;
    private bool isInstallerStatusError;
    private bool isConfirmingDelete;
    private string deleteErrorText = string.Empty;

    /// <summary>Создаёт ViewModel скиллов.</summary>
    public SkillsViewModel()
    {
        this.InstallTargetOptions =
        [
            "Системная папка (~/.freehand/skills)",
            "Папка проекта (.freehand/skills)",
        ];
        this.RefreshCommand = new RelayCommand(this.ReloadAndRefresh);
        this.OpenBuilderCommand = new AsyncRelayCommand(
            () => this.OpenBuilderHandler?.Invoke() ?? Task.CompletedTask,
            () => this.WorkflowEnabled && !this.IsBusyInstaller && this.CanOpenBuilder);
        this.RunSkillInChatCommand = new RelayCommand(this.RunSelectedSkill, () => this.SelectedSkill is not null);
        this.DeleteSkillCommand = new RelayCommand(() => this.IsConfirmingDelete = true, () => this.GetDeleteTarget() is not null);
        this.CancelDeleteCommand = new RelayCommand(() => this.IsConfirmingDelete = false);
        this.ConfirmDeleteCommand = new RelayCommand(this.DeleteSelectedSkill);
        this.ToggleInstallerCommand = new RelayCommand(() => this.IsInstallerOpen = !this.IsInstallerOpen);
        this.BrowseSkillSourceFolderCommand = new AsyncRelayCommand(this.BrowseSkillSourceFolderAsync, () => !this.IsBusyInstaller);
        this.DiscoverSkillsCommand = new AsyncRelayCommand(this.DiscoverSkillsAsync, () => !this.IsBusyInstaller && this.runtime is not null && !string.IsNullOrWhiteSpace(this.InstallSourceInput));
        this.InstallSelectedSkillsCommand = new AsyncRelayCommand(this.InstallSelectedSkillsAsync, () => !this.IsBusyInstaller && this.runtime is not null && this.SelectedDiscoveredCount > 0);
        this.SelectAllDiscoveredCommand = new RelayCommand(() => this.SetAllDiscoveredSelection(true), () => this.HasDiscoveredSkills);
        this.DeselectAllDiscoveredCommand = new RelayCommand(() => this.SetAllDiscoveredSelection(false), () => this.HasDiscoveredSkills);
    }

    /// <summary>Диалог выбора локальной папки со скиллами, подключаемый из <c>MainWindow</c>.</summary>
    public Func<Task<string?>>? PickFolderHandler { get; set; }
    public Func<Task>? OpenBuilderHandler { get; set; }
    public IAsyncRelayCommand OpenBuilderCommand { get; }
    public bool WorkflowEnabled => this.runtime?.Settings.Workflow.Enabled == true;
    internal bool CanOpenBuilder { get; set; } = true;

    /// <summary>Опциональный <see cref="HttpClient"/> для загрузки GitHub-архивов (удобно для тестов).</summary>
    public HttpClient? HttpClientOverride { get; set; }

    /// <summary>Запрос на запуск скилла в основном чате (имя скилла, текст задачи).</summary>
    public event Action<string, string>? SkillRunRequested;

    /// <summary>Вызывается после установки или перезагрузки скиллов.</summary>
    public event Action? SkillsChanged;

    /// <summary>Отфильтрованные скиллы.</summary>
    public ObservableCollection<SkillViewItem> Skills { get; } = [];

    /// <summary>Найденные кандидаты скиллов из указанного GitHub-репозитория или локальной папки.</summary>
    public ObservableCollection<InstallSkillCandidateItem> DiscoveredSkills { get; } = [];

    /// <summary>Варианты целевого каталога установки.</summary>
    public IReadOnlyList<string> InstallTargetOptions { get; }

    /// <summary>Строка поиска по имени, категории, тегам или описанию.</summary>
    public string FilterText
    {
        get => this.filterText;
        set
        {
            if (this.SetProperty(ref this.filterText, value))
            {
                this.Refresh();
            }
        }
    }

    /// <summary>Выбранный скилл.</summary>
    public SkillViewItem? SelectedSkill
    {
        get => this.selectedSkill;
        set
        {
            if (this.SetProperty(ref this.selectedSkill, value))
            {
                this.RunSkillInChatCommand.NotifyCanExecuteChanged();
                this.IsConfirmingDelete = false;
                this.DeleteErrorText = string.Empty;
                this.DeleteSkillCommand.NotifyCanExecuteChanged();
                this.OnPropertyChanged(nameof(this.DeleteSkillHint));
                this.OnPropertyChanged(nameof(this.DeleteConfirmationText));
                this.LoadSelectedBody();
            }
        }
    }

    /// <summary>Текст инструкций выбранного <c>SKILL.md</c>.</summary>
    public string SelectedSkillBody
    {
        get => this.selectedSkillBody;
        private set => this.SetProperty(ref this.selectedSkillBody, value);
    }

    /// <summary>Текст задачи, передаваемой при запуске скилла.</summary>
    public string SkillTaskInput
    {
        get => this.skillTaskInput;
        set => this.SetProperty(ref this.skillTaskInput, value);
    }

    /// <summary>Показано ли подтверждение удаления выбранного скилла.</summary>
    public bool IsConfirmingDelete
    {
        get => this.isConfirmingDelete;
        private set => this.SetProperty(ref this.isConfirmingDelete, value);
    }

    /// <summary>Вопрос подтверждения с именем скилла и тем, что будет удалено.</summary>
    public string DeleteConfirmationText
    {
        get
        {
            if (this.GetDeleteTarget() is not { } target)
            {
                return string.Empty;
            }

            var what = Directory.Exists(target.Path) ? "Папка будет удалена" : "Файл будет удалён";
            return $"Удалить скилл «{this.selectedSkill!.Name}»? {what} безвозвратно: {target.Path}";
        }
    }

    /// <summary>Подсказка, почему выбранный скилл нельзя удалить; <see langword="null"/>, если можно.</summary>
    public string? DeleteSkillHint => this.selectedSkill is not null && this.GetDeleteTarget() is null
        ? "Скилл из внешней папки — удалите его там"
        : null;

    /// <summary>Сообщение о неудачном удалении.</summary>
    public string DeleteErrorText
    {
        get => this.deleteErrorText;
        private set => this.SetProperty(ref this.deleteErrorText, value);
    }

    /// <summary>Показать подтверждение удаления выбранного скилла.</summary>
    public IRelayCommand DeleteSkillCommand { get; }

    /// <summary>Закрыть подтверждение без удаления.</summary>
    public IRelayCommand CancelDeleteCommand { get; }

    /// <summary>Удалить выбранный скилл после подтверждения.</summary>
    public IRelayCommand ConfirmDeleteCommand { get; }

    /// <summary>Открыта ли панель установщика скиллов.</summary>
    public bool IsInstallerOpen
    {
        get => this.isInstallerOpen;
        set => this.SetProperty(ref this.isInstallerOpen, value);
    }

    /// <summary>Источник скиллов: GitHub URL (<c>owner/repo</c>, <c>https://github.com/...</c>) или локальная папка.</summary>
    public string InstallSourceInput
    {
        get => this.installSourceInput;
        set
        {
            if (this.SetProperty(ref this.installSourceInput, value))
            {
                this.DiscoverSkillsCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>Индекс выбранной целевой папки (0 — системная, 1 — проект).</summary>
    public int SelectedInstallTargetIndex
    {
        get => this.selectedInstallTargetIndex;
        set
        {
            if (this.SetProperty(ref this.selectedInstallTargetIndex, value))
            {
                this.OnPropertyChanged(nameof(this.SelectedInstallTarget));
                this.OnPropertyChanged(nameof(this.TargetDirectoryHint));
            }
        }
    }

    /// <summary>Текущая целевая область установки скиллов.</summary>
    public SkillInstallTarget SelectedInstallTarget =>
        this.selectedInstallTargetIndex == 1 ? SkillInstallTarget.Project : SkillInstallTarget.System;

    /// <summary>Полный путь целевой папки установки для отображения пользователю.</summary>
    public string TargetDirectoryHint => this.runtime is null
        ? string.Empty
        : $"Каталог установки: {this.runtime.GetSkillsDirectory(this.SelectedInstallTarget)}";

    /// <summary>Перезаписывать ли уже установленные скиллы с тем же именем.</summary>
    public bool OverwriteExistingSkills
    {
        get => this.overwriteExistingSkills;
        set => this.SetProperty(ref this.overwriteExistingSkills, value);
    }

    /// <summary>Идёт ли поиск/загрузка скиллов из источника.</summary>
    public bool IsSearchingSkills
    {
        get => this.isSearchingSkills;
        private set
        {
            if (this.SetProperty(ref this.isSearchingSkills, value))
            {
                this.NotifyInstallerStateChanged();
            }
        }
    }

    /// <summary>Идёт ли копирование выбранных скиллов.</summary>
    public bool IsInstallingSkills
    {
        get => this.isInstallingSkills;
        private set
        {
            if (this.SetProperty(ref this.isInstallingSkills, value))
            {
                this.NotifyInstallerStateChanged();
            }
        }
    }

    /// <summary>Занят ли установщик поиском или установкой.</summary>
    public bool IsBusyInstaller => this.isSearchingSkills || this.isInstallingSkills;

    /// <summary>Статус или сообщение об ошибке установщика.</summary>
    public string InstallerStatusText
    {
        get => this.installerStatusText;
        private set => this.SetProperty(ref this.installerStatusText, value);
    }

    /// <summary>Является ли текущее сообщение установщика ошибкой.</summary>
    public bool IsInstallerStatusError
    {
        get => this.isInstallerStatusError;
        private set => this.SetProperty(ref this.isInstallerStatusError, value);
    }

    /// <summary>Найдены ли кандидаты скиллов для установки.</summary>
    public bool HasDiscoveredSkills => this.DiscoveredSkills.Count > 0;

    /// <summary>Количество отмеченных кандидатов скиллов.</summary>
    public int SelectedDiscoveredCount => this.DiscoveredSkills.Count(c => c.IsSelected);

    /// <summary>Подпись кнопки установки выбранных скиллов.</summary>
    public string InstallSelectedButtonText => $"Установить выбранные ({this.SelectedDiscoveredCount})";

    /// <summary>Перечитать и обновить список скиллов.</summary>
    public IRelayCommand RefreshCommand { get; }

    /// <summary>Перейти в чат и выполнить выбранный скилл.</summary>
    public IRelayCommand RunSkillInChatCommand { get; }

    /// <summary>Открыть или свернуть панель установщика скиллов.</summary>
    public IRelayCommand ToggleInstallerCommand { get; }

    /// <summary>Выбрать локальную папку со скиллами через системный диалог.</summary>
    public IAsyncRelayCommand BrowseSkillSourceFolderCommand { get; }

    /// <summary>Найти скиллы в указанном GitHub-репозитории или локальной папке.</summary>
    public IAsyncRelayCommand DiscoverSkillsCommand { get; }

    /// <summary>Установить отмеченные скиллы в целевую системную/проектную папку.</summary>
    public IAsyncRelayCommand InstallSelectedSkillsCommand { get; }

    /// <summary>Отметить все найденные скиллы.</summary>
    public IRelayCommand SelectAllDiscoveredCommand { get; }

    /// <summary>Снять выделение со всех найденных скиллов.</summary>
    public IRelayCommand DeselectAllDiscoveredCommand { get; }

    /// <summary>Привязывает runtime и загружает скиллы.</summary>
    public void AttachRuntime(FreehandRuntime nextRuntime)
    {
        this.runtime = nextRuntime;
        this.OnPropertyChanged(nameof(this.WorkflowEnabled));
        this.OpenBuilderCommand.NotifyCanExecuteChanged();
        this.OnPropertyChanged(nameof(this.TargetDirectoryHint));
        this.NotifyInstallerStateChanged();
        this.Refresh();
    }

    /// <summary>Обновляет отфильтрованный список скиллов.</summary>
    public void Refresh()
    {
        var previousName = this.selectedSkill?.Name;
        this.Skills.Clear();
        if (this.runtime is null)
        {
            return;
        }

        this.OnPropertyChanged(nameof(this.TargetDirectoryHint));

        var query = this.filterText.Trim();
        foreach (var sk in this.runtime.Skills.Skills)
        {
            var tags = sk.Tags is { Count: > 0 } ? string.Join(", ", sk.Tags) : string.Empty;
            if (query.Length > 0
                && !sk.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !sk.Description.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !(sk.Category?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
                && !tags.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var chain = sk.Chain is { Count: > 0 } ? $"Цепочка: {string.Join(" → ", sk.Chain)}" : string.Empty;
            this.Skills.Add(new SkillViewItem(
                sk,
                sk.Name,
                string.IsNullOrWhiteSpace(sk.Description) ? "(без описания)" : sk.Description,
                string.IsNullOrWhiteSpace(sk.Category) ? "general" : sk.Category,
                chain,
                tags));
        }

        this.SelectedSkill = this.Skills.FirstOrDefault(s => s.Name == previousName) ?? this.Skills.FirstOrDefault();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        this.activeDiscovery?.Dispose();
        this.activeDiscovery = null;
    }

    private (string Path, string Root)? GetDeleteTarget() => this.runtime is null || this.selectedSkill is null
        ? null
        : SkillRegistry.GetRemovalTarget(this.selectedSkill.Definition, this.runtime.SystemSkillsDirectory, this.runtime.ProjectSkillsDirectory);

    private void DeleteSelectedSkill()
    {
        if (this.runtime is null || this.selectedSkill is null)
        {
            return;
        }

        try
        {
            this.runtime.DeleteSkill(this.selectedSkill.Definition);
        }
        catch (Exception ex)
        {
            this.IsConfirmingDelete = false;
            this.DeleteErrorText = $"Не удалось удалить скилл: {ex.Message}";
            return;
        }

        this.Refresh();
        this.SkillsChanged?.Invoke();
    }

    private void ReloadAndRefresh()
    {
        this.runtime?.ReloadSkills();
        this.Refresh();
        this.SkillsChanged?.Invoke();
    }

    private async Task BrowseSkillSourceFolderAsync()
    {
        if (this.PickFolderHandler is null)
        {
            return;
        }

        var folder = await this.PickFolderHandler();
        if (string.IsNullOrWhiteSpace(folder))
        {
            return;
        }

        this.InstallSourceInput = folder;
        await this.DiscoverSkillsAsync();
    }

    private async Task DiscoverSkillsAsync()
    {
        if (this.runtime is null || string.IsNullOrWhiteSpace(this.InstallSourceInput))
        {
            return;
        }

        this.IsSearchingSkills = true;
        this.IsInstallerStatusError = false;
        this.InstallerStatusText = "Поиск скиллов в указанном источнике…";
        this.ClearActiveDiscovery();

        try
        {
            var target = this.SelectedInstallTarget;
            var source = this.InstallSourceInput.Trim();
            var discovery = await Task.Run(() =>
                this.runtime.DiscoverSkillsFromSourceAsync(source, target, this.HttpClientOverride));

            this.activeDiscovery = discovery;
            foreach (var candidate in discovery.Candidates)
            {
                this.DiscoveredSkills.Add(new InstallSkillCandidateItem(candidate, this.NotifySelectionChanged));
            }

            this.NotifySelectionChanged();
            if (discovery.Candidates.Count == 0)
            {
                this.InstallerStatusText = $"В источнике «{discovery.SourceLabel}» не найдено ни одного файла SKILL.md.";
            }
            else
            {
                this.InstallerStatusText = $"Найдено скиллов: {discovery.Candidates.Count} ({discovery.SourceLabel}). Отметьте нужные и нажмите «Установить».";
            }
        }
        catch (Exception ex)
        {
            this.IsInstallerStatusError = true;
            this.InstallerStatusText = $"Ошибка поиска скиллов: {ex.Message}";
        }
        finally
        {
            this.IsSearchingSkills = false;
        }
    }

    private async Task InstallSelectedSkillsAsync()
    {
        if (this.runtime is null)
        {
            return;
        }

        var selected = this.DiscoveredSkills
            .Where(c => c.IsSelected)
            .Select(c => c.Candidate)
            .ToList();
        if (selected.Count == 0)
        {
            return;
        }

        this.IsInstallingSkills = true;
        this.IsInstallerStatusError = false;
        this.InstallerStatusText = $"Установка скиллов ({selected.Count})…";

        try
        {
            var target = this.SelectedInstallTarget;
            var overwrite = this.OverwriteExistingSkills;
            var result = await Task.Run(() => this.runtime.InstallSkills(selected, target, overwrite));

            this.ClearActiveDiscovery();
            this.Refresh();
            this.SkillsChanged?.Invoke();

            var parts = new List<string>();
            if (result.InstalledNames.Count > 0)
            {
                parts.Add($"установлено: {result.InstalledNames.Count} ({string.Join(", ", result.InstalledNames)})");
            }

            if (result.UpdatedNames.Count > 0)
            {
                parts.Add($"обновлено: {result.UpdatedNames.Count} ({string.Join(", ", result.UpdatedNames)})");
            }

            if (result.SkippedNames.Count > 0)
            {
                parts.Add($"пропущено: {result.SkippedNames.Count}");
            }

            var summary = parts.Count > 0 ? string.Join("; ", parts) : "изменений нет";
            this.InstallerStatusText = $"✓ Готово ({summary}). Папка: {result.TargetDirectory}";
        }
        catch (Exception ex)
        {
            this.IsInstallerStatusError = true;
            this.InstallerStatusText = $"Ошибка установки скиллов: {ex.Message}";
        }
        finally
        {
            this.IsInstallingSkills = false;
        }
    }

    private void ClearActiveDiscovery()
    {
        this.DiscoveredSkills.Clear();
        this.activeDiscovery?.Dispose();
        this.activeDiscovery = null;
        this.NotifySelectionChanged();
    }

    private void SetAllDiscoveredSelection(bool isSelected)
    {
        foreach (var item in this.DiscoveredSkills)
        {
            item.IsSelected = isSelected;
        }

        this.NotifySelectionChanged();
    }

    private void NotifySelectionChanged()
    {
        this.OnPropertyChanged(nameof(this.HasDiscoveredSkills));
        this.OnPropertyChanged(nameof(this.SelectedDiscoveredCount));
        this.OnPropertyChanged(nameof(this.InstallSelectedButtonText));
        this.InstallSelectedSkillsCommand.NotifyCanExecuteChanged();
        this.SelectAllDiscoveredCommand.NotifyCanExecuteChanged();
        this.DeselectAllDiscoveredCommand.NotifyCanExecuteChanged();
    }

    private void NotifyInstallerStateChanged()
    {
        this.OpenBuilderCommand.NotifyCanExecuteChanged();
        this.OnPropertyChanged(nameof(this.IsBusyInstaller));
        this.BrowseSkillSourceFolderCommand.NotifyCanExecuteChanged();
        this.DiscoverSkillsCommand.NotifyCanExecuteChanged();
        this.InstallSelectedSkillsCommand.NotifyCanExecuteChanged();
    }

    private void LoadSelectedBody()
    {
        if (this.selectedSkill is null)
        {
            this.SelectedSkillBody = "Выберите скилл для просмотра инструкций SKILL.md.";
            return;
        }

        try
        {
            this.SelectedSkillBody = SkillRegistry.ReadBody(this.selectedSkill.Definition);
        }
        catch (Exception ex)
        {
            this.SelectedSkillBody = $"Не удалось прочитать SKILL.md: {ex.Message}";
        }
    }

    private void RunSelectedSkill()
    {
        if (this.selectedSkill is null)
        {
            return;
        }

        var task = this.skillTaskInput.Trim();
        this.SkillTaskInput = string.Empty;
        this.SkillRunRequested?.Invoke(this.selectedSkill.Name, task);
    }
}
