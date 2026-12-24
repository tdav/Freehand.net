using System.Collections.ObjectModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Freehand.Core.Designer;
using NodeEditor.Model;

namespace Freehand.Agents.Avalonia.ViewModels;

/// <summary>Содержимое карточки узла на холсте.</summary>
public sealed partial class AgentCard : ObservableObject
{
    public string Id { get; init; } = string.Empty;
    [ObservableProperty] public partial string Title { get; set; } = string.Empty;
    [ObservableProperty] public partial string Description { get; set; } = string.Empty;
    [ObservableProperty] public partial string Summary { get; set; } = string.Empty;
    [ObservableProperty] public partial bool HasIssue { get; set; }

    /// <summary>У агента узла есть несохранённые правки: карточка показывает сохранённое.</summary>
    [ObservableProperty] public partial bool IsDirty { get; set; }
}

/// <summary>Вывод узла: боковые — обычные связи, нижние — связи возврата с пределом повторов.</summary>
public sealed partial class AgentPin : ObservableObject, IPin, IConnectablePin
{
    [ObservableProperty] public partial string? Name { get; set; }
    [ObservableProperty] public partial INode? Parent { get; set; }
    [ObservableProperty] public partial double X { get; set; }
    [ObservableProperty] public partial double Y { get; set; }
    [ObservableProperty] public partial double Width { get; set; } = 10;
    [ObservableProperty] public partial double Height { get; set; } = 10;
    [ObservableProperty] public partial PinAlignment Alignment { get; set; }
    public PinDirection Direction { get; set; }
    public int BusWidth { get; set; } = 1;

    public bool CanConnect() => true;
    public bool CanDisconnect() => true;
    public void OnCreated() => this.Created?.Invoke(this, new PinCreatedEventArgs(this));
    public void OnRemoved() => this.Removed?.Invoke(this, new PinRemovedEventArgs(this));
    public void OnMoved() => this.Moved?.Invoke(this, new PinMovedEventArgs(this, this.X, this.Y));
    public void OnSelected() => this.Selected?.Invoke(this, new PinSelectedEventArgs(this));
    public void OnDeselected() => this.Deselected?.Invoke(this, new PinDeselectedEventArgs(this));
    public void OnResized() => this.Resized?.Invoke(this, new PinResizedEventArgs(this, this.X, this.Y, this.Width, this.Height));
    public void OnConnected() => this.Connected?.Invoke(this, new PinConnectedEventArgs(this));
    public void OnDisconnected() => this.Disconnected?.Invoke(this, new PinDisconnectedEventArgs(this));

    public event EventHandler<PinCreatedEventArgs>? Created;
    public event EventHandler<PinRemovedEventArgs>? Removed;
    public event EventHandler<PinMovedEventArgs>? Moved;
    public event EventHandler<PinSelectedEventArgs>? Selected;
    public event EventHandler<PinDeselectedEventArgs>? Deselected;
    public event EventHandler<PinResizedEventArgs>? Resized;
    public event EventHandler<PinConnectedEventArgs>? Connected;
    public event EventHandler<PinDisconnectedEventArgs>? Disconnected;
}

/// <summary>Узел графа на холсте.</summary>
public sealed partial class AgentNode : ObservableObject, INode
{
    public const double CardWidth = 220;
    public const double CardHeight = 112;

    public AgentNode(AgentGraph graph, string id, string agent, double x, double y)
    {
        this.Parent = graph;
        this.Id = id;
        this.Card = new AgentCard { Id = id };
        this.Agent = agent;
        this.X = x;
        this.Y = y;
        this.Content = this.Card;
        this.Input = this.Pin(PinAlignment.Left, PinDirection.Input, 0, CardHeight / 2);
        this.Output = this.Pin(PinAlignment.Right, PinDirection.Output, CardWidth, CardHeight / 2);
        this.ReturnInput = this.Pin(PinAlignment.Bottom, PinDirection.Input, CardWidth * 0.3, CardHeight);
        this.ReturnOutput = this.Pin(PinAlignment.Bottom, PinDirection.Output, CardWidth * 0.7, CardHeight);
        this.Pins = new ObservableCollection<IPin> { this.Input, this.Output, this.ReturnInput, this.ReturnOutput };
    }

    public string Id { get; }
    [ObservableProperty] public partial string Agent { get; set; }
    public AgentCard Card { get; }
    public AgentPin Input { get; }
    public AgentPin Output { get; }
    public AgentPin ReturnInput { get; }
    public AgentPin ReturnOutput { get; }

    [ObservableProperty] public partial string? Name { get; set; }
    [ObservableProperty] public partial INode? Parent { get; set; }
    [ObservableProperty] public partial double X { get; set; }
    [ObservableProperty] public partial double Y { get; set; }
    [ObservableProperty] public partial double Width { get; set; } = CardWidth;
    [ObservableProperty] public partial double Height { get; set; } = CardHeight;
    [ObservableProperty] public partial double Rotation { get; set; }
    [ObservableProperty] public partial object? Content { get; set; }
    [ObservableProperty] public partial IList<IPin>? Pins { get; set; }
    [ObservableProperty] public partial bool IsVisible { get; set; } = true;
    [ObservableProperty] public partial bool IsLocked { get; set; }

    public bool CanSelect() => true;
    public bool CanRemove() => true;
    public bool CanMove() => true;
    public bool CanResize() => false;

    public void Move(double deltaX, double deltaY)
    {
        this.X += deltaX;
        this.Y += deltaY;
    }

    public void Resize(double deltaX, double deltaY, NodeResizeDirection direction)
    {
    }

    public void OnCreated() => this.Created?.Invoke(this, new NodeCreatedEventArgs(this));
    public void OnRemoved() => this.Removed?.Invoke(this, new NodeRemovedEventArgs(this));
    public void OnMoved() => this.Moved?.Invoke(this, new NodeMovedEventArgs(this, this.X, this.Y));
    public void OnSelected() => this.Selected?.Invoke(this, new NodeSelectedEventArgs(this));
    public void OnDeselected() => this.Deselected?.Invoke(this, new NodeDeselectedEventArgs(this));
    public void OnResized() => this.Resized?.Invoke(this, new NodeResizedEventArgs(this, this.X, this.Y, this.Width, this.Height));

    public event EventHandler<NodeCreatedEventArgs>? Created;
    public event EventHandler<NodeRemovedEventArgs>? Removed;
    public event EventHandler<NodeMovedEventArgs>? Moved;
    public event EventHandler<NodeSelectedEventArgs>? Selected;
    public event EventHandler<NodeDeselectedEventArgs>? Deselected;
    public event EventHandler<NodeResizedEventArgs>? Resized;

    private AgentPin Pin(PinAlignment side, PinDirection direction, double x, double y) =>
        new() { Parent = this, Alignment = side, Direction = direction, X = x, Y = y };
}

/// <summary>Связь: условие и предел повторов; <see cref="Name"/> — подпись на стрелке.</summary>
public sealed partial class AgentConnector : ObservableObject, IConnector
{
    [ObservableProperty] public partial EdgeCondition? Condition { get; set; }
    [ObservableProperty] public partial int? MaxRepeats { get; set; }
    [ObservableProperty] public partial bool HasIssue { get; set; }

    [ObservableProperty] public partial string? Name { get; set; }
    [ObservableProperty] public partial IDrawingNode? Parent { get; set; }
    [ObservableProperty] public partial ConnectorOrientation Orientation { get; set; }
    [ObservableProperty] public partial ConnectorStyle Style { get; set; }
    [ObservableProperty] public partial ConnectorRoutingMode RoutingMode { get; set; }
    [ObservableProperty] public partial ConnectorArrowStyle StartArrow { get; set; }
    [ObservableProperty] public partial ConnectorArrowStyle EndArrow { get; set; } = ConnectorArrowStyle.Arrow;
    [ObservableProperty] public partial IPin? Start { get; set; }
    [ObservableProperty] public partial IPin? End { get; set; }
    [ObservableProperty] public partial double Offset { get; set; } = 50;
    [ObservableProperty] public partial IList<ConnectorPoint> Waypoints { get; set; } = new ObservableCollection<ConnectorPoint>();
    [ObservableProperty] public partial bool IsVisible { get; set; } = true;
    [ObservableProperty] public partial bool IsLocked { get; set; }

    /// <summary>Подпись связи: «не содержит: APPROVED · до 3 повторов».</summary>
    public static string Label(EdgeCondition? condition, int? maxRepeats)
    {
        var parts = new List<string>(2);
        if (condition is not null)
        {
            var text = condition.Text.Length > 32 ? condition.Text[..31] + "…" : condition.Text;
            parts.Add($"{(condition.Kind == EdgeConditionKind.Contains ? "содержит" : "не содержит")}: {text}");
        }

        if (maxRepeats is { } n)
        {
            parts.Add($"до {n} {(n % 10 == 1 && n % 100 != 11 ? "повтора" : "повторов")}");
        }

        return string.Join(" · ", parts);
    }

    partial void OnConditionChanged(EdgeCondition? value) => this.Name = Label(value, this.MaxRepeats);

    partial void OnMaxRepeatsChanged(int? value)
    {
        this.Name = Label(this.Condition, value);
        this.Route();
    }

    /// <summary>
    /// Выводы выбираются по наличию предела: связь возврата идёт дугой снизу. Дугой идёт и встречная связь без предела —
    /// иначе она легла бы поверх прямой и её было бы не выбрать. В файле графа выводы не хранятся.
    /// </summary>
    public void Route()
    {
        if (this.Start?.Parent is AgentNode from && this.End?.Parent is AgentNode to)
        {
            var back = this.MaxRepeats is not null || (this.Parent is AgentGraph graph && graph.Links.Any(
                l => l != this && l.MaxRepeats is null && l.Start!.Parent == to && l.End!.Parent == from));
            this.Start = back ? from.ReturnOutput : from.Output;
            this.End = back ? to.ReturnInput : to.Input;
            this.Offset = back ? 110 : 44;
        }
    }

    public bool CanSelect() => true;
    public bool CanRemove() => true;
    public void OnCreated() => this.Created?.Invoke(this, new ConnectorCreatedEventArgs(this));
    public void OnRemoved() => this.Removed?.Invoke(this, new ConnectorRemovedEventArgs(this));
    public void OnSelected() => this.Selected?.Invoke(this, new ConnectorSelectedEventArgs(this));
    public void OnDeselected() => this.Deselected?.Invoke(this, new ConnectorDeselectedEventArgs(this));
    public void OnStartChanged() => this.StartChanged?.Invoke(this, new ConnectorStartChangedEventArgs(this));
    public void OnEndChanged() => this.EndChanged?.Invoke(this, new ConnectorEndChangedEventArgs(this));

    public event EventHandler<ConnectorCreatedEventArgs>? Created;
    public event EventHandler<ConnectorRemovedEventArgs>? Removed;
    public event EventHandler<ConnectorSelectedEventArgs>? Selected;
    public event EventHandler<ConnectorDeselectedEventArgs>? Deselected;
    public event EventHandler<ConnectorStartChangedEventArgs>? StartChanged;
    public event EventHandler<ConnectorEndChangedEventArgs>? EndChanged;
}

/// <summary>Настройки холста.</summary>
public sealed class AgentGraphSettings : IDrawingNodeSettings
{
    public bool EnableConnections { get; set; } = true;
    public bool RequireDirectionalConnections { get; set; } = true;
    public bool RequireMatchingBusWidth { get; set; }
    public bool EnableMultiplePinConnections { get; set; } = true;
    public bool AllowSelfConnections { get; set; }
    public bool AllowDuplicateConnections { get; set; }
    public ConnectionValidationHandler? ConnectionValidator { get; set; }
    public bool EnableInk { get; set; }
    public bool IsInkMode { get; set; }
    public IList<InkPen>? InkPens { get; set; }
    public InkPen? ActivePen { get; set; }
    public bool EnableSnap { get; set; } = true;
    public double SnapX { get; set; } = 8;
    public double SnapY { get; set; } = 8;
    public double NudgeStep { get; set; } = 1;
    public double NudgeMultiplier { get; set; } = 10;
    public bool EnableGrid { get; set; }
    public double GridCellWidth { get; set; } = 24;
    public double GridCellHeight { get; set; } = 24;
    public bool EnableGuides { get; set; }
    public double GuideSnapTolerance { get; set; } = 6;
    public bool EnableConnectorRouting { get; set; }
    public double RoutingGridSize { get; set; } = 8;
    public double RoutingObstaclePadding { get; set; } = 8;
    public ConnectorRoutingAlgorithm RoutingAlgorithm { get; set; }
    public double RoutingBendPenalty { get; set; } = 1;
    public double RoutingDiagonalCost { get; set; } = 1.4;
    public double RoutingCornerRadius { get; set; } = 8;
    public int RoutingMaxCells { get; set; } = 10000;
    public ConnectorStyle DefaultConnectorStyle { get; set; } = ConnectorStyle.Bezier;
}

/// <summary>Открытый на холсте граф: механика мыши делегируется <see cref="DrawingNodeEditor"/> из пакета Model.</summary>
public sealed partial class AgentGraph : ObservableObject, IDrawingNode, IDrawingNodeFactory
{
    private readonly DrawingNodeEditor editor;
    private readonly HashSet<AgentConnector> watched = [];
    private ISet<INode>? selectedNodes;
    private ISet<IConnector>? selectedConnectors;
    private INodeSerializer? serializer;

    public AgentGraph()
    {
        this.editor = new DrawingNodeEditor(this, this);
        this.DeleteNodesCommand = new RelayCommand(this.DeleteNodes);
        this.SelectAllNodesCommand = new RelayCommand(this.SelectAllNodes);
        this.DeselectAllNodesCommand = new RelayCommand(this.DeselectAllNodes);
        this.Settings = new AgentGraphSettings
        {
            // Между парой узлов — одна связь в направлении, с собой — ни одной (выводы у них разные, библиотека этого не видит).
            ConnectionValidator = context =>
                context.Start.Parent is AgentNode from && context.End.Parent is AgentNode to && from != to
                && !this.Links.Any(l => l.Start!.Parent == from && l.End!.Parent == to),
        };

        ((ObservableCollection<INode>)this.Nodes!).CollectionChanged += (_, args) =>
        {
            foreach (var node in args.NewItems?.OfType<AgentNode>() ?? [])
            {
                node.PropertyChanged += (_, _) => this.Changed?.Invoke();
            }

            this.Changed?.Invoke();
        };
        ((ObservableCollection<IConnector>)this.Connectors!).CollectionChanged += (_, args) =>
        {
            foreach (var connector in args.NewItems?.OfType<AgentConnector>() ?? [])
            {
                this.Watch(connector);
            }

            this.Changed?.Invoke();
        };
    }

    /// <summary>Что-то в графе изменилось: узлы, связи или их свойства.</summary>
    public event Action? Changed;

    /// <summary>Файл, из которого загружен граф: тот же файл после перечитывания не сбрасывает сдвиг и масштаб холста.</summary>
    public string? SourcePath { get; init; }

    public IEnumerable<AgentNode> AgentNodes => this.Nodes!.OfType<AgentNode>();

    /// <summary>Законченные связи (тянущаяся мышью ещё не имеет узла на конце), в порядке файла.</summary>
    public IEnumerable<AgentConnector> Links =>
        this.Connectors!.OfType<AgentConnector>().Where(c => c.Start?.Parent is AgentNode && c.End?.Parent is AgentNode);

    public static AgentGraph Load(WorkflowGraph source)
    {
        var graph = new AgentGraph { Name = source.Name, IsProject = source.IsProject, SourcePath = source.FilePath };
        var byId = new Dictionary<string, AgentNode>(StringComparer.Ordinal);
        foreach (var node in source.Nodes)
        {
            var added = new AgentNode(graph, node.Id, node.Agent, node.X, node.Y);
            byId[node.Id] = added;
            graph.Nodes!.Add(added);
        }

        foreach (var edge in source.Edges)
        {
            if (byId.TryGetValue(edge.From, out var from) && byId.TryGetValue(edge.To, out var to))
            {
                graph.AddEdge(from, to, edge.Condition, edge.MaxRepeats);
            }
        }

        return graph;
    }

    public AgentConnector AddEdge(AgentNode from, AgentNode to, EdgeCondition? condition = null, int? maxRepeats = null)
    {
        var connector = new AgentConnector
        {
            Parent = this,
            Start = from.Output,
            End = to.Input,
            Offset = 44,
            Condition = condition,
            MaxRepeats = maxRepeats,
        };
        this.Connectors!.Add(connector);
        connector.Route();
        return connector;
    }

    public AgentNode AddNode(string agent, double x, double y)
    {
        var n = 1;
        while (this.AgentNodes.Any(node => node.Id == $"n{n}"))
        {
            n++;
        }

        var added = new AgentNode(this, $"n{n}", agent, x, y);
        this.Nodes!.Add(added);
        return added;
    }

    public WorkflowGraph ToGraph(string? filePath = null) => new(
        this.Name ?? string.Empty,
        [.. this.AgentNodes.Select(n => new GraphNode(n.Id, n.Agent, n.X, n.Y))],
        [.. this.Links.Select(l => new GraphEdge(((AgentNode)l.Start!.Parent!).Id, ((AgentNode)l.End!.Parent!).Id, l.Condition, l.MaxRepeats))],
        filePath,
        this.IsProject);

    /// <summary>Удаляет выбранные узлы (вместе с их связями) и выбранные связи.</summary>
    public void DeleteSelected()
    {
        var nodes = this.selectedNodes?.ToHashSet() ?? [];
        var connectors = this.Connectors!
            .Where(c => this.selectedConnectors?.Contains(c) == true || nodes.Contains(c.Start?.Parent!) || nodes.Contains(c.End?.Parent!))
            .ToList();
        this.selectedNodes = null;
        this.selectedConnectors = null;
        foreach (var connector in connectors)
        {
            this.Connectors!.Remove(connector);
        }

        foreach (var node in nodes)
        {
            this.Nodes!.Remove(node);
        }

        this.NotifySelectionChanged();
    }

    public void Select(INode? node, IConnector? connector)
    {
        this.NotifyDeselectedNodes();
        this.NotifyDeselectedConnectors();
        this.selectedNodes = node is null ? null : new HashSet<INode> { node };
        this.selectedConnectors = connector is null ? null : new HashSet<IConnector> { connector };
        node?.OnSelected();
        connector?.OnSelected();
        this.NotifySelectionChanged();
    }

    [ObservableProperty] public partial string? Name { get; set; }
    [ObservableProperty] public partial bool IsProject { get; set; }
    [ObservableProperty] public partial INode? Parent { get; set; }
    [ObservableProperty] public partial double X { get; set; }
    [ObservableProperty] public partial double Y { get; set; }
    [ObservableProperty] public partial double Width { get; set; } = 2400;
    [ObservableProperty] public partial double Height { get; set; } = 1400;
    [ObservableProperty] public partial double Rotation { get; set; }
    [ObservableProperty] public partial object? Content { get; set; }
    [ObservableProperty] public partial IList<IPin>? Pins { get; set; }
    [ObservableProperty] public partial bool IsVisible { get; set; } = true;
    [ObservableProperty] public partial bool IsLocked { get; set; }
    [ObservableProperty] public partial IList<INode>? Nodes { get; set; } = new ObservableCollection<INode>();
    [ObservableProperty] public partial IList<IConnector>? Connectors { get; set; } = new ObservableCollection<IConnector>();
    [ObservableProperty] public partial IList<InkStroke>? InkStrokes { get; set; }

    [ObservableProperty] public partial AgentNode? SelectedNode { get; set; }
    [ObservableProperty] public partial AgentConnector? SelectedConnector { get; set; }

    public IDrawingNodeSettings Settings { get; set; }

    public ICommand CutNodesCommand => null!;
    public ICommand CopyNodesCommand => null!;
    public ICommand PasteNodesCommand => null!;
    public ICommand DuplicateNodesCommand => null!;
    public ICommand DrawInkCommand => null!;
    public ICommand ConvertInkCommand => null!;
    public ICommand AddPenCommand => null!;
    public ICommand ClearInkCommand => null!;
    public ICommand UndoCommand => null!;
    public ICommand RedoCommand => null!;
    public ICommand SelectAllNodesCommand { get; }
    public ICommand DeselectAllNodesCommand { get; }
    public ICommand DeleteNodesCommand { get; }
    public ICommand AlignNodesCommand => null!;
    public ICommand DistributeNodesCommand => null!;
    public ICommand OrderNodesCommand => null!;
    public ICommand LockSelectionCommand => null!;
    public ICommand UnlockSelectionCommand => null!;
    public ICommand HideSelectionCommand => null!;
    public ICommand ShowSelectionCommand => null!;
    public ICommand ShowAllCommand => null!;

    public event SelectionChangedEventHandler? SelectionChanged;
    public event EventHandler<ConnectionRejectedEventArgs>? ConnectionRejected;
    public event EventHandler<NodeCreatedEventArgs>? Created;
    public event EventHandler<NodeRemovedEventArgs>? Removed;
    public event EventHandler<NodeMovedEventArgs>? Moved;
    public event EventHandler<NodeSelectedEventArgs>? Selected;
    public event EventHandler<NodeDeselectedEventArgs>? Deselected;
    public event EventHandler<NodeResizedEventArgs>? Resized;

    public IPin CreatePin() => new AgentPin();
    public IConnector CreateConnector() => new AgentConnector();
    public IList<T> CreateList<T>() => new ObservableCollection<T>();

    public ISet<INode>? GetSelectedNodes() => this.selectedNodes;
    public void SetSelectedNodes(ISet<INode>? nodes) => this.selectedNodes = nodes;
    public ISet<IConnector>? GetSelectedConnectors() => this.selectedConnectors;
    public void SetSelectedConnectors(ISet<IConnector>? connectors) => this.selectedConnectors = connectors;

    public void NotifySelectionChanged()
    {
        this.SelectedNode = this.selectedNodes is { Count: 1 } ? this.selectedNodes.First() as AgentNode : null;
        this.SelectedConnector = this.SelectedNode is null && this.selectedConnectors is { Count: 1 }
            ? this.selectedConnectors.First() as AgentConnector
            : null;
        this.SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public void NotifyConnectionRejected(IPin start, IPin end) =>
        this.ConnectionRejected?.Invoke(this, new ConnectionRejectedEventArgs(start, end));

    public void NotifyDeselectedNodes()
    {
        foreach (var node in this.selectedNodes ?? Enumerable.Empty<INode>())
        {
            node.OnDeselected();
        }
    }

    public void NotifyDeselectedConnectors()
    {
        foreach (var connector in this.selectedConnectors ?? Enumerable.Empty<IConnector>())
        {
            connector.OnDeselected();
        }
    }

    public INodeSerializer? GetSerializer() => this.serializer;
    public void SetSerializer(INodeSerializer? value) => this.serializer = value;
    public T? Clone<T>(T source) => this.editor.Clone(source);
    public bool IsPinConnected(IPin pin) => this.editor.IsPinConnected(pin);
    public bool IsConnectorMoving() => this.editor.IsConnectorMoving();
    public void CancelConnector() => this.editor.CancelConnector();
    public bool CanSelectNodes() => this.editor.CanSelectNodes();
    public bool CanSelectConnectors() => this.editor.CanSelectConnectors();
    public bool CanConnectPin(IPin pin) => this.editor.CanConnectPin(pin);
    public void DrawingLeftPressed(double x, double y) => this.editor.DrawingLeftPressed(x, y);
    public void DrawingRightPressed(double x, double y) => this.editor.DrawingRightPressed(x, y);
    public void ConnectorLeftPressed(IPin pin, bool showWhenMoving) => this.editor.ConnectorLeftPressed(pin, showWhenMoving);
    public void ConnectorMove(double x, double y) => this.editor.ConnectorMove(x, y);
    public void CutNodes() => this.editor.CutNodes();
    public void CopyNodes() => this.editor.CopyNodes();
    public void PasteNodes() => this.editor.PasteNodes();
    public void DuplicateNodes() => this.editor.DuplicateNodes();
    public void DeleteNodes() => this.DeleteSelected();
    public void AlignSelectedNodes(NodeAlignment alignment) => this.editor.AlignSelectedNodes(alignment);
    public void DistributeSelectedNodes(NodeDistribution distribution) => this.editor.DistributeSelectedNodes(distribution);
    public void OrderSelectedNodes(NodeOrder order) => this.editor.OrderSelectedNodes(order);
    public void LockSelection() => this.editor.LockSelection();
    public void UnlockSelection() => this.editor.UnlockSelection();
    public void HideSelection() => this.editor.HideSelection();
    public void ShowSelection() => this.editor.ShowSelection();
    public void ShowAll() => this.editor.ShowAll();
    public void SelectAllNodes() => this.editor.SelectAllNodes();
    public void DeselectAllNodes() => this.editor.DeselectAllNodes();

    // Сам граф как INode: вложенных графов нет.
    public bool CanSelect() => false;
    public bool CanRemove() => false;
    public bool CanMove() => false;
    public bool CanResize() => false;
    public void Move(double deltaX, double deltaY)
    {
    }

    public void Resize(double deltaX, double deltaY, NodeResizeDirection direction)
    {
    }

    public void OnCreated() => this.Created?.Invoke(this, new NodeCreatedEventArgs(this));
    public void OnRemoved() => this.Removed?.Invoke(this, new NodeRemovedEventArgs(this));
    public void OnMoved() => this.Moved?.Invoke(this, new NodeMovedEventArgs(this, this.X, this.Y));
    public void OnSelected() => this.Selected?.Invoke(this, new NodeSelectedEventArgs(this));
    public void OnDeselected() => this.Deselected?.Invoke(this, new NodeDeselectedEventArgs(this));
    public void OnResized() => this.Resized?.Invoke(this, new NodeResizedEventArgs(this, this.X, this.Y, this.Width, this.Height));

    private void Watch(AgentConnector connector)
    {
        if (!this.watched.Add(connector))
        {
            return;
        }

        // Связь, которую тянут мышью, попадает в список без узла на конце: узел появляется при отпускании.
        var drawn = connector.End?.Parent is null;
        connector.PropertyChanged += (_, args) =>
        {
            if (drawn && args.PropertyName == nameof(AgentConnector.End) && connector.End?.Parent is AgentNode)
            {
                drawn = false;
                // Нарисованная нижними выводами связь — возврат: сразу получает предел по умолчанию.
                if ((connector.Start as AgentPin)?.Alignment == PinAlignment.Bottom
                    && (connector.End as AgentPin)?.Alignment == PinAlignment.Bottom)
                {
                    connector.MaxRepeats = GraphValidator.DefaultMaxRepeats;
                }

                connector.Route();
                this.Select(null, connector);
            }

            if (args.PropertyName is nameof(AgentConnector.Condition) or nameof(AgentConnector.MaxRepeats) or nameof(AgentConnector.End))
            {
                this.Changed?.Invoke();
            }
        };
    }
}
