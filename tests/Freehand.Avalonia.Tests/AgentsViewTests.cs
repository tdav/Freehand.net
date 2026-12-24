using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Freehand.Agents.Avalonia.Models;
using Freehand.Agents.Avalonia.ViewModels;
using Freehand.Agents.Avalonia.Views;
using Freehand.Agents.Host;
using Freehand.Core.Designer;
using NodeEditor.Controls;
using Xunit;

namespace Freehand.Avalonia.Tests;

/// <summary>Дизайнер агентов: раздел настроек «Агенты» целиком, с рендером и жестами мыши и клавиатуры.</summary>
public sealed class AgentsViewTests
{
    private static HeadlessUnitTestSession Session =>
        HeadlessUnitTestSession.GetOrStartForAssembly(typeof(AgentsViewTests).Assembly);

    [Fact]
    public Task AgentsSection_OpensFromMenu() => Run(_ => { }, ui =>
    {
        var item = ui.Vm.NavigationItems.Single(i => i.Section == DrawerSection.Agents);
        var order = ui.Vm.NavigationItems.Select(i => i.Section).ToList();
        Assert.Equal(order.IndexOf(DrawerSection.Skills) + 1, order.IndexOf(DrawerSection.Agents));
        Assert.Equal("Агенты", item.Title);
        Assert.Same(ui.Vm.Agents, ui.Vm.CurrentSectionViewModel);
        Assert.True(ui.View.IsEffectivelyVisible);
    });

    [Fact]
    public Task EmptyState_ShowsTemplatesButton() => Run(_ => { }, ui =>
    {
        Assert.True(ui.Find<Button>("CreateTemplatesButton").IsEffectivelyVisible);
        ui.Capture("agents-empty-light");
        ui.Theme(ThemeVariant.Dark);
        ui.Capture("agents-empty-dark");
    });

    [Fact]
    public Task CreateFromTemplate_WritesFourAgents() => Run(_ => { }, ui =>
    {
        ui.Click(ui.Find<Button>("CreateTemplatesButton"));

        var root = AgentStore.ProjectRoot(ui.Workdir);
        Assert.Equal(4, Directory.GetFiles(root, "AGENT.md", SearchOption.AllDirectories).Length);
        Assert.Equal(["coder", "researcher", "reviewer", "tester"], ui.Vm.Agents.Agents.Select(a => a.Name));
        Assert.False(ui.Find<Button>("CreateTemplatesButton").IsEffectivelyVisible);
    });

    [Fact]
    public Task EditAgent_SavesToDisk() => Run(Seed, ui =>
    {
        ui.SelectAgent("reviewer");
        ui.Find<TextBox>("AgentPromptBox").Text = "Новый промпт.";
        ui.Find<CheckBox>("PermSearch").IsChecked = true;
        ui.Find<TextBox>("FolderBox").Text = "src";
        ui.Click(ui.Find<Button>("SaveAgentButton"));

        var saved = ui.Disk("reviewer");
        Assert.Equal("Новый промпт.", saved.Prompt);
        Assert.Equal([AgentTools.FileRead, AgentTools.WebSearch], saved.Tools);
        Assert.Equal(["src"], saved.Folders);
    });

    [Fact]
    public Task PermissionCheckboxes_MapToTools() => Run(Seed, ui =>
    {
        ui.SelectAgent("coder");
        var boxes = new (string Name, string Tool)[]
        {
            ("PermRead", AgentTools.FileRead),
            ("PermWrite", AgentTools.FileWrite),
            ("PermShell", AgentTools.Shell),
            ("PermSandbox", AgentTools.Sandbox),
            ("PermSearch", AgentTools.WebSearch),
        };
        foreach (var (name, tool) in boxes)
        {
            foreach (var (other, _) in boxes)
            {
                ui.Find<CheckBox>(other).IsChecked = other == name;
            }

            ui.Click(ui.Find<Button>("SaveAgentButton"));
            Assert.Equal([tool], ui.Disk("coder").Tools);
        }

        ui.Find<CheckBox>("PermRead").IsChecked = true;
        ui.Find<CheckBox>("PermWrite").IsChecked = true;
        ui.Find<RadioButton>("ApprovalAuto").IsChecked = true;
        ui.Click(ui.Find<Button>("SaveAgentButton"));
        ui.Find<CheckBox>("PermWrite").IsChecked = false;
        ui.Click(ui.Find<Button>("SaveAgentButton"));

        var saved = ui.Disk("coder");
        Assert.DoesNotContain(AgentTools.FileWrite, saved.Tools);
        Assert.Equal(AgentApproval.Auto, saved.Approval);
    });

    [Fact]
    public Task AgentCard_WithPermissions_Renders() => Run(Seed, ui =>
    {
        ui.SelectAgent("researcher");
        ui.Capture("agents-card-light");
        ui.Find<ScrollViewer>("Properties").ScrollToEnd();
        ui.Jobs();
        ui.Capture("agents-card-permissions-light");
        ui.Theme(ThemeVariant.Dark);
        ui.Capture("agents-card-permissions-dark");
    });

    [Fact]
    public Task RenameAgent_UpdatesGraphNodes() => Run(Seed, ui =>
    {
        ui.SelectAgent("coder");
        ui.Find<TextBox>("AgentNameBox").Text = "Programmer";
        ui.Click(ui.Find<Button>("SaveAgentButton"));

        Assert.False(Directory.Exists(Path.Combine(AgentStore.ProjectRoot(ui.Workdir), "coder")));
        Assert.Equal("programmer", ui.Disk("programmer").Name);
        Assert.Equal(["researcher", "programmer", "reviewer"], ui.DiskGraph().Nodes.Select(n => n.Agent));
        Assert.False(ui.Vm.Agents.IsDirty);
        Assert.Empty(ui.Vm.Agents.Issues);
    });

    [Fact]
    public Task BrokenAgentFile_ShownWithError() => Run(ws =>
    {
        Seed(ws);
        var directory = Path.Combine(AgentStore.ProjectRoot(ws.Workdir), "broken");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "AGENT.md"), "---\nname: broken\ntoolz: [shell]\n---\nтекст\n");
        File.WriteAllText(Path.Combine(WorkflowGraphStore.ProjectRoot(ws.Workdir), "bad-graph.json"), "{ не json");
    }, ui =>
    {
        Assert.True(ui.Vm.Agents.Agents.Single(a => a.Name == "broken").IsBroken);
        ui.SelectAgent("broken");
        Assert.True(ui.Find<StackPanel>("BrokenPanel").IsEffectivelyVisible);
        Assert.False(ui.Find<StackPanel>("AgentPanel").IsEffectivelyVisible);
        Assert.Contains("toolz", ui.Vm.Agents.Broken!.Error);
        Assert.Contains("toolz: [shell]", ui.Vm.Agents.BrokenText);
        ui.Capture("agents-broken-file-light");

        ui.Vm.Agents.SelectGraphCommand.Execute(ui.Vm.Agents.Graphs.Single(g => g.Name == "bad-graph"));
        ui.Jobs();
        Assert.Null(ui.Vm.Agents.Canvas);
        Assert.False(ui.Vm.Agents.CanRun);
        Assert.Contains("{ не json", ui.Vm.Agents.BrokenText);
        Assert.False(ui.Find<Button>("DeleteBrokenAgentButton").IsEffectivelyVisible);
    });

    [Fact]
    public Task DeleteAgent_ConfirmThenRemoves() => Run(Seed, ui =>
    {
        ui.SelectAgent("coder");
        var directory = Path.Combine(AgentStore.ProjectRoot(ui.Workdir), "coder");
        ui.Click(ui.Find<Button>("DeleteAgentButton"));
        Assert.True(Directory.Exists(directory));
        Assert.Contains("dev-loop", ui.Vm.Agents.DeleteConfirmationText);
        Assert.Contains($"Папка агента будет удалена безвозвратно: {directory}", ui.Vm.Agents.DeleteConfirmationText);
        var confirm = ui.Find<Button>("ConfirmDeleteButton");
        var cancel = ui.Find<StackPanel>("DeleteConfirmation").GetVisualDescendants().OfType<Button>().First(b => Equals(b.Content, "Отмена"));
        Assert.True(ui.Center(cancel).X < ui.Center(confirm).X);
        ui.Capture("agents-delete-confirm-light");

        ui.Click(confirm);

        Assert.False(Directory.Exists(directory));
        Assert.DoesNotContain(ui.Vm.Agents.Agents, a => a.Name == "coder");
        Assert.Contains(ui.Vm.Agents.Issues, i => i.Code == "missing-agent");
    });

    [Fact]
    public Task LoadGraph_ShowsNodesAndEdges() => Run(Seed, ui =>
    {
        var canvas = ui.Vm.Agents.Canvas!;
        Assert.Equal(3, canvas.AgentNodes.Count());
        Assert.Equal(3, canvas.Links.Count());
        Assert.Equal(3, ui.View.GetVisualDescendants().OfType<Node>().Count());
        Assert.Equal(3, ui.View.GetVisualDescendants().OfType<Connector>().Count());
        var labels = ui.View.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();
        Assert.Contains("не содержит: APPROVED · до 3 повторов", labels);
        var back = canvas.Links.Single(l => l.MaxRepeats is not null);
        Assert.Equal(NodeEditor.Model.PinAlignment.Bottom, ((AgentPin)back.Start!).Alignment);
        Assert.Equal(NodeEditor.Model.PinAlignment.Bottom, ((AgentPin)back.End!).Alignment);
        Assert.Empty(ui.Vm.Agents.Issues);
        Assert.True(ui.Vm.Agents.CanRun);
        ui.Capture("agents-graph-light");
        ui.Theme(ThemeVariant.Dark);
        ui.Capture("agents-graph-dark");
    });

    [Fact]
    public Task OpenGraph_ShowsNodesAtNaturalSize() => Run(Seed, ui =>
    {
        var zoom = ui.Find<NodeZoomBorder>("Zoom");
        Assert.Equal(1, zoom.ZoomX);
        var node = ui.NodeControl("n1");
        var height = node.TranslatePoint(new Point(0, node.Bounds.Height), ui.Window)!.Value.Y - node.TranslatePoint(default, ui.Window)!.Value.Y;
        Assert.True(height >= AgentNode.CardHeight - 0.5, $"Высота карточки {height}");

        // Первый узел виден целиком и не прижат к краю.
        var corner = node.TranslatePoint(default, zoom)!.Value;
        Assert.True(corner.X >= 16 && corner.Y >= 16, $"{corner}");

        // Масштаб колесом остаётся, а перечитывание с диска не сбрасывает его.
        ui.ZoomOut();
        ui.Vm.Agents.Refresh();
        ui.Jobs();
        Assert.Equal(0.5, zoom.ZoomX);

        // В широком окне граф виден целиком в натуральную величину.
        ui.Window.Width = 2100;
        ui.Vm.SelectSection(DrawerSection.Skills);
        ui.Vm.SelectSection(DrawerSection.Agents);
        ui.Jobs();
        Assert.Equal(1, ui.Find<NodeZoomBorder>("Zoom").ZoomX);
        ui.Capture("agents-graph-wide-light");
        ui.Theme(ThemeVariant.Dark);
        ui.Capture("agents-graph-wide-dark");
    });

    [Fact]
    public void McpList_UnitesConfiguredAndStatuses()
    {
        var agent = AgentStore.Templates[0] with { Tools = ["mcp:GitHub"] };
        var editor = new AgentEditor(agent, [], ["github", "offline"],
            [new McpServerStatus("GITHUB", "stdio", true, []), new McpServerStatus("serper", "http", true, []), new McpServerStatus("offline", "stdio", false, [])],
            []);

        Assert.Equal(["github", "offline — не подключён", "serper"], editor.McpServers.Select(s => s.Label));
        // Регистр имени в файле не плодит вторую галочку.
        Assert.Equal(["github"], editor.McpServers.Where(s => s.IsChecked).Select(s => s.Name));
        Assert.Equal(["mcp:github"], editor.ToDefinition().Tools);
        Assert.False(editor.IsDirty);
    }

    [Theory]
    [InlineData(1000)]
    [InlineData(1200)]
    [InlineData(1500)]
    [InlineData(1900)]
    public Task Buttons_StayInsidePanes_AndRunIsClickable(int width) => Run(Seed, ui =>
    {
        ui.Window.Width = width;
        ui.Jobs();
        (WorkflowGraph Graph, string Task)? request = null;
        ui.Vm.Agents.GraphRunRequested += (graph, _, task) => request = (graph, task);

        ui.AssertButtonsInside();
        ui.Capture($"agents-width-{width}");

        // Кнопки карточки агента и подтверждения удаления — тоже целиком.
        ui.SelectAgent("coder");
        ui.Find<ScrollViewer>("Properties").ScrollToEnd();
        ui.Jobs();
        ui.AssertButtonsInside();
        ui.Click(ui.Find<Button>("DeleteAgentButton"));
        ui.AssertButtonsInside();
        ui.Vm.Agents.CancelDeleteCommand.Execute(null);

        // Схема с ошибкой: счётчик рядом с кнопками.
        var back = ui.Vm.Agents.Canvas!.Links.Single(l => l.MaxRepeats is not null);
        back.MaxRepeats = null;
        ui.Jobs();
        Assert.True(ui.Find<TextBlock>("IssueCount").IsEffectivelyVisible);
        ui.AssertInside(ui.Find<TextBlock>("IssueCount"), ui.Find<Border>("CanvasPane"));
        ui.AssertButtonsInside();
        ui.Capture($"agents-width-{width}-invalid");

        // Запуск — последним: приложение уходит из раздела в чат.
        back.MaxRepeats = 3;
        ui.Jobs();
        ui.Press(ui.Find<Button>("RunButton"));
        ui.Find<TextBox>("TaskBox").Text = "Задача";
        ui.Jobs();
        ui.AssertButtonsInside();
        ui.Capture($"agents-width-{width}-task");
        ui.Press(ui.Find<Button>("StartRunButton"));
        Assert.Equal("dev-loop", request?.Graph.Name);
        ui.AssertRunDeclined();
    });

    [Fact]
    public Task Run_DisabledWhenAgentOfGraphHasUnsavedEdits() => Run(Seed, ui =>
    {
        var run = ui.Find<Button>("RunButton");
        ui.SelectAgent("coder");
        ui.Find<CheckBox>("PermShell").IsChecked = false;
        ui.Jobs();

        Assert.False(run.IsEnabled);
        Assert.False(ui.Vm.Agents.CanRun);
        Assert.Equal("Сохраните агента coder", ui.Find<TextBlock>("UnsavedHint").Text);
        Assert.True(ui.Find<TextBlock>("UnsavedHint").IsEffectivelyVisible);
        // Команда без кнопки тоже не открывает строку задачи.
        ui.Vm.Agents.RunCommand.Execute(null);
        ui.Jobs();
        Assert.False(ui.Vm.Agents.IsAskingTask);
        ui.Capture("agents-unsaved-agent-light");

        ui.Find<CheckBox>("PermShell").IsChecked = true;
        ui.Jobs();
        Assert.True(run.IsEnabled);

        // Добавленная папка — тоже правка; «Сохранить агента» снимает запрет.
        ui.Find<TextBox>("FolderBox").Text = "src";
        ui.Click(ui.Find<Button>("AddFolderButton"));
        Assert.False(run.IsEnabled);
        ui.Vm.Agents.RevertAgentCommand.Execute(null);
        ui.Jobs();
        Assert.True(run.IsEnabled);
        ui.Find<CheckBox>("PermSearch").IsChecked = true;
        ui.Jobs();
        ui.Click(ui.Find<Button>("SaveAgentButton"));
        Assert.True(run.IsEnabled);
    });

    [Fact]
    public Task StartRun_RefusesWhenAgentDraftDirty() => Run(Seed, ui =>
    {
        var requests = 0;
        ui.Vm.Agents.GraphRunRequested += (_, _, _) => requests++;
        ui.Click(ui.Find<Button>("RunButton"));
        ui.Find<TextBox>("TaskBox").Text = "Задача";
        ui.SelectAgent("coder");
        ui.Find<RadioButton>("ApprovalAuto").IsChecked = true;
        ui.Jobs();

        Assert.False(ui.Find<Button>("StartRunButton").IsEnabled);
        ui.Vm.Agents.StartRunCommand.Execute(null);
        ui.Jobs();

        Assert.Equal(0, requests);
        Assert.Equal("Задача", ui.Vm.Agents.TaskText);
    });

    [Fact]
    public Task UnsavedAgent_MarkedInList() => Run(Seed, ui =>
    {
        ui.SelectAgent("coder");
        ui.Find<TextBox>("AgentDescriptionBox").Text = "Другое описание";
        ui.Jobs();
        var item = ui.Vm.Agents.Agents.Single(a => a.Name == "coder");
        Assert.True(item.IsDirty);
        Assert.False(ui.Vm.Agents.Agents.Single(a => a.Name == "reviewer").IsDirty);

        // Отметка на узле остаётся и после перехода к другому агенту; сам узел показывает сохранённое.
        ui.SelectAgent("reviewer");
        var card = ui.Vm.Agents.Canvas!.AgentNodes.Single(n => n.Agent == "coder").Card;
        Assert.True(card.IsDirty);
        Assert.NotEqual("Другое описание", card.Description);
        Assert.True(ui.Vm.Agents.Agents.Single(a => a.Name == "coder").IsDirty);
        Assert.Contains(ui.Find<ItemsControl>("AgentList").GetVisualDescendants().OfType<TextBlock>(),
            t => t.IsEffectivelyVisible && t.Text == "●");
        ui.Capture("agents-unsaved-marks-light");
    });

    [Fact]
    public Task AgentNotInGraph_UnsavedEdits_DoNotBlockRun() => Run(Seed, ui =>
    {
        ui.SelectAgent("tester");
        ui.Find<CheckBox>("PermWrite").IsChecked = true;
        ui.Jobs();

        Assert.True(ui.Vm.Agents.Agents.Single(a => a.Name == "tester").IsDirty);
        Assert.True(ui.Find<Button>("RunButton").IsEnabled);
        Assert.Equal(string.Empty, ui.Vm.Agents.UnsavedText);
    });

    [Fact]
    public Task Refresh_KeepsTaskRowAndSelection() => Run(Seed, ui =>
    {
        var zoom = ui.Find<NodeZoomBorder>("Zoom");
        ui.ZoomOut();
        ui.Click(ui.NodeControl("n2"));
        ui.Click(ui.Find<Button>("RunButton"));
        ui.Find<TextBox>("TaskBox").Text = "Почини сборку";
        ui.Jobs();
        var canvas = ui.Vm.Agents.Canvas;
        var editor = ui.Vm.Agents.Editor;
        var matrix = zoom.Matrix;

        ui.Vm.Agents.Refresh();
        ui.Jobs();

        Assert.True(ui.Vm.Agents.IsAskingTask);
        Assert.Equal("Почини сборку", ui.Find<TextBox>("TaskBox").Text);
        Assert.Same(canvas, ui.Vm.Agents.Canvas);
        Assert.Same(editor, ui.Vm.Agents.Editor);
        Assert.Equal("n2", ui.Vm.Agents.Canvas!.SelectedNode?.Id);
        Assert.Equal(matrix, zoom.Matrix);

        // Файлы изменились на диске: содержимое новое, а строка задачи, выбор, правки карточки и сдвиг — на месте.
        ui.Find<TextBox>("AgentPromptBox").Text = "Черновик";
        var graph = ui.DiskGraph();
        WorkflowGraphStore.Save(graph with { Nodes = [graph.Nodes[0] with { X = 80 }, graph.Nodes[1], graph.Nodes[2]] }, ui.Workdir, ui.Home);
        ui.Vm.Agents.Refresh();
        ui.Jobs();

        Assert.NotSame(canvas, ui.Vm.Agents.Canvas);
        Assert.Equal(80, ui.Vm.Agents.Canvas!.AgentNodes.First().X);
        Assert.True(ui.Vm.Agents.IsAskingTask);
        Assert.Equal("Почини сборку", ui.Vm.Agents.TaskText);
        Assert.Equal("n2", ui.Vm.Agents.Canvas.SelectedNode?.Id);
        Assert.Equal("Черновик", ui.Vm.Agents.Editor?.Prompt);
        Assert.Equal(matrix, zoom.Matrix);
    });

    [Fact]
    public Task DragNode_ChangesCoordinatesAfterSave() => Run(Seed, ui =>
    {
        var before = ui.DiskGraph().Nodes.Single(n => n.Id == "n1");
        var start = ui.Center(ui.NodeControl("n1"));

        ui.Drag(start, start + new Point(0, 120));

        Assert.True(ui.Vm.Agents.IsDirty);
        ui.Click(ui.Find<Button>("SaveGraphButton"));
        var after = ui.DiskGraph().Nodes.Single(n => n.Id == "n1");
        Assert.True(after.Y > before.Y + 60, $"{before.Y} → {after.Y}");
        Assert.False(ui.Vm.Agents.IsDirty);
    });

    [Fact]
    public Task SelectNode_ShowsAgentCard() => Run(Seed, ui =>
    {
        ui.Click(ui.NodeControl("n2"));

        Assert.Equal("coder", ui.Vm.Agents.Editor?.Name);
        Assert.True(ui.Find<Button>("DeleteNodeButton").IsEffectivelyVisible);
        ui.Capture("agents-node-selected-light");
        ui.Theme(ThemeVariant.Dark);
        ui.Capture("agents-node-selected-dark");
    });

    [Fact]
    public Task ConnectNodes_AddsEdge() => Run(Seed, ui =>
    {
        var canvas = ui.Vm.Agents.Canvas!;
        var nodes = canvas.AgentNodes.ToDictionary(n => n.Id);

        // Тянем от правого вывода researcher к левому вводу reviewer.
        ui.ZoomOut();
        ui.Drag(ui.Center(ui.PinControl(nodes["n1"].Output)), ui.Center(ui.PinControl(nodes["n3"].Input)));

        Assert.Equal(4, canvas.Links.Count());
        Assert.True(ui.Vm.Agents.IsDirty);
        ui.Click(ui.Find<Button>("SaveGraphButton"));
        Assert.Contains(ui.DiskGraph().Edges, e => e is { From: "n1", To: "n3", MaxRepeats: null });

        // Повтор той же связи отклоняется.
        ui.Drag(ui.Center(ui.PinControl(nodes["n1"].Output)), ui.Center(ui.PinControl(nodes["n3"].Input)));
        Assert.Equal(4, canvas.Links.Count());
    });

    [Fact]
    public Task ConnectBottomPins_AddsReturnWithDefaultLimit() => Run(Seed, ui =>
    {
        var canvas = ui.Vm.Agents.Canvas!;
        var nodes = canvas.AgentNodes.ToDictionary(n => n.Id);

        ui.ZoomOut();
        ui.Drag(ui.Center(ui.PinControl(nodes["n3"].ReturnOutput)), ui.Center(ui.PinControl(nodes["n1"].ReturnInput)));

        var added = canvas.Links.Single(l => l.Start!.Parent == nodes["n3"] && l.End!.Parent == nodes["n1"]);
        Assert.Equal(GraphValidator.DefaultMaxRepeats, added.MaxRepeats);
        Assert.Same(nodes["n3"].ReturnOutput, added.Start);
    });

    [Fact]
    public Task DragAgentFromList_AddsNode() => Run(Seed, ui =>
    {
        var button = ui.Find<ItemsControl>("AgentList").GetVisualDescendants().OfType<Button>()
            .First(b => b.DataContext is DesignerListItem { Name: "tester" });
        var zoom = ui.Find<NodeZoomBorder>("Zoom");
        var target = zoom.TranslatePoint(new Point(zoom.Bounds.Width / 2, zoom.Bounds.Height - 60), ui.Window)!.Value;

        ui.Drag(ui.Center(button), target);

        Assert.Equal(4, ui.Vm.Agents.Canvas!.AgentNodes.Count());
        Assert.Equal("tester", ui.Vm.Agents.Canvas.AgentNodes.Last().Agent);
    });

    [Fact]
    public Task DeleteKey_RemovesSelectedEdge() => Run(Seed, ui =>
    {
        var canvas = ui.Vm.Agents.Canvas!;
        var edge = canvas.Links.First();
        var zoom = ui.Find<NodeZoomBorder>("Zoom");
        canvas.Select(null, edge);
        zoom.Focus();
        ui.Jobs();

        ui.Window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
        ui.Jobs();

        Assert.Equal(2, canvas.Links.Count());
        Assert.DoesNotContain(edge, canvas.Links);
        Assert.Equal(3, canvas.AgentNodes.Count());

        // Узел, выбранный щелчком, удаляется вместе со своими связями.
        ui.Click(ui.NodeControl("n2"));
        ui.Window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
        ui.Jobs();
        Assert.Equal(2, canvas.AgentNodes.Count());
        Assert.Empty(canvas.Links);
    });

    [Fact]
    public Task SelectEdge_EditConditionAndRepeats() => Run(Seed, ui =>
    {
        var canvas = ui.Vm.Agents.Canvas!;
        var back = canvas.Links.Single(l => l.MaxRepeats is not null);
        canvas.Select(null, back);
        ui.Jobs();
        Assert.True(ui.Find<StackPanel>("EdgePanel").IsEffectivelyVisible);
        Assert.Equal("APPROVED", ui.Find<TextBox>("EdgeTextBox").Text);
        ui.Capture("agents-edge-selected-light");
        ui.Theme(ThemeVariant.Dark);
        ui.Capture("agents-edge-selected-dark");

        ui.Find<ComboBox>("EdgeKindBox").SelectedIndex = 1;
        ui.Find<TextBox>("EdgeTextBox").Text = "FAILED";
        ui.Find<TextBox>("EdgeRepeatsBox").Text = "5";
        ui.Jobs();

        Assert.Equal("содержит: FAILED · до 5 повторов", back.Name);

        // Переход на другую связь не переписывает её значениями прежней.
        var plain = canvas.Links.First(l => l.MaxRepeats is null);
        canvas.Select(null, plain);
        ui.Jobs();
        Assert.Null(plain.Condition);
        Assert.Null(plain.MaxRepeats);

        ui.Click(ui.Find<Button>("SaveGraphButton"));
        var edge = ui.DiskGraph().Edges.Single(e => e.MaxRepeats is not null);
        Assert.Equal(new EdgeCondition(EdgeConditionKind.Contains, "FAILED"), edge.Condition);
        Assert.Equal(5, edge.MaxRepeats);
    });

    [Fact]
    public Task SaveLoad_RoundTrip() => Run(Seed, ui =>
    {
        var original = ui.DiskGraph();
        ui.Vm.Agents.Canvas!.AgentNodes.First().Move(16, 24);
        ui.Click(ui.Find<Button>("SaveGraphButton"));

        var saved = ui.DiskGraph();
        Assert.Equal(original.Nodes.Select(n => (n.Id, n.Agent)), saved.Nodes.Select(n => (n.Id, n.Agent)));
        Assert.Equal((original.Nodes[0].X + 16, original.Nodes[0].Y + 24), (saved.Nodes[0].X, saved.Nodes[0].Y));
        Assert.Equal(original.Nodes.Skip(1), saved.Nodes.Skip(1));
        Assert.Equal(original.Edges, saved.Edges);
        Assert.Equal(WorkflowGraphStore.Format(saved), WorkflowGraphStore.Format(AgentGraph.Load(saved).ToGraph()));
    });

    [Fact]
    public Task InvalidGraph_DisablesRun_ShowsIssues() => Run(Seed, ui =>
    {
        var canvas = ui.Vm.Agents.Canvas!;
        var back = canvas.Links.Single(l => l.MaxRepeats is not null);
        canvas.Select(null, back);
        ui.Jobs();

        ui.Find<TextBox>("EdgeRepeatsBox").Text = "";
        ui.Jobs();
        ui.Click(ui.Find<Button>("SaveGraphButton"));

        var run = ui.Find<Button>("RunButton");
        Assert.False(run.IsEnabled);
        var issue = Assert.Single(ui.Vm.Agents.Issues);
        Assert.Equal("cycle-without-limit", issue.Code);
        Assert.Contains(ui.View.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == issue.Message);
        Assert.Equal("⚠ 1 ошибка", ui.Find<TextBlock>("IssueCount").Text);
        Assert.Contains(ui.View.GetVisualDescendants().OfType<Connector>(), c => c.Classes.Contains("invalid"));
        ui.Capture("agents-invalid-light");
        ui.Theme(ThemeVariant.Dark);
        ui.Capture("agents-invalid-dark");

        ui.Find<TextBox>("EdgeRepeatsBox").Text = "2";
        ui.Jobs();
        ui.Click(ui.Find<Button>("SaveGraphButton"));
        Assert.Empty(ui.Vm.Agents.Issues);
        Assert.True(run.IsEnabled);
    });

    [Fact]
    public Task UnsatisfiablePermissions_ShownOnNode() => Run(Seed, ui =>
    {
        ui.SelectAgent("coder");
        ui.Find<TextBox>("FolderBox").Text = "src";
        ui.Click(ui.Find<Button>("AddFolderButton"));
        ui.Click(ui.Find<Button>("SaveAgentButton"));

        var issue = Assert.Single(ui.Vm.Agents.Issues);
        Assert.Equal("shell-with-folders", issue.Code);
        Assert.True(ui.Vm.Agents.Canvas!.AgentNodes.Single(n => n.Id == issue.NodeId).Card.HasIssue);
        Assert.False(ui.Find<Button>("RunButton").IsEnabled);
        ui.Capture("agents-permissions-error-light");
    });

    [Fact]
    public Task Run_RaisesGraphRunRequested() => Run(Seed, ui =>
    {
        (WorkflowGraph Graph, IReadOnlyList<AgentDefinition> Agents, string Task)? request = null;
        ui.Vm.Agents.GraphRunRequested += (graph, agents, task) => request = (graph, agents, task);

        ui.Click(ui.Find<Button>("RunButton"));
        ui.Find<TextBox>("TaskBox").Text = "  Почини сборку  ";
        ui.Jobs();
        ui.Capture("agents-task-light");
        ui.Find<TextBox>("TaskBox").Text = "  ";
        ui.Click(ui.Find<Button>("StartRunButton"));
        Assert.Null(request);
        Assert.True(ui.Vm.Agents.IsAskingTask);
        ui.Find<TextBox>("TaskBox").Text = "  Почини сборку  ";
        ui.Click(ui.Find<Button>("StartRunButton"));

        Assert.NotNull(request);
        Assert.Equal("dev-loop", request.Value.Graph.Name);
        Assert.Equal("Почини сборку", request.Value.Task);
        Assert.Equal(4, request.Value.Agents.Count);
        ui.AssertRunDeclined();
    });

    [Fact]
    public Task Run_DisabledWhenUnsaved() => Run(Seed, ui =>
    {
        var run = ui.Find<Button>("RunButton");
        Assert.True(run.IsEnabled);

        ui.Vm.Agents.Canvas!.AgentNodes.First().Move(8, 0);
        ui.Jobs();
        Assert.False(run.IsEnabled);

        // Несохранённая правка переживает уход из раздела и возврат.
        ui.Vm.SelectSection(DrawerSection.Skills);
        ui.Vm.SelectSection(DrawerSection.Agents);
        ui.Jobs();
        Assert.True(ui.Vm.Agents.IsDirty);
        Assert.False(ui.Vm.Agents.CanRun);
    });

    [Fact]
    public Task NewGraph_SaveRenameDelete() => Run(Seed, ui =>
    {
        ui.Click(ui.Find<Button>("NewGraphButton"));
        Assert.Contains(ui.Vm.Agents.Issues, i => i.Code == "no-nodes");
        ui.Vm.Agents.AddToCanvasCommand.Execute(ui.Vm.Agents.Agents.Single(a => a.Name == "tester"));
        ui.Vm.Agents.Canvas!.Select(null, null);
        ui.Jobs();

        ui.Find<TextBox>("GraphNameBox").Text = "help";
        ui.Jobs();
        Assert.Contains(ui.Vm.Agents.Issues, i => i.Code == "reserved-name");
        ui.Find<TextBox>("GraphNameBox").Text = "check";
        ui.Jobs();
        ui.Click(ui.Find<Button>("SaveGraphButton"));
        var root = WorkflowGraphStore.ProjectRoot(ui.Workdir);
        Assert.True(File.Exists(Path.Combine(root, "check.json")));

        ui.Find<TextBox>("GraphNameBox").Text = "check-2";
        ui.Jobs();
        ui.Click(ui.Find<Button>("SaveGraphButton"));
        Assert.False(File.Exists(Path.Combine(root, "check.json")));
        Assert.True(File.Exists(Path.Combine(root, "check-2.json")));

        ui.Click(ui.Find<Button>("DeleteGraphButton"));
        ui.Click(ui.Find<Button>("ConfirmDeleteButton"));
        Assert.False(File.Exists(Path.Combine(root, "check-2.json")));
        Assert.True(File.Exists(Path.Combine(root, "dev-loop.json")));
    });

    /// <summary>Четыре агента из шаблонов и граф из спецификации — в проекте, до запуска приложения.</summary>
    private static void Seed(TestWorkspace ws)
    {
        foreach (var template in AgentStore.Templates)
        {
            AgentStore.Save(template with { IsProject = true }, ws.Workdir, ws.Home);
        }

        WorkflowGraphStore.Save(
            new WorkflowGraph(
                "dev-loop",
                [new("n1", "researcher", 40, 96), new("n2", "coder", 328, 96), new("n3", "reviewer", 616, 96)],
                [
                    new("n1", "n2"),
                    new("n2", "n3"),
                    new("n3", "n2", new EdgeCondition(EdgeConditionKind.NotContains, "APPROVED"), 3),
                ],
                IsProject: true),
            ws.Workdir,
            ws.Home);
    }

    private static Task Run(Action<TestWorkspace> arrange, Action<Ui> act) => Session.Dispatch(
        async () =>
        {
            using var ws = new TestWorkspace();
            arrange(ws);
            var model = new ScriptedChatClient();
            await using var vm = new MainWindowViewModel(
                new FreehandStartupOptions { WorkingDirectory = ws.Workdir, NoMcp = true, NoHooks = true },
                ws.ConfigDir,
                chatClientFactory: _ => model,
                enableVoice: false);
            await vm.InitializeAsync();
            Assert.False(vm.HasInitializationError);

            var theme = Application.Current!.RequestedThemeVariant;
            Application.Current.RequestedThemeVariant = ThemeVariant.Light;
            vm.SelectSection(DrawerSection.Agents);
            var window = new MainWindow { DataContext = vm, Width = 1500, Height = 940 };
            window.Show();
            try
            {
                var ui = new Ui(window, vm, model, ws.Workdir, ws.Home);

                // Сам запуск проверяет GraphRunTests. Здесь граф проекта не получает доверия: запуск кончается до первого
                // узла, без диалога, который некому закрыть, и без обращений к модели.
                vm.Chat.AskGraphTrustHandler = _ =>
                {
                    ui.TrustQuestions++;
                    return Task.FromResult(false);
                };
                ui.Jobs();
                act(ui);
            }
            finally
            {
                window.Close();
                Application.Current.RequestedThemeVariant = theme;
            }

            return true;
        },
        TestContext.Current.CancellationToken);

    private sealed class Ui(MainWindow window, MainWindowViewModel vm, ScriptedChatClient model, string workdir, string home)
    {
        public int TrustQuestions { get; set; }
        public MainWindow Window => window;
        public MainWindowViewModel Vm => vm;
        public string Workdir => workdir;
        public string Home => home;
        public AgentsView View => window.GetVisualDescendants().OfType<AgentsView>().Single();

        public void Jobs()
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }

        public T Find<T>(string name)
            where T : Control => this.View.GetVisualDescendants().OfType<T>().First(c => c.Name == name);

        public Point Center(Visual control) =>
            control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;

        public void Click(Control control)
        {
            control.BringIntoView();
            this.Jobs();
            Assert.True(control.IsEffectivelyVisible && control.IsEffectivelyEnabled, $"Недоступно: {control.Name}");
            var at = this.Center(control);
            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
            this.Jobs();
        }

        /// <summary>Приложение приняло запрос запуска (спросило о доверии), после отказа запуск кончился, модель не вызывалась.</summary>
        public void AssertRunDeclined()
        {
            for (var end = DateTime.UtcNow.AddSeconds(10); this.TrustQuestions == 0 || vm.Chat.IsBusy;)
            {
                Assert.True(DateTime.UtcNow < end, $"Запуск не кончился: вопросов о доверии {this.TrustQuestions}");
                Thread.Sleep(15);
                this.Jobs();
            }

            Assert.Equal(1, this.TrustQuestions);
            Assert.False(vm.Runtime!.IsRunning);
            Assert.Empty(model.Requests);
        }

        /// <summary>Нажатие в середину кнопки без прокрутки к ней: ровно то, что сделал бы пользователь.</summary>
        public void Press(Button button)
        {
            var at = this.Center(button);
            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
            this.Jobs();
        }

        public void AssertInside(Control control, Control area)
        {
            var from = control.TranslatePoint(default, area)!.Value;
            var to = control.TranslatePoint(new Point(control.Bounds.Width, control.Bounds.Height), area)!.Value;
            Assert.True(from.X >= -0.5 && to.X <= area.Bounds.Width + 0.5,
                $"{control.Name ?? (control as Button)?.Content}: {from.X:0}…{to.X:0} при ширине {area.Bounds.Width:0}");
            var inWindow = control.TranslatePoint(new Point(control.Bounds.Width, 0), window)!.Value;
            Assert.True(inWindow.X <= window.Bounds.Width + 0.5, $"За краем окна: {inWindow.X:0}");
        }

        /// <summary>Ни одна видимая кнопка раздела (вне самого холста) не обрезана по ширине своей колонкой.</summary>
        public void AssertButtonsInside()
        {
            var layout = this.Find<Grid>("Layout");
            foreach (var pane in layout.Children.OfType<Border>())
            {
                foreach (var button in pane.GetVisualDescendants().OfType<Button>()
                    .Where(b => b.IsEffectivelyVisible && b.FindAncestorOfType<NodeZoomBorder>() is null))
                {
                    this.AssertInside(button, pane);
                }
            }

            this.AssertInside(layout, this.View);

            // Подписи и галочки карточки тоже не режутся краем колонки.
            var properties = this.Find<ScrollViewer>("Properties");
            foreach (var control in properties.GetVisualDescendants().OfType<Control>()
                .Where(c => c.IsEffectivelyVisible && c is TextBlock or CheckBox or RadioButton or TextBox or ComboBox
                    && c.FindAncestorOfType<TextBox>() is null))
            {
                this.AssertInside(control, properties);
            }
        }

        public void Drag(Point from, Point to)
        {
            window.MouseMove(from);
            window.MouseDown(from, MouseButton.Left);
            this.Jobs();
            window.MouseMove(from + ((to - from) / 2), RawInputModifiers.LeftMouseButton);
            window.MouseMove(to, RawInputModifiers.LeftMouseButton);
            this.Jobs();
            window.MouseUp(to, MouseButton.Left);
            this.Jobs();
        }

        public void ZoomOut()
        {
            this.Find<NodeZoomBorder>("Zoom").SetMatrix(Matrix.CreateScale(0.5, 0.5));
            this.Jobs();
        }

        public Node NodeControl(string id) => this.View.GetVisualDescendants().OfType<Node>()
            .Single(n => n.DataContext is AgentNode node && node.Id == id);

        public Pin PinControl(AgentPin pin) => this.View.GetVisualDescendants().OfType<Pin>().Single(p => p.DataContext == pin);

        public void SelectAgent(string name)
        {
            vm.Agents.SelectAgentCommand.Execute(vm.Agents.Agents.Single(a => a.Name == name));
            this.Jobs();
        }

        public AgentDefinition Disk(string name) => AgentStore.Discover(workdir, home).Single(a => a.Name == name);

        public WorkflowGraph DiskGraph() => WorkflowGraphStore.Discover(workdir, home).Single(g => g.Name == "dev-loop");

        public void Theme(ThemeVariant variant)
        {
            Application.Current!.RequestedThemeVariant = variant;
            this.Jobs();
        }

        public void Capture(string name)
        {
            this.Jobs();
            using var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            if (Environment.GetEnvironmentVariable("FREEHAND_UI_RENDER_DIR") is { Length: > 0 } directory)
            {
                Directory.CreateDirectory(directory);
                frame.Save(Path.Combine(directory, name + ".png"), PngBitmapEncoderOptions.Default);
            }
        }
    }
}
