using System.Diagnostics;
using System.Globalization;
using System.Linq;
using Microsoft.Extensions.Logging;
using ValveResourceFormat.Animation;
using ValveResourceFormat.Renderer;
using ValveResourceFormat.Renderer.Editor;
using ValveResourceFormat.Renderer.Editor.ToolRender;
using ValveResourceFormat.ResourceTypes.ModelAnimation;
using ValveResourceFormat.ResourceTypes.ModelAnimation2;
using ValveResourceFormat.Utils;

namespace FastUi;

/// <summary>
/// Source 2 Viewer's animation graph playback: the model's graphs in the animation list, their parameters, time scale,
/// single steps, recent events, debug text and gizmos for vector and target parameters.
/// </summary>
internal sealed partial class ModelView
{
    private const float GraphTickTime = 1f / 60f;
    private const int GraphEventLines = 8;
    private const float GraphEventLingerSeconds = 1.5f;
    private const string UnsetIdText = "(none)";
    private const string Spaces = "                    ";
    private const int GraphDebugTextCapacity = 16384;

    // Held step button: first repeat after the delay, then one per interval, in milliseconds
    private const double StepRepeatDelay = 500;
    private const double StepRepeatInterval = 33;

    /// <summary>One of the model's animation graphs, with the sidebar state of its parameters.</summary>
    private sealed class GraphSession(string displayName, AnimationGraph graph, FloatControl[] floats, IdControl[] ids, BoolControl[] bools, GizmoParameter[] vectors, GizmoParameter[] targets)
    {
        public string DisplayName { get; } = displayName;

        /// <summary>The graph, read and written on the render thread only.</summary>
        public AnimationGraph Graph { get; } = graph;

        public FloatControl[] Floats { get; } = floats;
        public IdControl[] Ids { get; } = ids;
        public BoolControl[] Bools { get; } = bools;
        public GizmoParameter[] Vectors { get; } = vectors;
        public GizmoParameter[] Targets { get; } = targets;
        public GizmoParameter[] GizmoParameters { get; } = [.. vectors, .. targets];
    }

    /// <summary>A float parameter: a dropdown of its discrete values, a slider over its known range, or a number field.</summary>
    private sealed class FloatControl
    {
        public FloatControl(string name, float value, FloatParameterRange? range)
        {
            Name = name;
            Range = range;
            Text = value.ToString("0.###", CultureInfo.InvariantCulture);

            if (range is not { } known)
            {
                return;
            }

            if (known.IsDiscrete)
            {
                var min = (int)known.Min;
                Options = [.. Enumerable.Range(min, (int)(known.Max - known.Min) + 1).Select(static option => option.ToString(CultureInfo.InvariantCulture))];
                Selected = Math.Clamp((int)value - min, 0, Options.Length - 1);
                return;
            }

            Slider = MathUtils.Saturate(MathUtils.Remap(value, known.Min, known.Max));
            UpdateText();
        }

        public string Name { get; }
        public FloatParameterRange? Range { get; }
        public string[] Options { get; } = [];
        public int Selected;
        public bool Open;
        public float Slider;

        /// <summary>The value shown beside the slider, or the text of the number field.</summary>
        public string Text;

        public float SliderValue
        {
            get
            {
                var range = Range!.Value;
                var value = float.Lerp(range.Min, range.Max, Slider);
                return range.IsWholeNumber ? MathF.Round(value) : value;
            }
        }

        public void UpdateText()
        {
            var format = Range!.Value.IsWholeNumber ? "0" : "0.##";
            Text = SliderValue.ToString(format, CultureInfo.InvariantCulture);
        }
    }

    /// <summary>An ID parameter as a dropdown of the IDs the graph compares it with, unset first.</summary>
    private sealed class IdControl(string name, string[] options, int selected)
    {
        public string Name { get; } = name;
        public string[] Options { get; } = options;
        public int Selected = selected;
        public bool Open;
    }

    private sealed class BoolControl(string name, bool value)
    {
        public string Name { get; } = name;
        public bool Value = value;
    }

    /// <summary>A vector or target parameter with its gizmo; vectors also get a number field per axis.</summary>
    private sealed class GizmoParameter(string name, bool isTarget, Vector3 value)
    {
        public string Name { get; } = name;
        public bool IsTarget { get; } = isTarget;
        public TransformGizmos.Gizmo Gizmo { get; } = new(name, allowRotation: isTarget);

        // UI thread
        public bool ShowGizmo;
        public string[] Fields { get; } = [FormatAxis(value.X), FormatAxis(value.Y), FormatAxis(value.Z)];

        // Render thread
        public bool IsWorldSpace;
        public bool Initialized;
        public bool ResetPending;

        /// <summary>The vector for the fields, written by the render thread after a gizmo drag or a reset.</summary>
        public volatile VectorValue? Published;
    }

    private sealed record VectorValue(Vector3 Value);

    /// <summary>A recent graph event, active when the last update sampled it.</summary>
    private readonly record struct GraphEventLine(string Name, string Kind, bool Active);

    // Loaded with the model on the render thread, before the choices are published
    private GraphSession[] GraphSessions = [];

    // Render thread state
    private GraphSession? PlayingGraph;
    private readonly TransformGizmos GraphGizmos = new();
    private GraphSession? ShownGizmoSession;
    private char[] GraphDebugText = [];

    // Events of the last update. Earlier events are kept for a moment longer, since most last a single update.
    private readonly List<(SampledEvent Event, long LastSeen)> RecentGraphEvents = [];
    private AnimationGraph? RecentGraphEventsGraph;
    private long RecentGraphEventsTime;
    private int PublishedGraphEventsHash;
    private bool GraphEventsStale;

    // Written on the UI thread, read by the render thread
    private long GizmoMouse;
    private volatile bool GizmoPointerOver;
    private volatile bool GizmoPressPending;
    private volatile bool GizmoDragging;

    // Published by the render thread
    private volatile bool GizmoHovered;
    private volatile GraphEventLine[] GraphEvents = [];

    // UI thread state
    private GraphSession? ShownGraph;
    private float GraphTimeScale = 1;
    private string GraphTimeScaleText = FormatTimeScale(1);
    private bool GraphPaused;
    private bool StepHeld;
    private long StepTime;
    private Action? StepGraphAction;

    /// <summary>Loads each of the model's graphs once, on the render thread while loading.</summary>
    private void LoadGraphSessions()
    {
        // Models list their default graph again under its own identifier, so each graph is offered once
        GraphSessions = [.. model.AnimGraph2References
            .Where(static reference => !string.IsNullOrEmpty(reference.GraphPath))
            .GroupBy(static reference => reference.GraphPath, StringComparer.OrdinalIgnoreCase)
            .Select(group => LoadGraphSession(
                group.Select(static reference => reference.Identifier).FirstOrDefault(static identifier => !string.IsNullOrEmpty(identifier)) ?? string.Empty,
                group.Key))
            .OfType<GraphSession>()];
    }

    private GraphSession? LoadGraphSession(string identifier, string path)
    {
        if (Node!.LoadAnimationGraph(path) is not { } graph)
        {
            Scene.RendererContext.Logger.LogWarning("Failed to load animation graph {Graph}", path);
            return null;
        }

        ApplyStartingParameters(graph);

        var displayName = string.IsNullOrEmpty(identifier) ? Path.GetFileNameWithoutExtension(path) : identifier;

        var floats = Sorted(graph.FloatParameters)
            .Select(name => new FloatControl(name, graph.FloatParameters[name], graph.GetFloatParameterRange(name) ?? GuessFloatParameterRange(name)))
            .ToArray();
        var ids = Sorted(graph.IdParameters)
            .Select(name => CreateIdControl(graph, name))
            .ToArray();
        var bools = Sorted(graph.BoolParameters)
            .Select(name => new BoolControl(name, graph.BoolParameters[name]))
            .ToArray();
        var vectors = Sorted(graph.VectorParameters)
            .Select(name => new GizmoParameter(name, isTarget: false, graph.VectorParameters[name].AsVector3()))
            .ToArray();
        var targets = Sorted(graph.TargetParameters)
            .Select(static name => new GizmoParameter(name, isTarget: true, Vector3.Zero))
            .ToArray();

        return new GraphSession(displayName, graph, floats, ids, bools, vectors, targets);
    }

    private static IOrderedEnumerable<string> Sorted<T>(Dictionary<string, T> parameters)
        => parameters.Keys.Order(StringComparer.OrdinalIgnoreCase);

    private static IdControl CreateIdControl(AnimationGraph graph, string name)
    {
        // An empty ID is unset, which is how every ID parameter starts
        string[] options = [UnsetIdText, .. graph.GetParameterIdOptions(name).Order(StringComparer.Ordinal)];
        var value = graph.IdParameters[name];
        var selected = value.Length == 0 ? 0 : Math.Max(0, Array.IndexOf(options, value));
        return new IdControl(name, options, selected);
    }

    // Gives unset ID parameters a starting value, since the game always sets them at runtime.
    // A picked graph then shows a standing character: an idle state or action, ground movement and a direction.
    private static void ApplyStartingParameters(AnimationGraph graph)
    {
        foreach (var paramName in graph.IdParameters.Keys.ToArray())
        {
            if (graph.IdParameters[paramName].Length == 0 && GuessStartingId(paramName, [.. graph.GetParameterIdOptions(paramName)]) is { } id)
            {
                graph.IdParameters[paramName] = id;
            }
        }
    }

    private static string? GuessStartingId(string paramName, string[] options)
    {
        // Only the parameter's own idle: "rope_climb_idle" is an action like any other
        var idle = Array.Find(options, option => option == "idle" || option == $"{paramName}_idle");
        if (idle != null)
        {
            return idle;
        }

        if (paramName.Contains("type", StringComparison.OrdinalIgnoreCase))
        {
            return Array.Find(options, static option => option.EndsWith("_ground", StringComparison.Ordinal))
                ?? Array.Find(options, static option => option == "default");
        }

        if (paramName.Contains("direction", StringComparison.OrdinalIgnoreCase))
        {
            return Array.Find(options, static option => option == "W");
        }

        return null;
    }

    // For parameters only read by code the graph does not describe, such as aim nodes
    private static FloatParameterRange? GuessFloatParameterRange(string paramName)
    {
        if (paramName.Contains("angle", StringComparison.OrdinalIgnoreCase))
        {
            return new FloatParameterRange(-180f, 180f, IsWholeNumber: false, IsDiscrete: false);
        }

        if (paramName.Contains("amount", StringComparison.OrdinalIgnoreCase))
        {
            return new FloatParameterRange(0f, 1f, IsWholeNumber: false, IsDiscrete: false);
        }

        return null;
    }

    private static string FormatAxis(float value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static string FormatTimeScale(float value) => value.ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>Shows the controls of a graph picked in the animation list, or the clip controls when it is null.</summary>
    private void ShowGraph(GraphSession? session)
    {
        // Clips and graphs have their own pause and speed controls, and neither inherits those of the other
        if (session != null || ShownGraph != null)
        {
            Autoplay = true;
            Speed = 1;
            GraphTimeScale = 1;
            GraphTimeScaleText = FormatTimeScale(1);
            GraphPaused = false;
        }

        ShownGraph = session;
        GraphEvents = [];
    }

    /// <summary>Plays a graph, or detaches the playing one when <paramref name="session"/> is null, on the render thread.</summary>
    private void PlayGraph(GraphSession? session)
    {
        var controller = Node!.AnimationController;
        Node.SetAnimationGraph(session?.Graph);

        if (session != null || PlayingGraph != null)
        {
            controller.IsPaused = false;
            controller.FrametimeMultiplier = 1f;
        }

        PlayingGraph = session;
        GizmoDragging = false;

        // The sidebar cleared its list when the graph was picked
        GraphEventsStale = true;
    }

    private void BuildGraph(Ui ui)
    {
        if (ShownGraph is not { } session)
        {
            return;
        }

        BuildGraphValues(ui, session);
        BuildGraphIds(ui, session);
        BuildGraphFlags(ui, session);
        BuildGizmoParameters(ui, "VECTORS", session.Vectors, session);
        BuildGizmoParameters(ui, "TARGETS", session.Targets, session);
        BuildGraphPlayback(ui);
        BuildGraphEvents(ui);
    }

    private void BuildGraphValues(Ui ui, GraphSession session)
    {
        if (session.Floats.Length == 0)
        {
            return;
        }

        using var section = Sidebar.Section(ui, "VALUES");

        for (var i = 0; i < session.Floats.Length; i++)
        {
            using var id = ui.PushId(i);
            var control = session.Floats[i];

            if (BuildFloatControl(ui, control, out var value))
            {
                var graph = session.Graph;
                var name = control.Name;
                var newValue = value;
                Post(() => graph.FloatParameters[name] = newValue);
            }
        }
    }

    /// <summary>Builds the editor a float parameter's range calls for; returns true with the new value when it changed.</summary>
    private static bool BuildFloatControl(Ui ui, FloatControl control, out float value)
    {
        value = 0;

        if (control.Range is not { } range)
        {
            Sidebar.Label(ui, control.Name);
            return NumberField(ui, ref control.Text, Size.Expand()) && ValueParsing.TryParseFloat(control.Text, out value);
        }

        if (range.IsDiscrete)
        {
            if (!Sidebar.Dropdown(ui, control.Name, control.Options, ref control.Selected, ref control.Open))
            {
                return false;
            }

            value = range.Min + control.Selected;
            return true;
        }

        if (!Sidebar.SliderContinuous(ui, control.Name, control.Text, ref control.Slider))
        {
            return false;
        }

        control.UpdateText();
        value = control.SliderValue;
        return true;
    }

    private void BuildGraphIds(Ui ui, GraphSession session)
    {
        if (session.Ids.Length == 0)
        {
            return;
        }

        using var section = Sidebar.Section(ui, "IDENTIFIERS");

        for (var i = 0; i < session.Ids.Length; i++)
        {
            using var id = ui.PushId(i);
            var control = session.Ids[i];

            if (Sidebar.Dropdown(ui, control.Name, control.Options, ref control.Selected, ref control.Open))
            {
                var graph = session.Graph;
                var name = control.Name;
                var value = control.Selected == 0 ? string.Empty : control.Options[control.Selected];
                Post(() => graph.IdParameters[name] = value);
            }
        }
    }

    private void BuildGraphFlags(Ui ui, GraphSession session)
    {
        if (session.Bools.Length == 0)
        {
            return;
        }

        using var section = Sidebar.Section(ui, "FLAGS");

        for (var i = 0; i < session.Bools.Length; i++)
        {
            using var id = ui.PushId(i);
            using var row = ui.Node().ExpandWidth().Gap(6).AlignContentY(0.5f).Enter();
            var control = session.Bools[i];

            if (Sidebar.Checkbox(ui, control.Name, ref control.Value))
            {
                var graph = session.Graph;
                var name = control.Name;
                var value = control.Value;
                Post(() => graph.BoolParameters[name] = value);
            }

            // A held value is already true, so a pulse could not change it
            if (!control.Value && RowButton(ui, "Signal"))
            {
                var graph = session.Graph;
                var name = control.Name;
                Post(() => graph.SignalBoolParameter(name));
            }
        }
    }

    private void BuildGizmoParameters(Ui ui, string title, GizmoParameter[] parameters, GraphSession session)
    {
        if (parameters.Length == 0)
        {
            return;
        }

        using var section = Sidebar.Section(ui, title);

        for (var i = 0; i < parameters.Length; i++)
        {
            using var id = ui.PushId(i);
            var parameter = parameters[i];

            if (parameter.Published is { } published)
            {
                parameter.Published = null;
                parameter.Fields[0] = FormatAxis(published.Value.X);
                parameter.Fields[1] = FormatAxis(published.Value.Y);
                parameter.Fields[2] = FormatAxis(published.Value.Z);
            }

            Sidebar.Label(ui, parameter.Name);

            using (ui.Node().ExpandWidth().Gap(6).AlignContentY(0.5f).Enter())
            {
                // Only look-at targets report a hint, so only they show a gizmo
                if (Sidebar.Checkbox(ui, "Gizmo", ref parameter.ShowGizmo))
                {
                    var gizmo = parameter.Gizmo;
                    var show = parameter.ShowGizmo;
                    Post(() => gizmo.Visible = show);
                }

                if (RowButton(ui, "Reset"))
                {
                    var graph = session.Graph;
                    var reset = parameter;
                    Post(() => ResetGizmoParameter(graph, reset));
                }
            }

            if (!parameter.IsTarget)
            {
                BuildVectorFields(ui, parameter, session);
            }
        }
    }

    private void BuildVectorFields(Ui ui, GizmoParameter parameter, GraphSession session)
    {
        using var row = ui.Node().ExpandWidth().Gap(4).Enter();
        var changed = false;

        for (var axis = 0; axis < 3; axis++)
        {
            using var id = ui.PushId(axis);
            changed |= NumberField(ui, ref parameter.Fields[axis], Size.Expand());
        }

        if (!changed
            || !ValueParsing.TryParseFloat(parameter.Fields[0], out var x)
            || !ValueParsing.TryParseFloat(parameter.Fields[1], out var y)
            || !ValueParsing.TryParseFloat(parameter.Fields[2], out var z))
        {
            return;
        }

        SetVectorFromFields(session.Graph, parameter, new Vector3(x, y, z));
    }

    private void SetVectorFromFields(AnimationGraph graph, GizmoParameter parameter, Vector3 vector)
    {
        Post(() =>
        {
            graph.VectorParameters[parameter.Name] = new Vector4(vector, 0f);
            parameter.Initialized = true;
        });
    }

    /// <summary>Puts a vector back ahead of its hint, or unsets a target, which leaves the IK off.</summary>
    private static void ResetGizmoParameter(AnimationGraph graph, GizmoParameter parameter)
    {
        if (parameter.IsTarget)
        {
            graph.TargetParameters[parameter.Name] = null;
            return;
        }

        parameter.ResetPending = true;
    }

    private void BuildGraphPlayback(Ui ui)
    {
        using var section = Sidebar.Section(ui, "SYSTEM");

        if (Sidebar.SliderContinuous(ui, "Time Scale", GraphTimeScaleText, ref GraphTimeScale))
        {
            GraphTimeScaleText = FormatTimeScale(GraphTimeScale);
            var timeScale = GraphTimeScale;
            Post(() => Node!.AnimationController.FrametimeMultiplier = timeScale);
        }

        using var row = ui.Node().ExpandWidth().Gap(4).AlignContentY(0.5f).Enter();
        var pauseIcon = GraphPaused ? "AudioPlay" : "AudioPause";

        if (ToolbarIcon(ui, pauseIcon))
        {
            GraphPaused = !GraphPaused;
            var paused = GraphPaused;
            Post(() => Node!.AnimationController.IsPaused = paused);
        }

        BuildStepButton(ui);
    }

    /// <summary>A button stepping the graph once on press, then repeatedly while held.</summary>
    private void BuildStepButton(Ui ui)
    {
        var button = ui.Node(26, 26).AlignContent(0.5f);
        var held = button.OnDrag(out _);

        if (held)
        {
            button.Background(Theme.HoverAccent, 4);
        }
        else if (button.OnHover())
        {
            button.Background(Theme.Border, 4);
        }

        using (button.Enter())
        {
            ui.Node(16, 16).Image(Sidebar.Icons.Get("NavigateForward", (int)ui.Px(16)), Theme.Contrast);
        }

        if (!held)
        {
            StepHeld = false;
            return;
        }

        var now = Stopwatch.GetTimestamp();

        if (!StepHeld)
        {
            StepHeld = true;
            StepTime = now;
            StepGraph();
            return;
        }

        var elapsed = Stopwatch.GetElapsedTime(StepTime, now).TotalMilliseconds;

        if (elapsed >= StepRepeatDelay)
        {
            // Back-date the next repeat so it lands one interval after this one
            StepTime = now - (long)((StepRepeatDelay - StepRepeatInterval) * Stopwatch.Frequency / 1000);
            StepGraph();
        }
    }

    private void StepGraph()
    {
        GraphPaused = true;
        StepGraphAction ??= StepGraphNow;
        Post(StepGraphAction);
    }

    private void StepGraphNow()
    {
        var controller = Node!.AnimationController;
        controller.IsPaused = true;
        controller.StepGraph(GraphTickTime);
    }

    private void BuildGraphEvents(Ui ui)
    {
        using var section = Sidebar.Section(ui, "EVENTS");
        var events = GraphEvents;

        if (events.Length == 0)
        {
            ui.Text("No events").TextColor(Theme.ContrastSoft);
            return;
        }

        using var list = ui.Node().ExpandWidth().Height(GraphEventLines * 18).FlowDir(Axis.Y).ScrollY().Clip().Enter();

        for (var i = 0; i < events.Length; i++)
        {
            using var id = ui.PushId(i);
            using var line = ui.Node().ExpandWidth().Height(18).Gap(6).AlignContentY(0.5f).Enter();
            var graphEvent = events[i];
            var color = graphEvent.Active ? Theme.Contrast : Theme.ContrastSoft;

            ui.Text(graphEvent.Name).ExpandWidth().TextColor(color);
            ui.SetFont(Sidebar.SmallFont);
            ui.Text(graphEvent.Kind).TextColor(Theme.ContrastSoft);
            ui.SetFont(Sidebar.BodyFont);
        }
    }

    private static bool RowButton(Ui ui, string text)
    {
        var button = ui.Node().Width(64).Height(Sidebar.ControlHeight).AlignContent(0.5f).Background(Theme.AppSoft, 4);
        button.Border(button.OnHover() ? Theme.ContrastSoft : Theme.Border, 1, 4);
        var clicked = button.OnClick();

        using var scope = button.Enter();
        ui.SetFont(Sidebar.BodyFont);
        ui.Text(text).TextColor(Theme.Contrast);
        return clicked;
    }

    private static bool NumberField(Ui ui, ref string text, Size width)
    {
        ui.SetFont(Sidebar.BodyFont);
        var field = ui.Node().Width(width).Height(Sidebar.ControlHeight).PaddingX(6).AlignContentY(0.5f).Clip().Background(Theme.AppSoft, 4).Border(Theme.Border, 1, 4);
        return ui.TextField(field, ref text, string.Empty, Theme.Contrast, Theme.ContrastSoft, Theme.Accent, out _);
    }

    // The graph only records update details while a node is selected
    protected override void UpdateScene(float frameTime)
    {
        if (PlayingGraph is not { } session)
        {
            return;
        }

        var selected = !Selection.IsEmpty;

        if (session.Graph.RecordUpdateDetails != selected)
        {
            session.Graph.RecordUpdateDetails = selected;
        }
    }

    protected override void AddOverlayText(Camera camera)
    {
        if (PlayingGraph is not { } session || Selection.IsEmpty)
        {
            return;
        }

        TextRenderer.AddTextRelative(new TextRenderer.TextRenderRequest
        {
            X = 0.005f,
            Y = 0.03f,
            Scale = 14f,
            Text = FormatGraphDebugText(session.Graph),
        }, camera);
    }

    /// <summary>The graph's last update: inclusive times of it and the graphs it references, and the clips it sampled.</summary>
    private ReadOnlyMemory<char> FormatGraphDebugText(AnimationGraph graph)
    {
        if (GraphDebugText.Length < GraphDebugTextCapacity)
        {
            GraphDebugText = new char[GraphDebugTextCapacity];
        }

        var text = GraphDebugText.AsSpan();
        var length = 0;

        text.TryWrite($"AnimGraph2\n", out var written);
        length += written;

        // Indented by depth
        foreach (var timing in graph.GraphTimings)
        {
            var indent = Spaces.AsSpan(0, Math.Min(timing.Depth * 2, Spaces.Length));
            text[length..].TryWrite(CultureInfo.InvariantCulture, $"{indent}{timing.GraphName,-48} {timing.Duration.TotalMicroseconds,8:0.0} us\n", out written);
            length += written;
        }

        text[length..].TryWrite($"\n", out written);
        length += written;

        foreach (var clip in graph.SampledClips)
        {
            text[length..].TryWrite(CultureInfo.InvariantCulture, $"{clip.Name,-80} {clip.Time,6:0.00} / {clip.Duration:0.00}\n", out written);
            length += written;
        }

        return GraphDebugText.AsMemory(0, length);
    }

    /// <summary>Publishes the recent events of the playing graph when an event starts, ends or lingers out.</summary>
    private void PublishGraphEvents()
    {
        if (PlayingGraph is not { } session)
        {
            return;
        }

        UpdateRecentGraphEvents(session.Graph);

        var hash = new HashCode();

        foreach (var (sampled, lastSeen) in RecentGraphEvents)
        {
            hash.Add(sampled.IsGraphEvent);
            hash.Add(sampled.GraphEventType);
            hash.Add(sampled.ID);
            hash.Add(sampled.AnimEvent);
            hash.Add(lastSeen == RecentGraphEventsTime);
        }

        var newHash = hash.ToHashCode();

        if (newHash == PublishedGraphEventsHash && !GraphEventsStale)
        {
            return;
        }

        PublishedGraphEventsHash = newHash;
        GraphEventsStale = false;

        var lines = new GraphEventLine[RecentGraphEvents.Count];

        for (var i = 0; i < lines.Length; i++)
        {
            var (sampled, lastSeen) = RecentGraphEvents[i];
            var name = sampled.AnimEvent switch
            {
                SoundEvent sound => sound.Name,
                ParticleEvent particle => particle.ParticleSystem,
                LegacyEvent legacy => legacy.AnimEventClassName,
                _ => sampled.ID.Name,
            };

            // CNmSoundEvent reads as Sound
            var kind = sampled.AnimEvent is { } animEvent
                ? animEvent.ClassName.Replace("CNm", string.Empty, StringComparison.Ordinal).Replace("Event", string.Empty, StringComparison.Ordinal)
                : sampled.GraphEventType.ToString();

            lines[i] = new GraphEventLine(name, kind, lastSeen == RecentGraphEventsTime);
        }

        GraphEvents = lines;
        Thread.WakeUi();
    }

    private void UpdateRecentGraphEvents(AnimationGraph graph)
    {
        if (RecentGraphEventsGraph != graph)
        {
            RecentGraphEventsGraph = graph;
            RecentGraphEvents.Clear();
        }

        var now = Stopwatch.GetTimestamp();
        RecentGraphEventsTime = now;

        var events = graph.SampledEvents;

        for (var i = 0; i < events.Count; i++)
        {
            var sampled = events[i];
            var index = RecentGraphEvents.Count - 1;

            // The same event from the same source is one line, however many branches sampled it
            while (index >= 0 && !IsSameGraphEvent(RecentGraphEvents[index].Event, sampled))
            {
                index--;
            }

            if (index < 0)
            {
                RecentGraphEvents.Add((sampled, now));
            }
            else if (RecentGraphEvents[index].LastSeen != now || sampled.IsFromActiveBranch)
            {
                RecentGraphEvents[index] = (sampled, now);
            }
        }

        for (var i = RecentGraphEvents.Count - 1; i >= 0; i--)
        {
            if (Stopwatch.GetElapsedTime(RecentGraphEvents[i].LastSeen, now).TotalSeconds > GraphEventLingerSeconds)
            {
                RecentGraphEvents.RemoveAt(i);
            }
        }
    }

    private static bool IsSameGraphEvent(in SampledEvent a, in SampledEvent b)
        => a.IsGraphEvent == b.IsGraphEvent
        && a.GraphEventType == b.GraphEventType
        && a.ID == b.ID
        && a.AnimEvent == b.AnimEvent;

    protected override bool HandlePointer(Vector2 position, bool hovered, bool pressed, bool down)
    {
        Interlocked.Exchange(ref GizmoMouse, ((long)(int)position.X << 32) | (uint)(int)position.Y);
        GizmoPointerOver = hovered;

        if (GizmoDragging && !down)
        {
            GizmoDragging = false;
        }

        if (!pressed || !GizmoHovered)
        {
            return false;
        }

        GizmoPressPending = true;
        GizmoDragging = true;
        return true;
    }

    protected override void UpdateOverlayShapes(ToolRenderContext context)
    {
        if (PlayingGraph is not { GizmoParameters.Length: > 0 } session || Node == null)
        {
            GizmoHovered = false;
            return;
        }

        var gizmos = GraphGizmos;

        if (ShownGizmoSession != session)
        {
            ShownGizmoSession = session;
            gizmos.EndDrag();
            gizmos.Gizmos.Clear();

            foreach (var parameter in session.GizmoParameters)
            {
                gizmos.Gizmos.Add(parameter.Gizmo);
            }
        }

        var nodeTransform = Node.Transform;

        if (!Matrix4x4.Invert(nodeTransform, out var nodeInverse))
        {
            return;
        }

        var anyVisible = false;

        foreach (var parameter in session.GizmoParameters)
        {
            if (parameter.Gizmo != gizmos.ActiveGizmo)
            {
                ReadGizmoFromParameter(session.Graph, parameter, nodeTransform);
            }

            anyVisible |= parameter.Gizmo.Visible;
        }

        if (!anyVisible)
        {
            gizmos.EndDrag();
            GizmoHovered = false;
            return;
        }

        var camera = Renderer.Camera;

        var packedMouse = Interlocked.Read(ref GizmoMouse);
        var mouse = new Vector2((int)(packedMouse >> 32), (int)(packedMouse & 0xFFFFFFFF));

        if (GizmoPressPending)
        {
            GizmoPressPending = false;
            gizmos.BeginDrag(camera, mouse);
        }

        if (GizmoDragging && gizmos.ActiveGizmo is { } activeGizmo)
        {
            gizmos.Drag(camera, mouse);
            WriteParameterFromGizmo(session.Graph, FindGizmoParameter(session, activeGizmo), nodeInverse);
        }
        else
        {
            if (gizmos.ActiveGizmo is { } releasedGizmo)
            {
                gizmos.EndDrag();
                PublishVector(session.Graph, FindGizmoParameter(session, releasedGizmo));
            }

            var hoverMouse = mouse;

            if (!GizmoPointerOver)
            {
                hoverMouse = new Vector2(float.MinValue);
            }

            gizmos.UpdateHover(camera, hoverMouse);
        }

        GizmoHovered = gizmos.HoveredGizmo != null;
        gizmos.Draw(context, camera);
    }

    private static GizmoParameter FindGizmoParameter(GraphSession session, TransformGizmos.Gizmo gizmo)
    {
        foreach (var parameter in session.GizmoParameters)
        {
            if (parameter.Gizmo == gizmo)
            {
                return parameter;
            }
        }

        throw new UnreachableException();
    }

    private void ReadGizmoFromParameter(AnimationGraph graph, GizmoParameter parameter, Matrix4x4 nodeTransform)
    {
        var gizmo = parameter.Gizmo;
        var hasHint = graph.ParameterHints.TryGetValue(parameter.Name, out var hint);
        parameter.IsWorldSpace = hasHint && hint.IsWorldSpace;

        FrameBone parameterValue;

        if (parameter.IsTarget)
        {
            if (graph.TargetParameters.GetValueOrDefault(parameter.Name) is { } target)
            {
                parameterValue = target;
            }
            else if (hasHint)
            {
                parameterValue = hint.Transform;
            }
            else
            {
                gizmo.HasValue = false;
                return;
            }
        }
        else
        {
            if (!hasHint)
            {
                gizmo.HasValue = false;
                return;
            }

            // Look-at targets start ahead of the head rather than at the origin
            if (parameter.ResetPending || !parameter.Initialized)
            {
                parameter.ResetPending = false;
                parameter.Initialized = true;
                graph.VectorParameters[parameter.Name] = new Vector4(hint.Transform.Position, 0f);
                PublishVector(graph, parameter);
            }

            var vector = graph.VectorParameters[parameter.Name];
            parameterValue = new FrameBone(vector.AsVector3(), 1f, Quaternion.Identity);
        }

        var characterValue = parameterValue;

        if (parameter.IsWorldSpace)
        {
            characterValue = parameterValue * graph.WorldTransform.Inverse();
        }

        if (!Matrix4x4.Decompose(characterValue.ToMatrix() * nodeTransform, out _, out var rotation, out var position))
        {
            gizmo.HasValue = false;
            return;
        }

        gizmo.Position = position;
        gizmo.Rotation = rotation;
        gizmo.HasValue = true;
    }

    private static void WriteParameterFromGizmo(AnimationGraph graph, GizmoParameter parameter, Matrix4x4 nodeInverse)
    {
        var gizmo = parameter.Gizmo;
        var scene = Matrix4x4.CreateFromQuaternion(gizmo.Rotation) * Matrix4x4.CreateTranslation(gizmo.Position);

        if (!Matrix4x4.Decompose(scene * nodeInverse, out _, out var rotation, out var position))
        {
            return;
        }

        var parameterValue = new FrameBone(position, 1f, rotation);

        if (parameter.IsWorldSpace)
        {
            parameterValue *= graph.WorldTransform;
        }

        if (parameter.IsTarget)
        {
            graph.TargetParameters[parameter.Name] = parameterValue;
        }
        else
        {
            graph.VectorParameters[parameter.Name] = new Vector4(parameterValue.Position, 0f);
        }
    }

    private void PublishVector(AnimationGraph graph, GizmoParameter parameter)
    {
        if (parameter.IsTarget)
        {
            return;
        }

        parameter.Published = new VectorValue(graph.VectorParameters[parameter.Name].AsVector3());
        Thread.WakeUi();
    }
}
