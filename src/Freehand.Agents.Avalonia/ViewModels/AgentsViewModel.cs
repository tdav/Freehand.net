using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Freehand.Agents.Host;
using Freehand.Core.Designer;

namespace Freehand.Agents.Avalonia.ViewModels;

/// <summary>Строка списка слева: агент или граф.</summary>
public sealed partial class DesignerListItem(string key, string name) : ObservableObject
{
    public string Key { get; } = key;
    public string Name { get; } = name;
    public string? Error { get; init; }
    public bool IsBroken => this.Error is not null;
    [ObservableProperty] public partial bool IsSelected { get; set; }
    [ObservableProperty] public partial bool IsDirty { get; set; }
}

/// <summary>Галочка списка (скилл или MCP-сервер).</summary>
public sealed partial class CheckItem(string name, bool isChecked) : ObservableObject
{
    public string Name { get; } = name;
    public string? Note { get; init; }
    public string Label => this.Note is null ? this.Name : $"{this.Name} — {this.Note}";
    [ObservableProperty] public partial bool IsChecked { get; set; } = isChecked;
}

/// <summary>Правка агента в боковой карточке до сохранения.</summary>
public sealed partial class AgentEditor : ObservableObject
{
    public const string ChatModel = "как в чате";

    public AgentEditor(AgentDefinition agent, IEnumerable<string> skills, IEnumerable<string> mcpConfigured,
        IReadOnlyList<McpServerStatus> mcpStatuses, IEnumerable<string> models)
    {
        this.Original = agent;
        this.Name = agent.Name;
        this.Description = agent.Description;
        this.Prompt = agent.Prompt;
        this.Model = string.IsNullOrEmpty(agent.Model) ? ChatModel : agent.Model;
        this.CanRead = agent.Tools.Contains(AgentTools.FileRead);
        this.CanWrite = agent.Tools.Contains(AgentTools.FileWrite);
        this.CanShell = agent.Tools.Contains(AgentTools.Shell);
        this.CanSandbox = agent.Tools.Contains(AgentTools.Sandbox);
        this.CanSearch = agent.Tools.Contains(AgentTools.WebSearch);
        this.IsAsk = agent.Approval == AgentApproval.Ask;
        this.IsAuto = !this.IsAsk;

        // Названные в файле, но сейчас не найденные скиллы и серверы остаются в списке: сохранение их не теряет.
        var granted = agent.Tools.Where(t => t.StartsWith(AgentTools.McpPrefix, StringComparison.Ordinal))
            .Select(t => t[AgentTools.McpPrefix.Length..]).ToList();
        this.Skills = [.. skills.Union(agent.Skills).Select(s => new CheckItem(s, agent.Skills.Contains(s)))];
        // Настроенные и те, что известны только по статусам (встроенные провайдеры). Имена — без учёта регистра, как в настройках.
        this.McpServers = [.. mcpConfigured.Concat(mcpStatuses.Select(s => s.Name)).Concat(granted)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .Select(name => new CheckItem(name, granted.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                Note = mcpStatuses.Any(s => s.Connected && s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ? null : "не подключён",
            })];
        this.Models = [.. new[] { ChatModel }.Concat(models).Append(this.Model).Distinct()];
        this.Folders = [.. agent.Folders];
        this.Sites = [.. agent.Sites];
        this.saved = AgentStore.Format(this.ToDefinition());

        this.PropertyChanged += (_, _) => this.Changed?.Invoke();
        this.Folders.CollectionChanged += (_, _) => this.Changed?.Invoke();
        this.Sites.CollectionChanged += (_, _) => this.Changed?.Invoke();
        foreach (var item in this.Skills.Concat(this.McpServers))
        {
            item.PropertyChanged += (_, _) => this.Changed?.Invoke();
        }
    }

    /// <summary>Что-то в карточке изменилось.</summary>
    public event Action? Changed;

    private readonly string saved;

    public AgentDefinition Original { get; }
    public ObservableCollection<CheckItem> Skills { get; }
    public ObservableCollection<CheckItem> McpServers { get; }
    public IReadOnlyList<string> Models { get; }
    public ObservableCollection<string> Folders { get; }
    public ObservableCollection<string> Sites { get; }
    public bool HasSkills => this.Skills.Count > 0;
    public bool HasMcpServers => this.McpServers.Count > 0;

    [ObservableProperty] public partial string Name { get; set; }
    [ObservableProperty] public partial string Description { get; set; }
    [ObservableProperty] public partial string Prompt { get; set; }
    [ObservableProperty] public partial string Model { get; set; }
    [ObservableProperty] public partial bool CanRead { get; set; }
    [ObservableProperty] public partial bool CanWrite { get; set; }
    [ObservableProperty] public partial bool CanShell { get; set; }
    [ObservableProperty] public partial bool CanSandbox { get; set; }
    [ObservableProperty] public partial bool CanSearch { get; set; }
    [ObservableProperty] public partial bool IsAsk { get; set; }
    [ObservableProperty] public partial bool IsAuto { get; set; }
    [ObservableProperty] public partial string NewFolder { get; set; } = string.Empty;
    [ObservableProperty] public partial string NewSite { get; set; } = string.Empty;

    public bool IsDirty => AgentStore.Format(this.ToDefinition()) != this.saved;

    public AgentDefinition ToDefinition()
    {
        var tools = new (bool On, string Tool)[]
        {
            (this.CanRead, AgentTools.FileRead),
            (this.CanWrite, AgentTools.FileWrite),
            (this.CanShell, AgentTools.Shell),
            (this.CanSandbox, AgentTools.Sandbox),
            (this.CanSearch, AgentTools.WebSearch),
        }.Where(t => t.On).Select(t => t.Tool)
            .Concat(this.McpServers.Where(s => s.IsChecked).Select(s => AgentTools.McpPrefix + s.Name));

        // Набранная, но не добавленная кнопкой «+» строка тоже входит в список: иначе ограничение молча пропадёт.
        return this.Original with
        {
            Name = this.Name,
            Description = this.Description,
            Prompt = this.Prompt,
            Model = this.Model == ChatModel ? null : this.Model,
            Tools = [.. tools],
            Skills = [.. this.Skills.Where(s => s.IsChecked).Select(s => s.Name)],
            Approval = this.IsAsk ? AgentApproval.Ask : AgentApproval.Auto,
            Folders = [.. this.Folders.Append(this.NewFolder.Trim()).Where(f => f.Length > 0).Distinct()],
            Sites = [.. this.Sites.Append(this.NewSite.Trim()).Where(s => s.Length > 0).Distinct()],
        };
    }

    [RelayCommand]
    private void AddFolder()
    {
        if (this.NewFolder.Trim() is { Length: > 0 } folder && !this.Folders.Contains(folder))
        {
            this.Folders.Add(folder);
        }

        this.NewFolder = string.Empty;
    }

    [RelayCommand]
    private void AddSite()
    {
        if (this.NewSite.Trim() is { Length: > 0 } site && !this.Sites.Contains(site))
        {
            this.Sites.Add(site);
        }

        this.NewSite = string.Empty;
    }

    [RelayCommand]
    private void RemoveFolder(string folder) => this.Folders.Remove(folder);

    [RelayCommand]
    private void RemoveSite(string site) => this.Sites.Remove(site);
}

/// <summary>Раздел настроек «Агенты»: графы и агенты слева, холст в центре, свойства справа.</summary>
public sealed partial class AgentsViewModel : ObservableObject
{
    /// <summary>Встроенные команды чата: граф с таким именем не запустить по <c>/имя</c>.</summary>
    private static readonly string[] ChatCommands =
    [
        "allow", "approve", "archive", "cancel", "clear", "context", "deny", "details", "edit", "exclude", "exit", "help",
        "history", "include", "logs", "mail", "mcp", "model", "new-task", "pause", "quit", "resume", "retry", "return",
        "show", "skill", "skill-builder", "skills", "speak", "status", "stop", "tasks", "thinking", "voice", "workflow",
    ];

    /// <summary>Открытый граф: рисунок на холсте и то, что лежит на диске (<see langword="null"/> — ещё не сохранён).</summary>
    private sealed class OpenGraph(string directory, AgentGraph drawing, WorkflowGraph? saved)
    {
        public string Directory { get; } = directory;
        public AgentGraph Drawing { get; } = drawing;
        public WorkflowGraph? Saved { get; set; } = saved;
        public string Key => this.Saved?.FilePath ?? "new:" + this.Drawing.Name;
        public bool IsDirty => this.Saved is null || WorkflowGraphStore.Format(this.Drawing.ToGraph()) != WorkflowGraphStore.Format(this.Saved);
    }

    private readonly List<OpenGraph> opened = [];
    private readonly Dictionary<string, AgentEditor> drafts = new(StringComparer.Ordinal);
    private FreehandRuntime? runtime;
    private IReadOnlyList<AgentDefinition> agents = [];
    private IReadOnlyList<WorkflowGraph> graphs = [];
    private OpenGraph? current;
    private bool deletingGraph;

    /// <summary>Запрос запуска графа: (граф, агенты на момент запуска, текст задачи).</summary>
    public event Action<WorkflowGraph, IReadOnlyList<AgentDefinition>, string>? GraphRunRequested;

    public ObservableCollection<DesignerListItem> Graphs { get; } = [];
    public ObservableCollection<DesignerListItem> Agents { get; } = [];
    public ObservableCollection<GraphIssue> Issues { get; } = [];

    [ObservableProperty] public partial AgentGraph? Canvas { get; set; }
    [ObservableProperty] public partial AgentEditor? Editor { get; set; }
    [ObservableProperty] public partial AgentNode? SelectedNode { get; set; }
    [ObservableProperty] public partial AgentConnector? SelectedEdge { get; set; }
    [ObservableProperty] public partial DesignerListItem? Broken { get; set; }
    [ObservableProperty] public partial string BrokenText { get; set; } = string.Empty;
    [ObservableProperty] public partial string ErrorText { get; set; } = string.Empty;
    [ObservableProperty] public partial string DeleteConfirmationText { get; set; } = string.Empty;
    [ObservableProperty] public partial bool IsConfirmingDelete { get; set; }
    [ObservableProperty] public partial bool IsAskingTask { get; set; }
    [ObservableProperty] public partial string TaskText { get; set; } = string.Empty;
    [ObservableProperty] public partial string GraphName { get; set; } = string.Empty;
    [ObservableProperty] public partial int EdgeKind { get; set; }
    [ObservableProperty] public partial string EdgeText { get; set; } = string.Empty;
    [ObservableProperty] public partial string EdgeRepeats { get; set; } = string.Empty;

    public bool IsEmpty => this.Agents.Count == 0 && this.Graphs.Count == 0;
    public bool HasNoCanvas => this.Canvas is null && !this.IsEmpty;
    public bool IsDirty => this.current?.IsDirty == true;
    public bool HasIssues => this.Issues.Count > 0;
    public string IssuesText => this.Issues.Count is var n && n % 10 == 1 && n % 100 != 11 ? $"⚠ {n} ошибка"
        : n % 10 is >= 2 and <= 4 && n % 100 is < 12 or > 14 ? $"⚠ {n} ошибки" : $"⚠ {n} ошибок";
    /// <summary>Запуск берёт агентов с диска: пока в карточке агента из графа есть правки, показанное не совпадает с тем, что выполнится.</summary>
    public string UnsavedText
    {
        get
        {
            var names = this.current?.Drawing.AgentNodes.Select(n => n.Agent).Distinct().Where(this.IsUnsaved).ToList();
            return names switch
            {
                null or { Count: 0 } => string.Empty,
                [var name] => $"Сохраните агента {name}",
                _ => $"Сохраните агентов: {string.Join(", ", names)}",
            };
        }
    }

    /// <summary>
    /// То же для запуска по имени из чата, где открыт может быть и другой граф: что сохранить до запуска; пусто — мешать нечему.
    /// </summary>
    /// <param name="name">Имя графа из команды.</param>
    /// <param name="onDisk">Граф с этим именем на диске; <see langword="null"/> — его там нет.</param>
    public string UnsavedBeforeRun(string name, WorkflowGraph? onDisk)
    {
        // Графа на диске нет — возможно, это новый или переименованный рисунок, который ещё не сохранён.
        if (this.opened.Any(o => o.Directory == this.runtime?.WorkingDirectory && o.IsDirty && (onDisk is null
            ? AgentStore.NormalizeName(o.Drawing.Name ?? string.Empty) == name
            : o.Saved?.FilePath == onDisk.FilePath)))
        {
            return $"Сохраните граф {name}";
        }

        var names = onDisk?.Nodes.Select(n => n.Agent).Distinct().Where(this.IsUnsaved).ToList();
        return names is not { Count: > 0 } ? string.Empty
            : names.Count == 1 ? $"Сохраните агента {names[0]}" : $"Сохраните агентов: {string.Join(", ", names)}";
    }

    public bool CanRun => this.current is { IsDirty: false } && this.Issues.Count == 0 && this.UnsavedText.Length == 0;
    public bool ShowEdge => this.SelectedEdge is not null;
    public bool ShowAgent => this.Editor is not null && !this.ShowEdge && this.Broken is null;
    public bool ShowGraph => this.Canvas is not null && !this.ShowEdge && this.Editor is null && this.Broken is null;
    public bool ShowNothing => !this.ShowEdge && !this.ShowAgent && !this.ShowGraph && this.Broken is null;
    public bool ShowNodeDelete => this.ShowAgent && this.SelectedNode is not null;
    public bool IsBrokenAgent => this.Broken is not null && this.Agents.Contains(this.Broken);

    public void AttachRuntime(FreehandRuntime runtime)
    {
        this.runtime = runtime;
        this.Refresh();
    }

    /// <summary>
    /// Перечитать агентов и графы с диска. Вызывается и после каждого ответа чата, поэтому ничего из того, чем занят
    /// человек, не сбрасывает: строку задачи, выбор, карточку с правками; не изменившийся на диске граф не пересоздаётся.
    /// </summary>
    public void Refresh()
    {
        if (this.runtime is null)
        {
            return;
        }

        var directory = this.runtime.WorkingDirectory;
        this.agents = AgentStore.Discover(directory, this.runtime.HomeDirectory);
        this.graphs = WorkflowGraphStore.Discover(directory, this.runtime.HomeDirectory);

        // Чистые копии, разошедшиеся с диском, перечитываются; несохранённые переживают и смену раздела.
        this.opened.RemoveAll(o => o.Directory != directory
            || (!o.IsDirty && !this.graphs.Any(g => g.FilePath == o.Saved!.FilePath
                && g.Error is null && WorkflowGraphStore.Format(g) == WorkflowGraphStore.Format(o.Saved))));
        this.RebuildLists();

        var broken = this.Broken;
        if (this.current is { } open && !this.opened.Contains(open))
        {
            // Файл открытого графа изменился или исчез: рисунок заменяется, выбор и строка задачи остаются.
            var nodeId = this.SelectedNode?.Id;
            var edge = this.SelectedEdge is { Start.Parent: AgentNode from, End.Parent: AgentNode to } ? (from.Id, to.Id) : default;
            var asking = this.IsAskingTask;
            var key = open.Key;
            this.current = null;
            this.Canvas = null;
            this.SelectedNode = null;
            this.SelectedEdge = null;
            if (this.Graphs.FirstOrDefault(g => g.Key == key && !g.IsBroken) is { } same)
            {
                this.OpenGraphItem(same);
                this.IsAskingTask = asking;
                if (this.Canvas!.AgentNodes.FirstOrDefault(n => n.Id == nodeId) is { } node)
                {
                    this.Canvas.Select(node, null);
                }
                else if (this.Canvas.Links.FirstOrDefault(l => ((AgentNode)l.Start!.Parent!).Id == edge.Item1
                    && ((AgentNode)l.End!.Parent!).Id == edge.Item2) is { } link)
                {
                    this.Canvas.Select(null, link);
                }
            }
        }

        if (this.current is null && broken is null && this.Graphs.FirstOrDefault(g => !g.IsBroken) is { } first)
        {
            this.OpenGraphItem(first);
        }

        if (this.Editor is { } editor)
        {
            var agent = this.agents.FirstOrDefault(a => a.Name == editor.Original.Name);
            if (agent is null)
            {
                this.Editor = null;
            }
            else if (agent.FilePath != editor.Original.FilePath // другой проект или корень
                || (!editor.IsDirty && (agent.Error is not null || AgentStore.Format(agent) != AgentStore.Format(editor.Original))))
            {
                this.ShowAgentCard(agent.Name);
            }
        }

        // Исправленный на диске файл перестаёт быть «ошибочным».
        if (broken is not null)
        {
            this.Broken = null;
            if (this.Agents.Concat(this.Graphs).FirstOrDefault(i => i.Key == broken.Key && i.IsBroken) is { } still)
            {
                this.ShowBroken(still);
            }
        }

        this.Revalidate();
    }

    [RelayCommand]
    private void CreateFromTemplate()
    {
        if (this.runtime is null)
        {
            return;
        }

        this.Guard(() =>
        {
            foreach (var template in AgentStore.Templates.Where(t => this.agents.All(a => a.Name != t.Name)))
            {
                AgentStore.Save(template with { IsProject = true }, this.runtime.WorkingDirectory, this.runtime.HomeDirectory);
            }
        });
        this.Refresh();
    }

    [RelayCommand]
    private void NewAgent()
    {
        if (this.runtime is null)
        {
            return;
        }

        var n = 1;
        while (this.agents.Any(a => a.Name == $"agent-{n}"))
        {
            n++;
        }

        this.Guard(() => AgentStore.Save(
            new AgentDefinition($"agent-{n}", string.Empty, "Ты — помощник.", [], null, [AgentTools.FileRead], AgentApproval.Ask, [], [], IsProject: true),
            this.runtime.WorkingDirectory, this.runtime.HomeDirectory));
        this.Refresh();
        if (this.Agents.FirstOrDefault(a => a.Name == $"agent-{n}") is { } item)
        {
            this.SelectAgent(item);
        }
    }

    [RelayCommand]
    private void NewGraph()
    {
        if (this.runtime is null)
        {
            return;
        }

        var n = 1;
        while (this.Graphs.Any(g => g.Name == $"graph-{n}"))
        {
            n++;
        }

        var draft = new OpenGraph(this.runtime.WorkingDirectory, new AgentGraph { Name = $"graph-{n}", IsProject = true }, null);
        this.opened.Add(draft);
        this.RebuildLists();
        this.OpenGraphItem(this.Graphs.First(g => g.Key == draft.Key));
    }

    [RelayCommand]
    private void SelectGraph(DesignerListItem item)
    {
        this.ResetPanel();
        this.OpenGraphItem(item);
    }

    [RelayCommand]
    private void SelectAgent(DesignerListItem item)
    {
        this.ResetPanel();
        this.Canvas?.Select(null, null);
        if (item.IsBroken)
        {
            this.ShowBroken(item);
        }
        else
        {
            this.ShowAgentCard(item.Name);
        }

        this.NotifyState();
    }

    [RelayCommand]
    private void AddToCanvas(DesignerListItem item)
    {
        var count = this.Canvas?.AgentNodes.Count() ?? 0;
        this.AddNode(item, 40 + (count % 3 * 280), 80 + (count / 3 * 200));
    }

    public void AddNode(DesignerListItem item, double x, double y)
    {
        if (item.IsBroken)
        {
            this.SelectAgent(item);
            return;
        }

        if (this.Canvas is null)
        {
            this.NewGraph();
        }

        if (this.Canvas is { } canvas)
        {
            this.ResetPanel();
            canvas.Select(canvas.AddNode(item.Name, x, y), null);
        }
    }

    [RelayCommand]
    private void SaveGraph()
    {
        if (this.runtime is null || this.current is not { } open)
        {
            return;
        }

        this.ErrorText = string.Empty;
        this.Guard(() =>
        {
            var graph = open.Drawing.ToGraph();
            var name = AgentStore.NormalizeName(graph.Name);
            if (this.graphs.Any(g => g.Name == name && g.FilePath != open.Saved?.FilePath))
            {
                throw new InvalidOperationException($"Граф «{name}» уже есть — выберите другое имя");
            }

            var saved = WorkflowGraphStore.Save(graph, this.runtime.WorkingDirectory, this.runtime.HomeDirectory);
            if (open.Saved is { } old && !string.Equals(old.FilePath, saved.FilePath, StringComparison.OrdinalIgnoreCase))
            {
                WorkflowGraphStore.Delete(old, this.runtime.WorkingDirectory, this.runtime.HomeDirectory);
            }

            open.Saved = saved;
            open.Drawing.Name = saved.Name;
            this.GraphName = saved.Name;
        });
        this.graphs = WorkflowGraphStore.Discover(this.runtime.WorkingDirectory, this.runtime.HomeDirectory);
        this.RebuildLists();
        this.Revalidate();
    }

    [RelayCommand]
    private void Run()
    {
        // Файлы агентов могли измениться, пока раздел был открыт.
        this.Refresh();
        this.IsAskingTask = this.CanRun;
    }

    [RelayCommand]
    private void CancelRun() => this.IsAskingTask = false;

    [RelayCommand]
    private void StartRun()
    {
        var task = this.TaskText.Trim();
        if (task.Length == 0)
        {
            return;
        }

        this.Refresh();
        if (!this.CanRun)
        {
            return;
        }

        this.IsAskingTask = false;
        this.TaskText = string.Empty;
        this.GraphRunRequested?.Invoke(this.current!.Saved!, this.agents, task);
    }

    [RelayCommand]
    private void DeleteSelection() => this.Canvas?.DeleteSelected();

    [RelayCommand]
    private void SaveAgent()
    {
        if (this.runtime is null || this.Editor is not { } editor)
        {
            return;
        }

        var (directory, home) = (this.runtime.WorkingDirectory, this.runtime.HomeDirectory);
        var oldName = editor.Original.Name;
        var name = AgentStore.NormalizeName(editor.Name);
        this.ErrorText = string.Empty;
        this.Guard(() =>
        {
            if (name != oldName && this.agents.Any(a => a.Name == name))
            {
                throw new InvalidOperationException($"Агент «{name}» уже есть — выберите другое имя");
            }

            AgentStore.Save(editor.ToDefinition(), directory, home);
            if (name == oldName)
            {
                return;
            }

            AgentStore.Delete(editor.Original, directory, home);
            IReadOnlyList<GraphNode> Rename(IReadOnlyList<GraphNode> nodes) =>
                [.. nodes.Select(n => n.Agent == oldName ? n with { Agent = name } : n)];
            foreach (var graph in this.graphs.Where(g => g.Error is null && g.Nodes.Any(n => n.Agent == oldName)))
            {
                WorkflowGraphStore.Save(graph with { Nodes = Rename(graph.Nodes) }, directory, home);
            }

            foreach (var open in this.opened)
            {
                open.Saved = open.Saved is { } saved ? saved with { Nodes = Rename(saved.Nodes) } : null;
                foreach (var node in open.Drawing.AgentNodes.Where(n => n.Agent == oldName).ToList())
                {
                    node.Agent = name;
                }
            }
        });
        if (this.ErrorText.Length > 0)
        {
            return;
        }

        this.drafts.Remove(oldName);
        var selected = this.SelectedNode;
        this.Editor = null;
        this.Refresh();
        if (selected is null || this.Editor is null)
        {
            this.ShowAgentCard(name);
            this.NotifyState();
        }
    }

    [RelayCommand]
    private void RevertAgent()
    {
        if (this.Editor is { } editor)
        {
            this.drafts.Remove(editor.Original.Name);
            this.ErrorText = string.Empty;
            this.ShowAgentCard(editor.Original.Name);
            this.OnDraftChanged();
        }
    }

    [RelayCommand]
    private void AskDeleteAgent()
    {
        var name = this.Editor?.Original.Name ?? (this.IsBrokenAgent ? this.Broken!.Name : null);
        if (name is null)
        {
            return;
        }

        var used = this.graphs.Where(g => g.Nodes.Any(n => n.Agent == name)).Select(g => g.Name).ToList();
        this.deletingGraph = false;
        var folder = Path.GetDirectoryName(this.agents.FirstOrDefault(a => a.Name == name)?.FilePath);
        this.DeleteConfirmationText = $"Удалить агента «{name}»? Папка агента будет удалена безвозвратно: {folder}."
            + (used.Count > 0 ? $" Он стоит в графах: {string.Join(", ", used)} — после удаления в них будет ошибка «агента нет»." : string.Empty);
        this.IsConfirmingDelete = true;
    }

    [RelayCommand]
    private void AskDeleteGraph()
    {
        this.deletingGraph = true;
        this.DeleteConfirmationText = $"Удалить граф «{this.Canvas?.Name}»? Его файл будет удалён с диска, агенты останутся.";
        this.IsConfirmingDelete = true;
    }

    [RelayCommand]
    private void CancelDelete() => this.IsConfirmingDelete = false;

    [RelayCommand]
    private void ConfirmDelete()
    {
        if (this.runtime is null || !this.IsConfirmingDelete)
        {
            return;
        }

        this.IsConfirmingDelete = false;
        this.ErrorText = string.Empty;
        if (this.deletingGraph && this.current is { } open)
        {
            this.Guard(() =>
            {
                if (open.Saved is { } saved)
                {
                    WorkflowGraphStore.Delete(saved, this.runtime.WorkingDirectory, this.runtime.HomeDirectory);
                }

                this.opened.Remove(open);
                this.current = null;
                this.Canvas = null;
            });
        }
        else if (!this.deletingGraph)
        {
            var name = this.Editor?.Original.Name ?? (this.IsBrokenAgent ? this.Broken!.Name : null);
            if (this.agents.FirstOrDefault(a => a.Name == name) is { } agent)
            {
                this.Guard(() => AgentStore.Delete(agent, this.runtime.WorkingDirectory, this.runtime.HomeDirectory));
                if (this.ErrorText.Length == 0)
                {
                    this.drafts.Remove(agent.Name);
                    this.Editor = null;
                    this.Broken = null;
                    this.Canvas?.Select(null, null);
                }
            }
        }

        this.Refresh();
    }

    partial void OnGraphNameChanged(string value)
    {
        if (this.Canvas is { } canvas && canvas.Name != value)
        {
            canvas.Name = value;
            this.Revalidate();
        }
    }

    partial void OnEdgeKindChanged(int value) => this.ApplyCondition();

    partial void OnEdgeTextChanged(string value) => this.ApplyCondition();

    partial void OnEdgeRepeatsChanged(string value)
    {
        if (this.SelectedEdge is { } edge)
        {
            // Не число — 0: проверка схемы покажет ошибку, а не снимет предел молча.
            edge.MaxRepeats = string.IsNullOrWhiteSpace(value) ? null : int.TryParse(value, out var n) ? n : 0;
        }
    }

    private void ApplyCondition()
    {
        if (this.SelectedEdge is { } edge)
        {
            edge.Condition = this.EdgeKind <= 0
                ? null
                : new EdgeCondition(this.EdgeKind == 1 ? EdgeConditionKind.Contains : EdgeConditionKind.NotContains, this.EdgeText);
        }
    }

    private void RebuildLists()
    {
        this.Agents.Clear();
        foreach (var agent in this.agents)
        {
            this.Agents.Add(new DesignerListItem(agent.FilePath ?? agent.Name, agent.Name) { Error = agent.Error });
        }

        this.Graphs.Clear();
        foreach (var graph in this.graphs)
        {
            this.Graphs.Add(new DesignerListItem(graph.FilePath!, graph.Name) { Error = graph.Error });
        }

        foreach (var draft in this.opened.Where(o => o.Saved is null))
        {
            this.Graphs.Add(new DesignerListItem(draft.Key, draft.Drawing.Name ?? string.Empty));
        }

        this.MarkItems();
        this.OnPropertyChanged(nameof(this.IsEmpty));
        this.OnPropertyChanged(nameof(this.HasNoCanvas));
    }

    private void OpenGraphItem(DesignerListItem item)
    {
        if (this.runtime is null)
        {
            return;
        }

        if (item.IsBroken)
        {
            this.current = null;
            this.Canvas = null;
            this.ShowBroken(item);
        }
        else
        {
            var open = this.opened.FirstOrDefault(o => o.Key == item.Key);
            if (open is null)
            {
                var saved = this.graphs.First(g => g.FilePath == item.Key);
                open = new OpenGraph(this.runtime.WorkingDirectory, AgentGraph.Load(saved), saved);
                this.opened.Add(open);
            }

            if (this.current != open)
            {
                this.current = open;
                this.IsAskingTask = false;
                open.Drawing.Changed -= this.Revalidate;
                open.Drawing.Changed += this.Revalidate;
                open.Drawing.SelectionChanged -= this.OnSelectionChanged;
                open.Drawing.SelectionChanged += this.OnSelectionChanged;
                this.Canvas = open.Drawing;
                this.GraphName = open.Drawing.Name ?? string.Empty;
            }
        }

        this.MarkItems();
        this.Revalidate();
    }

    private void OnSelectionChanged(object? sender, EventArgs args)
    {
        if (sender != this.Canvas)
        {
            return;
        }

        this.IsConfirmingDelete = false;
        this.ErrorText = string.Empty;
        this.Broken = null;
        this.Editor = null;
        this.SelectedNode = this.Canvas!.SelectedNode;

        // Сначала снимаем прежнюю связь, чтобы заполнение полей карточки не переписало новую.
        this.SelectedEdge = null;
        var edge = this.Canvas.SelectedConnector;
        this.EdgeKind = edge?.Condition is null ? 0 : edge.Condition.Kind == EdgeConditionKind.Contains ? 1 : 2;
        this.EdgeText = edge?.Condition?.Text ?? string.Empty;
        this.EdgeRepeats = edge?.MaxRepeats?.ToString() ?? string.Empty;
        this.SelectedEdge = edge;
        if (this.SelectedNode is { } node)
        {
            this.ShowAgentCard(node.Agent);
        }

        this.NotifyState();
    }

    private void ShowAgentCard(string name)
    {
        if (this.runtime is null || this.agents.FirstOrDefault(a => a.Name == name) is not { } agent)
        {
            this.Editor = null;
            return;
        }

        foreach (var item in this.Agents)
        {
            item.IsSelected = item.Name == name;
        }

        if (agent.Error is not null)
        {
            this.ShowBroken(this.Agents.First(a => a.Name == name));
            return;
        }

        // Несохранённые правки карточки переживают переход на другой узел.
        if (!this.drafts.TryGetValue(name, out var editor) || !editor.IsDirty || editor.Original.FilePath != agent.FilePath)
        {
            editor = new AgentEditor(
                agent,
                this.runtime.Skills.Skills.Select(s => s.Name),
                this.runtime.ListConfiguredMcpServers().Select(s => s.Name),
                this.runtime.Mcp.Statuses,
                this.runtime.Settings.ListAvailableModels().Select(m => $"{m.ProviderName}/{m.ModelId}"));
            editor.Changed += this.OnDraftChanged;
            this.drafts[name] = editor;
        }

        this.Editor = editor;
    }

    private void ShowBroken(DesignerListItem item)
    {
        this.Editor = null;
        this.SelectedEdge = null;
        try
        {
            this.BrokenText = File.ReadAllText(item.Key);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            this.BrokenText = ex.Message;
        }

        this.Broken = item;
        this.NotifyState();
    }

    private void ResetPanel()
    {
        this.IsConfirmingDelete = false;
        this.ErrorText = string.Empty;
        this.Broken = null;
        this.Editor = null;
        this.SelectedNode = null;
        this.SelectedEdge = null;
        foreach (var item in this.Agents)
        {
            item.IsSelected = false;
        }
    }

    private void Revalidate()
    {
        this.Issues.Clear();
        if (this.runtime is not null && this.current is { } open)
        {
            var graph = open.Drawing.ToGraph();
            var reserved = this.runtime.Skills.Skills.Select(s => s.Name).Concat(ChatCommands)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var context = new GraphValidationContext(this.runtime.Settings.Hyperlight.Enabled, reserved);
            foreach (var issue in GraphValidator.Validate(graph, this.agents, context))
            {
                this.Issues.Add(issue);
            }

            foreach (var node in open.Drawing.AgentNodes)
            {
                var agent = this.agents.FirstOrDefault(a => a.Name == node.Agent);
                node.Card.Title = node.Agent;
                node.Card.Description = agent?.Description.Split('\n')[0] ?? string.Empty;
                node.Card.Summary = agent is null ? "агента нет"
                    : agent.Error is not null ? "файл агента с ошибкой"
                    : $"Скиллы: {agent.Skills.Count} · {GraphValidator.PermissionSummary(agent)}";
                node.Card.HasIssue = this.Issues.Any(i => i.NodeId == node.Id);
            }

            var index = 0;
            foreach (var link in open.Drawing.Links)
            {
                link.HasIssue = this.Issues.Any(i => i.EdgeIndex == index);
                index++;
            }
        }

        this.MarkItems();
        this.NotifyState();
    }

    /// <summary>Есть ли в карточке агента несохранённые правки (черновик переживает переход к другому узлу).</summary>
    private bool IsUnsaved(string name) => this.drafts.TryGetValue(name, out var draft) && draft.IsDirty
        && this.agents.Any(a => a.Name == name && a.FilePath == draft.Original.FilePath);

    private void OnDraftChanged()
    {
        this.MarkItems();
        this.NotifyState();
    }

    private void MarkItems()
    {
        foreach (var item in this.Agents)
        {
            item.IsDirty = this.IsUnsaved(item.Name);
            item.IsSelected = item.Name == this.Editor?.Original.Name || item.Key == this.Broken?.Key;
        }

        foreach (var node in this.current?.Drawing.AgentNodes ?? [])
        {
            node.Card.IsDirty = this.IsUnsaved(node.Agent);
        }

        foreach (var item in this.Graphs)
        {
            item.IsSelected = item.Key == (this.Broken?.Key ?? this.current?.Key);
            item.IsDirty = this.opened.FirstOrDefault(o => o.Key == item.Key)?.IsDirty == true;
        }
    }

    private void NotifyState()
    {
        foreach (var name in new[]
        {
            nameof(this.IsDirty), nameof(this.HasIssues), nameof(this.IssuesText), nameof(this.CanRun), nameof(this.HasNoCanvas),
            nameof(this.ShowEdge), nameof(this.ShowAgent), nameof(this.ShowGraph), nameof(this.ShowNothing), nameof(this.ShowNodeDelete),
            nameof(this.IsBrokenAgent), nameof(this.UnsavedText),
        })
        {
            this.OnPropertyChanged(name);
        }
    }

    /// <summary>Ошибки записи и удаления показываются в карточке, а не роняют приложение.</summary>
    private void Guard(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            this.ErrorText = ex.Message;
        }
    }
}
