using System.Diagnostics;
using System.Globalization;
using ValveResourceFormat.Graphs;

namespace FastUi;

/// <summary>
/// A node graph tab like Source 2 Viewer's graph viewers: cards, sockets and wires laid out by the library's graph
/// layout and drawn with the draw list. A left drag on empty canvas or a middle drag pans, the wheel zooms about the
/// cursor (Shift and Ctrl pan instead), a click selects a node or wire and a drag moves the node (Ctrl moves its whole
/// chain). The sidebar has search, wire style, rebuild toggles, a subtitle filter and the legend, and a right click
/// opens the isolate commands. The graph is built and laid out on a worker thread.
/// </summary>
internal abstract partial class GraphView : IResourceViewer
{
    /// <summary>Distance a pressed node must travel before it moves, in graph units.</summary>
    private const float DragThreshold = 4;

    private const float ZoomStep = 1.25f;
    private const float MaxZoom = 2;

    /// <summary>Distance one wheel notch pans with Shift or Ctrl held, in framebuffer pixels.</summary>
    private const float WheelPan = 50;

    private const int MaxFilterRows = 12;
    private const float FilterRowHeight = 22;
    private const float FilterGap = 4;

    private static readonly string[] WireStyles = ["Curved", "Straight"];

    private readonly Action Wake;
    private readonly Action<RectI, DrawList> DrawAction;
    private readonly PopupMenu ContextMenu = new();
    private readonly Lock DisposeLock = new();

    private GraphDocument Document = new();
    private bool Started;
    private bool Ready;

    // Node tag to select and center once the graph is built, set from another tab
    private object? PendingFocusTag;
    private bool Disposed;

    /// <summary>Set while a build or layout runs on the worker; the UI leaves the document alone until it clears.</summary>
    private volatile bool WorkerRunning;

    /// <summary>The UI's view of <see cref="WorkerRunning"/>, cleared once the finished work was taken.</summary>
    private bool Working;

    private string WorkLabel = string.Empty;
    private long WorkStartedAt;
    private volatile string? Error;

    /// <summary>Framebuffer pixels per graph unit.</summary>
    private float Zoom = 1;
    private float MinZoom = 0.01f;

    /// <summary>Graph point at the top left corner of the canvas.</summary>
    private Vector2 Origin;
    private bool NeedsFit = true;
    private RectI CanvasRect;

    private enum Gesture
    {
        None,
        Pan,
        MoveNode,
    }

    private Gesture Dragging;
    private Vector2 LastMouse;
    private Vector2 LastGraphPoint;
    private Vector2 DragOrigin;
    private bool DragStarted;
    private bool WasMiddleDown;
    private GraphNode? HoveredNode;
    private GraphWire? HoveredWire;

    private string Search = string.Empty;
    private GraphNode? LastSearchResult;
    private int WireStyle;
    private bool StateMachines;
    private bool ParameterWires;
    private bool ShowParameterWireToggle;
    private bool PendingFullRelayout;

    private string[] StatsLines = [];
    private string[] Subtitles = [];
    private bool[] SubtitleVisible = [];
    private readonly List<GraphLegendEntry> LineLegend = [];
    private readonly List<GraphLegendEntry> NodeLegend = [];

    private MenuItem[] MenuItems = [];
    private Action?[] MenuActions = [];

    protected GraphView(Action wake)
    {
        Wake = wake;
        DrawAction = Draw;
    }

    public abstract string TabName { get; }

    public bool IsReady => Ready || Error != null;

    /// <summary>Puts the sidebar left of the graph, as in a tab of its own, instead of right as in a package preview.</summary>
    public bool SidebarOnLeft { get; set; }

    /// <summary>File name for the sidebar header, shown in previews where no tab names the file.</summary>
    public string? HeaderName { get; set; }

    public AtlasImage HeaderIcon { get; set; }

    /// <summary>Opens a file a node references, given its path without the compiled suffix.</summary>
    public Action<string>? OpenFile { get; set; }

    /// <summary>Fills a new document with the graph and lays it out; runs on the worker thread.</summary>
    protected abstract void BuildDocument(GraphDocument document);

    protected virtual bool HasStateMachineToggle => false;

    protected virtual void SetDrawStateMachines(bool draw)
    {
    }

    /// <summary>Whether the graph has parameter feeds to toggle, read once a build finished.</summary>
    protected virtual bool HasParameterWireToggle => false;

    protected virtual void SetDrawParameterWires(bool draw)
    {
    }

    /// <summary>The icon a node's <see cref="GraphNode.IconKey"/> names, at a pixel size.</summary>
    protected virtual bool TryGetIcon(GlyphAtlas atlas, string key, int size, out AtlasImage image)
    {
        image = default;
        return false;
    }

    /// <summary>Releases what the graph source holds once no worker uses it.</summary>
    protected virtual void DisposeResources()
    {
    }

    public void Build(Ui ui)
    {
        if (!Started)
        {
            Started = true;
            StartBuild();
        }

        if (Working && !WorkerRunning)
        {
            Working = false;
            FinishWork();
        }

        if (!Ready)
        {
            if (Error != null)
            {
                ui.CurrentNode.AlignContent(0.5f);
                ui.Text(Error).TextColor(Theme.ContrastSoft);
                return;
            }

            LoadingText.Build(ui, WorkStartedAt, WorkLabel);
            return;
        }

        if (SidebarOnLeft)
        {
            BuildSidebar(ui);
            Sidebar.Divider(ui);
        }

        var canvas = ui.Node().Expand().Clip().OnDraw(DrawAction);
        CanvasRect = canvas.Rect;

        if (PendingFocusTag != null && Ready && !Working && CanvasRect.Width > 0)
        {
            FocusTagNow(PendingFocusTag);
            PendingFocusTag = null;
        }

        if (Working)
        {
            using var loading = canvas.Enter();
            LoadingText.Build(ui, WorkStartedAt, WorkLabel);
        }
        else
        {
            HandleInput(ui, canvas);
        }

        if (!SidebarOnLeft)
        {
            Sidebar.Divider(ui);
            BuildSidebar(ui);
        }

        var picked = ContextMenu.Build(ui, MenuItems);

        if (picked >= 0 && !Working)
        {
            MenuActions[picked]?.Invoke();
        }
    }

    private void RunWork(string label, Action work)
    {
        Working = true;
        WorkerRunning = true;
        WorkLabel = label;
        WorkStartedAt = Stopwatch.GetTimestamp();
        HoveredNode = null;
        HoveredWire = null;
        Dragging = Gesture.None;

        var thread = new Thread(() =>
        {
            try
            {
                work();
            }
            catch (Exception e)
            {
                Error = e.Message;
            }

            lock (DisposeLock)
            {
                WorkerRunning = false;

                if (Disposed)
                {
                    DisposeResources();
                }
            }

            Wake();
        })
        {
            IsBackground = true,
            Name = "GraphLayout",
        };
        thread.Start();
    }

    /// <summary>Builds the graph again into a new document, as after a toggle that changes what the builder emits.</summary>
    private void StartBuild() => RunWork("Building graph\u2026", () =>
    {
        var document = new GraphDocument();
        BuildDocument(document);
        Document = document;
    });

    private void StartLayout() => RunWork("Laying out graph\u2026", Document.LayoutNodesPacked);

    /// <summary>Takes the result of the worker on the UI thread: refreshes the sidebar and fits the view.</summary>
    private void FinishWork()
    {
        Ready = true;
        WireShapes.Clear();
        LastSearchResult = null;
        Document.SearchHighlight = Search;
        ShowParameterWireToggle = HasParameterWireToggle;
        NeedsFit = true;

        var subtitles = Document.GetDistinctSubtitles();

        if (!subtitles.SequenceEqual(Subtitles))
        {
            Subtitles = [.. subtitles];
            SubtitleVisible = new bool[Subtitles.Length];
            Array.Fill(SubtitleVisible, true);
        }

        RefreshStats();
        RefreshLegend();
    }

    /// <summary>Rebuilds the stats lines, or leaves it to the end of running work.</summary>
    protected void RefreshStats()
    {
        if (!Working)
        {
            StatsLines = [.. BuildStatsLines(Document.GetComponents().Count)];
        }
    }

    protected virtual List<string> BuildStatsLines(int islandCount)
    {
        var (selfLoops, orphans) = Document.CountSelfLoopsAndOrphans();
        var lines = new List<string>
        {
            Count(Document.NodeCount, "node", "nodes"),
            Count(Document.WireCount, "connection", "connections"),
            Count(islandCount, "island", "islands"),
        };

        if (selfLoops > 0)
        {
            lines.Add(Count(selfLoops, "self-loop", "self-loops"));
        }

        if (orphans > 0)
        {
            lines.Add(Count(orphans, "unconnected node", "unconnected nodes"));
        }

        return lines;
    }

    protected static string Count(int count, string singular, string plural)
    {
        var noun = count == 1 ? singular : plural;
        return string.Create(CultureInfo.InvariantCulture, $"{count} {noun}");
    }

    /// <summary>Splits the legend into wire samples and node swatches, keeping only the hues the graph draws.</summary>
    private void RefreshLegend()
    {
        LineLegend.Clear();
        NodeLegend.Clear();

        HashSet<GraphHue> categories = [];
        HashSet<GraphHue> tints = [];
        HashSet<GraphHue> lines = [];
        HashSet<GraphHue> dashed = [];

        foreach (var node in Document.Nodes)
        {
            categories.Add(node.EffectiveCategory);

            if (node.BodyTint is { } tint)
            {
                tints.Add(tint);
            }

            foreach (var socket in node.Inputs)
            {
                lines.Add(socket.Hue);
            }

            foreach (var socket in node.Outputs)
            {
                lines.Add(socket.Hue);
            }
        }

        foreach (var wire in Document.Wires)
        {
            (wire.Dashed ? dashed : lines).Add(wire.From.Hue);
        }

        foreach (var entry in Document.Legend)
        {
            var present = entry.Kind switch
            {
                GraphLegendKind.Category => categories.Contains(entry.Hue),
                GraphLegendKind.BodyTint => tints.Contains(entry.Hue),
                GraphLegendKind.DashedWire => dashed.Contains(entry.Hue),
                _ => lines.Contains(entry.Hue),
            };

            if (!present)
            {
                continue;
            }

            (entry.Kind is GraphLegendKind.Category or GraphLegendKind.BodyTint ? NodeLegend : LineLegend).Add(entry);
        }
    }

    private Vector2 ToGraph(Vector2 screen) => Origin + ((screen - new Vector2(CanvasRect.X, CanvasRect.Y)) / Zoom);

    private void HandleInput(Ui ui, Node canvas)
    {
        var input = ui.Input;
        var mouse = new Vector2(input.MouseX, input.MouseY);
        var hovered = canvas.OnHover() && !ContextMenu.IsOpen;
        var middlePressed = input.MiddleDown && !WasMiddleDown;
        WasMiddleDown = input.MiddleDown;

        if (Dragging != Gesture.None && !input.MouseDown && !input.MiddleDown)
        {
            Dragging = Gesture.None;
        }

        var graphPoint = ToGraph(mouse);

        if (canvas.OnPress())
        {
            PressLeft(input, graphPoint);
        }
        else if (hovered && middlePressed && Dragging == Gesture.None)
        {
            Dragging = Gesture.Pan;
        }

        switch (Dragging)
        {
            case Gesture.Pan:
                Origin -= (mouse - LastMouse) / Zoom;
                break;

            case Gesture.MoveNode:
                DragNodes(graphPoint, input.Ctrl);
                break;
        }

        LastMouse = mouse;

        if (Dragging == Gesture.None && hovered)
        {
            (HoveredNode, HoveredWire) = HitTest(graphPoint);
        }
        else if (!hovered)
        {
            HoveredNode = null;
            HoveredWire = null;
        }

        if (hovered && input.WheelY != 0)
        {
            Scroll(input, mouse);
        }

        if (canvas.OnDoubleClick() && HitTest(graphPoint).Node is { ExternalResourceName: { } resource })
        {
            OpenFile?.Invoke(resource);
        }

        if (canvas.OnRightClick() && Dragging == Gesture.None)
        {
            OpenContextMenu(HitTest(graphPoint).Node, mouse);
        }

        if (hovered && !ui.TextFocused && input.Keys.Contains(UiKey.Home))
        {
            NeedsFit = true;
        }
    }

    private void PressLeft(InputState input, Vector2 graphPoint)
    {
        var (node, wire) = HitTest(graphPoint);

        if (node == null && wire == null && !input.Shift)
        {
            Document.ClearSelection();
        }

        if (wire != null)
        {
            Document.SelectWire(wire);
        }

        if (node == null)
        {
            if (wire == null && !input.Shift && !input.Ctrl)
            {
                Dragging = Gesture.Pan;
            }

            return;
        }

        if (input.Shift)
        {
            Document.ToggleSelection(node);
        }
        else
        {
            Document.SelectNode(node);
        }

        if (Document.Selection.PrimaryNode != null)
        {
            Dragging = Gesture.MoveNode;
            DragStarted = false;
            DragOrigin = graphPoint;
            LastGraphPoint = graphPoint;
            Document.BringNodeToFront(node);
        }
    }

    private void DragNodes(Vector2 graphPoint, bool moveChain)
    {
        // Clicks come with a pixel of jitter; only a real drag may move nodes and drop their routed wires
        if (!DragStarted)
        {
            if (Vector2.DistanceSquared(graphPoint, DragOrigin) < DragThreshold * DragThreshold)
            {
                return;
            }

            DragStarted = true;
        }

        var delta = graphPoint - LastGraphPoint;
        LastGraphPoint = graphPoint;

        if (moveChain && Document.Selection.Connected.Count > 0)
        {
            foreach (var node in Document.Selection.Connected)
            {
                MoveNode(node, delta);
            }
        }
        else if (Document.Selection.PrimaryNode is { } primary)
        {
            MoveNode(primary, delta);
        }
    }

    private void MoveNode(GraphNode node, Vector2 delta)
    {
        node.Position += delta;
        Document.ReanchorWireWaypoints(node);
        InvalidateWireShapes(node);
    }

    private void Scroll(InputState input, Vector2 mouse)
    {
        var notches = input.WheelY;

        if (input.Shift)
        {
            Origin.Y -= notches * WheelPan / Zoom;
            return;
        }

        if (input.Ctrl)
        {
            Origin.X -= notches * WheelPan / Zoom;
            return;
        }

        var anchor = ToGraph(mouse);
        Zoom = Math.Clamp(Zoom * MathF.Pow(ZoomStep, notches), MinZoom, MaxZoom);
        Origin = anchor - ((mouse - new Vector2(CanvasRect.X, CanvasRect.Y)) / Zoom);
    }

    /// <summary>Zooms to show the whole visible graph in the canvas, as when it opens.</summary>
    private void FitToCanvas(RectI rect)
    {
        var (min, max) = GraphBounds();
        var size = max - min;
        var fit = MathF.Min(rect.Width / size.X, rect.Height / size.Y);

        // Zooming out stops once the graph shrinks to 30% of the canvas, never above 1:1 for small graphs
        MinZoom = MathF.Min(1, 0.3f * fit);
        Zoom = Math.Clamp(fit * 0.9f, MinZoom, MaxZoom);
        Origin = ((min + max) * 0.5f) - (new Vector2(rect.Width, rect.Height) * 0.5f / Zoom);
    }

    /// <summary>Whether a node carries the tag, assumed true until the graph is built.</summary>
    public bool HasTag(object tag)
    {
        if (!Ready)
        {
            return true;
        }

        foreach (var node in Document.Nodes)
        {
            if (node.Tag == tag)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Selects and centers the node carrying the tag the next time the graph is shown and built.</summary>
    public void FocusTag(object tag) => PendingFocusTag = tag;

    private void FocusTagNow(object tag)
    {
        foreach (var node in Document.Nodes)
        {
            if (node.Tag == tag)
            {
                FocusNode(node);
                return;
            }
        }
    }

    /// <summary>Selects a node and centers the view on it.</summary>
    private void FocusNode(GraphNode node)
    {
        Document.SelectNode(node);
        NeedsFit = false;

        if (Zoom < 0.4f)
        {
            Zoom = 1;
        }

        var center = node.Position + (Document.MeasuredSizeOf(node) * 0.5f);
        Origin = center - (new Vector2(CanvasRect.Width, CanvasRect.Height) * 0.5f / Zoom);
    }

    /// <summary>Hides every island except the one holding <paramref name="node"/>.</summary>
    protected virtual void FocusIslandOf(GraphNode node)
    {
        Document.Isolate(node, GraphIsolateMode.Island);
        NeedsFit = true;
    }

    protected virtual void ShowAllIslands()
    {
        Document.ShowAllNodes();
        NeedsFit = true;

        // A chain isolated with a relayout moved, so lay everything out again or the restored nodes overlap it
        if (PendingFullRelayout)
        {
            PendingFullRelayout = false;
            StartLayout();
        }
    }

    protected virtual bool HasMultipleIslands => Document.HasMultipleIslands();

    private void OpenContextMenu(GraphNode? node, Vector2 mouse)
    {
        var items = new List<MenuItem>();
        var actions = new List<Action?>();

        void Add(string label, Action action)
        {
            items.Add(new MenuItem(label));
            actions.Add(action);
        }

        if (node != null)
        {
            Document.SelectNode(node);

            if (node.ExternalResourceName is { } resource && OpenFile != null)
            {
                Add($"Open {resource}", () => OpenFile(resource));
            }

            if (HasMultipleIslands)
            {
                Add("Focus on this island", () => FocusIslandOf(node));
            }

            Add("Show everything", ShowAllIslands);
            items.Add(MenuItem.Separator);
            actions.Add(null);

            AddFilter(items, actions, "Isolate chain", () => Document.Isolate(node, GraphIsolateMode.Chain));
            AddFilter(items, actions, "Isolate upstream", () => Document.Isolate(node, GraphIsolateMode.Upstream));
            AddFilter(items, actions, "Isolate downstream", () => Document.Isolate(node, GraphIsolateMode.Downstream));

            if (node.GroupPath != null)
            {
                var groupName = node.GroupPath[(node.GroupPath.LastIndexOf('/') + 1)..];
                AddFilter(items, actions, $"Isolate group '{groupName}'", () => Document.Isolate(node, GraphIsolateMode.Group));
            }
        }
        else
        {
            Add("Show everything", ShowAllIslands);
        }

        MenuItems = [.. items];
        MenuActions = [.. actions];
        ContextMenu.Open(mouse);
    }

    /// <summary>Adds a node filter twice: keeping the surviving nodes in place, and laying out just the survivors.</summary>
    private void AddFilter(List<MenuItem> items, List<Action?> actions, string label, Action filter)
    {
        items.Add(new MenuItem(label));
        actions.Add(() =>
        {
            filter();
            NeedsFit = true;
        });

        items.Add(new MenuItem(label + " (re-layout)"));
        actions.Add(() =>
        {
            filter();
            PendingFullRelayout = true;
            StartLayout();
        });
    }

    private void BuildSidebar(Ui ui)
    {
        using var sidebar = Sidebar.Begin(ui);

        if (HeaderName != null)
        {
            Sidebar.FileHeader(ui, HeaderIcon, HeaderName);
        }

        using var controls = Sidebar.BeginControls(ui);

        using (Sidebar.Section(ui, "Graph"))
        {
            foreach (var line in StatsLines)
            {
                ui.Text(line).TextColor(Theme.Contrast);
            }
        }

        using (Sidebar.Section(ui, "Search"))
        {
            var field = ui.Node().ExpandWidth().Height(Sidebar.ControlHeight).PaddingX(6).AlignContentY(0.5f).Clip()
                .Background(Theme.AppSoft, 4).Border(Theme.Border, 1, 4);

            if (ui.TextField(field, ref Search, "Name search (Enter = next)", Theme.Contrast, Theme.ContrastSoft, Theme.Accent, out var submitted) && !Working)
            {
                Document.SearchHighlight = Search;
                LastSearchResult = null;
            }

            if (submitted && !Working)
            {
                FindNext();
            }
        }

        BuildViewSection(ui);
        BuildFilterSection(ui);
        BuildLegend(ui);

        if (Sidebar.Button(ui, "Reset view") && !Working)
        {
            ResetGraph();
        }
    }

    private void BuildViewSection(Ui ui)
    {
        using var section = Sidebar.Section(ui, "View");

        if (Sidebar.Segmented(ui, "Wires", WireStyles, ref WireStyle))
        {
            WireShapes.Clear();
        }

        if (HasStateMachineToggle && Sidebar.Checkbox(ui, "Draw state machines", ref StateMachines) && !Working)
        {
            SetDrawStateMachines(StateMachines);
            StartBuild();
        }

        if (ShowParameterWireToggle && Sidebar.Checkbox(ui, "Draw parameter wires", ref ParameterWires) && !Working)
        {
            SetDrawParameterWires(ParameterWires);
            StartBuild();
        }

        ui.SetFont(Sidebar.SmallFont);
        ui.Text("Wires are untangled for up to four").TextColor(Theme.ContrastSoft);
        ui.Text("seconds when the graph opens.").TextColor(Theme.ContrastSoft);
        ui.SetFont(Sidebar.BodyFont);

        if (Sidebar.Button(ui, "Reduce Visual Graph Complexity") && !Working)
        {
            RunWork("Reducing visual complexity\u2026", Document.ReduceVisualComplexity);
        }
    }

    private void BuildFilterSection(Ui ui)
    {
        if (Subtitles.Length < 2)
        {
            return;
        }

        using var section = Sidebar.Section(ui, "Filter");
        var rows = Math.Min(Subtitles.Length, MaxFilterRows);
        var list = ui.Node().ExpandWidth().Height((rows * FilterRowHeight) + ((rows - 1) * FilterGap)).FlowDir(Axis.Y).Gap(FilterGap).ScrollY();
        var changed = false;

        using (list.Enter())
        {
            for (var i = 0; i < Subtitles.Length; i++)
            {
                using var id = ui.PushId(i);
                changed |= Sidebar.Checkbox(ui, Subtitles[i], ref SubtitleVisible[i]);
            }
        }

        if (changed && !Working)
        {
            var visible = new List<string>();

            for (var i = 0; i < Subtitles.Length; i++)
            {
                if (SubtitleVisible[i])
                {
                    visible.Add(Subtitles[i]);
                }
            }

            Document.SetSubtitleFilter(visible);
            NeedsFit = true;
        }
    }

    private void BuildLegend(Ui ui)
    {
        if (LineLegend.Count == 0 && NodeLegend.Count == 0)
        {
            return;
        }

        using var section = Sidebar.Section(ui, "Legend");

        if (LineLegend.Count > 0)
        {
            BuildLegendGroup(ui, "Line types", LineLegend);
        }

        if (NodeLegend.Count > 0)
        {
            BuildLegendGroup(ui, "Node types", NodeLegend);
        }
    }

    private static void BuildLegendGroup(Ui ui, string title, List<GraphLegendEntry> entries)
    {
        using var group = ui.Node().ExpandWidth().FlowDir(Axis.Y).Gap(4).Enter();
        ui.Text(title).TextColor(Theme.ContrastSoft);

        for (var i = 0; i < entries.Count; i++)
        {
            using var id = ui.PushId(i);
            var entry = entries[i];

            using var row = ui.Node().ExpandWidth().Height(18).Gap(6).AlignContentY(0.5f).Enter();
            var sample = ui.Node(20, 18);

            switch (entry.Kind)
            {
                case GraphLegendKind.Wire:
                    sample.FillRect(1, 8, 18, 3, GraphPalette.Signal(entry.Hue), 1.5f);
                    break;

                case GraphLegendKind.DashedWire:
                    sample.FillRect(1, 8, 5, 3, GraphPalette.Signal(entry.Hue));
                    sample.FillRect(8, 8, 5, 3, GraphPalette.Signal(entry.Hue));
                    sample.FillRect(15, 8, 4, 3, GraphPalette.Signal(entry.Hue));
                    break;

                case GraphLegendKind.BodyTint:
                    sample.FillRect(4, 3, 12, 12, GraphPalette.BodyTint(entry.Hue), 2);
                    break;

                default:
                    sample.FillRect(4, 3, 12, 12, GraphPalette.Category(entry.Hue), 2);
                    break;
            }

            ui.Text(entry.Label).TextColor(Theme.Contrast);
        }
    }

    private void FindNext()
    {
        var match = Document.FindNextNode(Search, LastSearchResult);
        LastSearchResult = match;

        if (match == null)
        {
            return;
        }

        if (match.Hidden)
        {
            FocusIslandOf(match);
        }

        FocusNode(match);
    }

    /// <summary>Puts every option back to its default and lays the whole graph out again.</summary>
    private void ResetGraph()
    {
        Search = string.Empty;
        LastSearchResult = null;
        Document.SearchHighlight = null;
        Document.ClearSelection();
        WireStyle = 0;
        WireShapes.Clear();
        Array.Fill(SubtitleVisible, true);
        PendingFullRelayout = false;

        // A toggle that was on changed what the builder emits, so build again rather than only lay out
        if (StateMachines || ParameterWires)
        {
            StateMachines = false;
            ParameterWires = false;
            SetDrawStateMachines(false);
            SetDrawParameterWires(false);
            StartBuild();
            return;
        }

        Document.ShowAllNodes();
        StartLayout();
    }

    public void Dispose()
    {
        lock (DisposeLock)
        {
            Disposed = true;

            if (!WorkerRunning)
            {
                DisposeResources();
            }
        }
    }
}
