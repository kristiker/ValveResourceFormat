using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Diagnostics;
using System.Globalization;
using OpenTK.Graphics.OpenGL;
using ValvePak;
using ValveResourceFormat;
using ValveResourceFormat.CompiledShader;
using ValveResourceFormat.IO;
using ValveResourceFormat.Renderer;
using ValveResourceFormat.Renderer.Editor;
using ValveResourceFormat.Renderer.Editor.Collision;
using ValveResourceFormat.Renderer.Editor.Entities;
using ValveResourceFormat.Renderer.Editor.Picking;
using ValveResourceFormat.Renderer.Editor.Selection;
using ValveResourceFormat.Renderer.Editor.ToolRender;
using ValveResourceFormat.Renderer.Input;
using ValveResourceFormat.Renderer.Materials;
using ValveResourceFormat.Renderer.SceneNodes;
using ValveResourceFormat.ResourceTypes;
using ValveResourceFormat.Utils;

namespace FastUi;

/// <summary>
/// A 3D view of a resource drawn by the VRF renderer, with its own renderer context and file loader so dependencies
/// load from the package and its game. It renders continuously while shown. Dragging with the left button looks
/// around, WASD moves, Q and E move down and up, Shift speeds up, and the wheel changes the move speed.
/// </summary>
internal abstract partial class SceneView : RenderView
{

    protected readonly Package? Package;
    protected readonly string PackagePath;

    // UI thread input, handed to the render thread in Snapshot
    private TrackedKeys Keys;
    private Vector2 MouseDelta;
    private float Wheel;
    private bool Looking;
    private Vector2 LastMouse;

    // Where a button went down, to tell a click from a drag that looks around
    private Vector2 PressMouse;
    private bool Dragged;

    private CrosshairRenderer? Crosshair;

    /// <summary>Draws object ids for clicks, created on the render thread when the scene loads.</summary>
    private volatile ScenePicker? Picker;

    // Escape or leaving the view hands the cursor back until the view is clicked
    private bool MouseReleased;
    private bool CursorCaptured;
    private uint LastInputFrame;

    /// <summary>Frame number when a view last held the captured cursor.</summary>
    private static uint CapturedFrame;

    /// <summary>Whether a view held the captured cursor last frame, so app shortcuts leave its keys alone.</summary>
    public static bool HasCapturedKeys(Ui ui) => CapturedFrame != 0 && CapturedFrame + 1 >= ui.FrameNumber;

    /// <summary>Whether walking or mouse look aims with the mouse, published by the render thread.</summary>
    private volatile bool WantsMouseLook;

    private volatile bool WalkingFlag;

    /// <summary>Whether the player is walked rather than the camera flown, published by the render thread.</summary>
    protected bool Walking => WalkingFlag;

    // Render thread copies
    private TrackedKeys RenderKeys;
    private Vector2 RenderMouseDelta;
    private float RenderWheel;

    // Sidebar and toolbar state on the UI thread
    private bool Wireframe;
    private bool LightBackground;
    private bool SolidBackground;
    private bool ShowGrid = true;
    private int RenderModeIndex;
    private bool RenderModesOpen;

    // Render modes the scene supports, published by the render thread once loaded
    private volatile RenderModeList? AvailableRenderModes;

    private sealed record RenderModeList(string[] Names, bool[] Headers);

    private readonly ConcurrentQueue<Action> Pending = new();
    /// <summary>Nodes outlined in the view, as the render bounds checkbox of particles selects.</summary>
    protected SelectionSet Selection { get; } = new();

    /// <summary>Camera and player input, created on the render thread when the scene loads.</summary>
    protected UserInput PlayerInput => Input!;
    private readonly ToolsVisibility Tools = new();
    private readonly ToolGeometry OverlayShapes = new();
    private readonly ToolRenderContext OverlayContext;
    private HammerEntityVisuals? EntityVisuals;
    private SelectionVisuals? SelectionVisuals;
    private ToolsPass? ToolsPass;

    private GameFileLoader? FileLoader;
    private RendererContext? Context;
    private GraphicsContext? Graphics;
    private Framebuffer? SceneFramebuffer;
    protected TextRenderer? Text { get; private set; }
    private UserInput? Input;
    private long LastFrame;
    private bool WasPaused;

    protected SceneView(RenderThread thread, Package? package, string packagePath) : base(thread)
    {
        Package = package;
        PackagePath = packagePath;
        OverlayContext = new ToolRenderContext(OverlayShapes);

        // The light theme starts views on a light background, as in Source 2 Viewer
        LightBackground = Theme.IsLight;

        if (LightBackground)
        {
            Post(() => Renderer.BaseBackground!.SetLightBackground(true));
        }
    }

    protected Renderer Renderer { get; private set; } = null!;

    protected Scene Scene => Renderer.Scene;

    /// <summary>Text drawn in the scene, such as bone names.</summary>
    protected TextRenderer TextRenderer => Text!;

    protected override bool Continuous => true;

    /// <summary>Adds the resource's nodes to <see cref="Scene"/>, on the render thread.</summary>
    protected abstract void LoadScene(GameFileLoader fileLoader);

    /// <summary>
    /// Adds collision to the scene and the physics world. Collision is drawn only when <paramref name="show"/> is set,
    /// as for files that have nothing else to show.
    /// </summary>
    /// <param name="isMapPhysics">Whether the physics is a map's, which has floors of its own instead of a ground plane.</param>
    protected void AddPhysics(PhysAggregateData physics, bool show, bool isMapPhysics = false)
    {
        if (physics.Parts.Length > 0)
        {
            Renderer.EntitySystem.PhysicsWorld.Add(Scene, new Rubikon(physics), Matrix4x4.Identity);
            Renderer.EntitySystem.PhysicsWorld.GroundPlane = isMapPhysics ? null : 0f;
        }

        var collision = PhysSceneNode.Create(Scene, physics, null);

        foreach (var node in collision)
        {
            Scene.Add(node, false);
        }

        Tools.OpaqueCollision = true;

        if (show)
        {
            Tools.ShownCollision = collision.SelectMany(static node => node.CollisionLabels).ToFrozenSet(StringComparer.OrdinalIgnoreCase);
        }

        Tools.ApplyCollisionVisibility(collision);
    }

    /// <summary>Moves the camera to a transform with a short transition, on the render thread.</summary>
    protected void SetCamera(Matrix4x4 transform)
    {
        Input!.SaveCameraForTransition();
        Input.Camera.SetFromTransformMatrix(transform);
    }

    // Sidebar footer, written by the render thread when the wheel changes the speed or orbit distance
    private volatile string? MoveSpeedText;

    protected override string? GetSidebarFooter() => MoveSpeedText;

    private void UpdateMoveSpeedText(UserInput input)
    {
        MoveSpeedText = input.OrbitMode
            ? string.Create(CultureInfo.InvariantCulture, $"Orbit distance: {input.OrbitDistance:0.0} (scroll to change)")
            : FormatMoveSpeed(input.MoveSpeed);
        Thread.WakeUi();
    }

    private static string FormatMoveSpeed(float speed) => string.Create(CultureInfo.InvariantCulture, $"Move speed: {speed:0} u/s (scroll to change)");

    /// <summary>Advances state the renderer does not update itself, on the render thread before the scene updates.</summary>
    protected virtual void UpdateScene(float frameTime)
    {
    }

    /// <summary>
    /// Publishes per frame state to the sidebar, on the render thread after each frame, waking the UI with
    /// <see cref="RenderThread.WakeUi"/> when it changed, as new frames alone do not build the UI.
    /// </summary>
    protected virtual void OnFrameRendered()
    {
    }

    /// <summary>Places the camera once the scene is loaded; frames all nodes from <see cref="FramingDirection"/> unless overridden.</summary>
    protected virtual void PlaceCamera(Camera camera)
    {
        var bounds = Scene.GetNodeBounds();
        var forward = Vector3.Normalize(FramingDirection);
        var distance = camera.GetFramingDistance(bounds.Size * 1.25f, forward);
        camera.SetLocation(bounds.Center - (forward * distance));
        camera.LookAt(bounds.Center);
    }

    /// <summary>Direction the default camera looks at the scene from.</summary>
    protected virtual Vector3 FramingDirection => new(-1f, 0f, -1f);

    /// <summary>Whether the view shows the grid and wireframe controls, which a flat material preview does not need.</summary>
    protected virtual bool ShowsSceneControls => true;

    /// <summary>Whether the scene is lit by the default cubemap and sun, which only views of a single asset are.</summary>
    protected virtual bool UsesDefaultLighting => true;

    protected override bool HasToolbar => true;

    /// <summary>Height of the toolbar's buttons and dropdown, in logical pixels.</summary>
    private const float ToolbarHeight = 28;

    protected override void BuildToolbar(Ui ui)
    {
        // The view's own buttons sit centered over the viewport, whatever is at the sides
        using (ui.Node().Absolute(left: 0, top: 0, right: 0).Height(28).Gap(6).AlignContent(0.5f).Enter())
        {
            BuildToolbarActions(ui);
        }

        if (HasToolsToggle && ToolbarToggle(ui, "Show Tools", ref ShowTools))
        {
            ApplyShowTools();
        }

        ui.Node().ExpandWidth();

        if (AvailableRenderModes is not { } modes)
        {
            return;
        }

        if (Sidebar.DropdownField(ui, modes.Names, modes.Headers, ref RenderModeIndex, ref RenderModesOpen, 160, ToolbarHeight))
        {
            Post(modes.Names[RenderModeIndex], SetRenderMode);
        }
    }

    /// <summary>Called on the render thread when walking starts or stops.</summary>
    protected virtual void OnWalkModeChanged(bool walk)
    {
    }

    /// <summary>Adds the view's own buttons in the middle of the toolbar.</summary>
    protected virtual void BuildToolbarActions(Ui ui)
    {
    }

    /// <summary>A toolbar button with a label that stays highlighted while on; returns whether it was toggled.</summary>
    private static bool ToolbarToggle(Ui ui, string label, ref bool value)
    {
        var button = ui.Node().Height(ToolbarHeight).PaddingX(12).AlignContent(0.5f);
        var clicked = button.OnClick();

        if (clicked)
        {
            value = !value;
        }

        if (value)
        {
            button.Background(Theme.Accent, 4);
        }
        else if (button.OnHover())
        {
            button.Background(Theme.Border, 4);
        }
        else
        {
            button.Background(Rgba.WithAlpha(Theme.AppMiddle, 0.85f), 4);
        }

        using var scope = button.Enter();
        ui.Text(label).TextColor(Theme.Contrast);
        return clicked;
    }

    /// <summary>A toolbar button showing an icon; returns whether it was clicked.</summary>
    protected static bool ToolbarIcon(Ui ui, string icon, bool active = false)
    {
        var button = ui.Node(ToolbarHeight, ToolbarHeight).AlignContent(0.5f);

        // Buttons float over the scene, so each keeps a background to stay readable
        if (active)
        {
            button.Background(Theme.HoverAccent, 4);
        }
        else if (button.OnHover())
        {
            button.Background(Theme.Border, 4);
        }
        else
        {
            button.Background(Rgba.WithAlpha(Theme.AppMiddle, 0.85f), 4);
        }

        var clicked = button.OnClick();

        using var scope = button.Enter();
        ui.Node(16, 16).Image(Sidebar.Icons.Get(icon, (int)ui.Px(16)), Theme.Contrast);
        return clicked;
    }

    /// <summary>Adds the sections of the view's own controls above the render and display ones.</summary>
    protected virtual void BuildSceneSidebar(Ui ui)
    {
    }

    /// <summary>Adds the view's layer trees, under the render section.</summary>
    protected virtual void BuildLayerSections(Ui ui)
    {
    }

    /// <summary>Adds sections between the visibility trees and the debug section.</summary>
    protected virtual void BuildSceneSidebarMiddle(Ui ui)
    {
    }

    /// <summary>Whether the sidebar has the render section with Show Wireframe, which particle views leave out as Source 2 Viewer does.</summary>
    protected virtual bool HasWireframeControl => ShowsSceneControls;

    /// <summary>Adds the view's own checkboxes at the end of the display section.</summary>
    protected virtual void BuildDisplayExtra(Ui ui)
    {
    }

    /// <summary>Whether the sidebar has the background and grid section, which map views leave out as Source 2 Viewer does.</summary>
    protected virtual bool HasDisplayControls => true;

    /// <summary>
    /// Whether the collision and Auto Vis Groups trees are a map's: under the render section and with Opaque Collision,
    /// rather than above it after the view's own sections.
    /// </summary>
    protected virtual bool HasMapTools => false;

    /// <summary>Whether Show Tools is a toolbar toggle rather than a debug checkbox.</summary>
    protected virtual bool HasToolsToggle => false;

    private void ApplyShowTools()
    {
        var show = ShowTools;
        Post(() =>
        {
            Tools.ShowTools = show;
            ReapplyLayers();
        });
    }

    /// <summary>Adds sections below all the others.</summary>
    protected virtual void BuildSceneSidebarEnd(Ui ui)
    {
    }

    protected sealed override void BuildSidebar(Ui ui)
    {
#if DEBUG
        // At the top, as in Source 2 Viewer
        BuildShaderReload(ui);
#endif
        BuildSceneSidebar(ui);

        if (!HasMapTools && DebugInfo is { } ownDebug)
        {
            BuildToolsVisibility(ui, ownDebug);
        }

        if (HasWireframeControl)
        {
            using (Sidebar.Section(ui, "Render"))
            {
                if (Sidebar.Checkbox(ui, "Show Wireframe", ref Wireframe))
                {
                    Post(Wireframe, wireframe => Renderer.IsWireframe = wireframe);
                }
            }
        }

        BuildLayerSections(ui);

        if (HasMapTools && DebugInfo is { } debug)
        {
            BuildToolsVisibility(ui, debug);
        }

        if (HasDisplayControls)
        {
            BuildDisplay(ui);
        }

        BuildSceneSidebarMiddle(ui);

        if (ShowsSceneControls)
        {
            BuildDebug(ui);
        }

        BuildSceneSidebarEnd(ui);
    }

    private void BuildDisplay(Ui ui)
    {
        using (Sidebar.Section(ui, "Display"))
        {
            if (Sidebar.Checkbox(ui, "Light Background", ref LightBackground))
            {
                Post(LightBackground, light => Renderer.BaseBackground!.SetLightBackground(light));
            }

            if (Sidebar.Checkbox(ui, "Solid Background", ref SolidBackground))
            {
                Post(SolidBackground, solid => Renderer.BaseBackground!.SetSolidBackground(solid));
            }

            if (ShowsSceneControls && Sidebar.Checkbox(ui, "Show Grid", ref ShowGrid))
            {
                Post(ShowGrid, grid => ToolsPass!.ShowGrid = grid);
            }

            BuildDisplayExtra(ui);
        }
    }

    /// <summary>H or Delete hides the selection or shows it again, U shows all it hid, Escape clears it, Tab cycles performance displays.</summary>
    private void HandleSceneKeys(InputState input)
    {
        var keys = input.Keys;

        if (keys.Contains(UiKey.U) || keys.Contains(UiKey.Delete))
        {
            Post(keys.Contains(UiKey.Delete), delete => ToggleHidden(unhideAll: !delete || Selection.IsEmpty));
        }
        else if (keys.Contains(UiKey.H))
        {
            Post(() => ToggleHidden(unhideAll: false));
        }
        else if (keys.Contains(UiKey.Escape) && !Walking)
        {
            Post(Selection.Clear);
        }

        // Taken so it does not also move the keyboard focus, while Shift+Tab leaves the view for the sidebar
        if (!input.Ctrl && !input.Shift && input.Take(UiKey.Tab))
        {
            PerfDisplayIndex = (PerfDisplayIndex + 1) % PerfDisplayNames.Length;
            ShownPerf = (PerfDisplay)PerfDisplayIndex;
            Invalidate();
        }
    }

    /// <summary>Nodes hidden with H or Delete, which can no longer be picked to show them again. Render thread only.</summary>
    private readonly HashSet<SceneNode> HiddenByKey = [];

    private void ToggleHidden(bool unhideAll)
    {
        if (unhideAll)
        {
            foreach (var hidden in HiddenByKey)
            {
                hidden.Visible = true;
            }

            HiddenByKey.Clear();
            return;
        }

        foreach (var selected in Selection.Nodes)
        {
            selected.Visible = !selected.Visible;

            if (selected.Visible)
            {
                HiddenByKey.Remove(selected);
            }
            else
            {
                HiddenByKey.Add(selected);
            }
        }
    }

    /// <summary>Runs <paramref name="action"/> on the render thread before its next frame, for changes from the sidebar.</summary>
    protected void Post(Action action)
    {
        Pending.Enqueue(action);
        Invalidate();
    }

    /// <summary>Runs <paramref name="action"/> with <paramref name="value"/> on the render thread before its next frame.</summary>
    /// <remarks>
    /// Builders pass values here instead of capturing locals: a lambda that captures a local allocates its closure
    /// at the start of the method, on every frame, even when it never runs.
    /// </remarks>
    protected void Post<T>(T value, Action<T> action) => Post(() => action(value));

    /// <inheritdoc cref="Post{T}(T, Action{T})"/>
    protected void Post<T1, T2>(T1 first, T2 second, Action<T1, T2> action) => Post(() => action(first, second));

    /// <inheritdoc cref="Post{T}(T, Action{T})"/>
    protected void Post<T1, T2, T3>(T1 first, T2 second, T3 third, Action<T1, T2, T3> action) => Post(() => action(first, second, third));

    private void SetRenderMode(string name)
    {
        CubemapsMode = name == "Cubemaps";
        ApplyCubemapColors();
        Renderer.Settings.RenderMode = RenderModes.GetShaderId(name);
        Picker!.Texture.SetRenderMode(name);
        Renderer.Postprocess.Enabled = Renderer.Settings.RenderMode == 0;
        Renderer.Settings.EnableCompaction = name != "Meshlets";
    }

    /// <summary>The render modes some node of the scene supports, under the headers that have any.</summary>
    private RenderModeList CollectRenderModes()
    {
        var supported = new HashSet<string>();

        foreach (var node in Scene.AllNodes)
        {
            supported.UnionWith(node.GetSupportedRenderModes());
        }

        var modes = new List<RenderModes.RenderMode>();
        var all = RenderModes.Items;

        for (var i = 0; i < all.Count; i++)
        {
            var mode = all[i];

            if (i > 0)
            {
                if (mode.IsHeader)
                {
                    if (modes[^1].IsHeader)
                    {
                        modes.RemoveAt(modes.Count - 1);
                    }
                }
                else if (!supported.Contains(mode.Name))
                {
                    continue;
                }
            }

            modes.Add(mode);
        }

        if (modes.Count > 1 && modes[^1].IsHeader)
        {
            modes.RemoveAt(modes.Count - 1);
        }

        return new RenderModeList([.. modes.Select(static mode => mode.Name)], [.. modes.Select(static mode => mode.IsHeader)]);
    }

    protected override void HandleInput(Ui ui, Node node)
    {
        MarkSoundShown(ui);

        var input = ui.Input;
        var mouse = new Vector2(input.MouseX, input.MouseY);
        var viewMouse = mouse - new Vector2(node.Rect.X, node.Rect.Y);
        var pressTaken = !Walking && HandlePointer(viewMouse, node.OnHover() && !Looking, node.OnPress(), input.MouseDown);

        // Either button looks around, and the right one also pans an orbit
        var rightPress = node.OnRightClick();

        if ((node.OnPress() && !pressTaken) || rightPress)
        {
            Looking = true;
            Dragged = false;
            LastMouse = mouse;
            PressMouse = mouse;
            MouseReleased = false;
        }

        // Losing the window or being hidden hands the cursor back until the view is clicked
        if (!ui.WindowFocused || (CursorCaptured && LastInputFrame + 1 != ui.FrameNumber))
        {
            MouseReleased = true;
        }

        LastInputFrame = ui.FrameNumber;

        if (Looking && (input.CapturedDelta != Vector2.Zero || Vector2.DistanceSquared(mouse, PressMouse) >= 9))
        {
            Dragged = true;
        }

        if (Looking && !input.MouseDown && !input.RightDown)
        {
            Looking = false;

            // A click rather than a drag selects what is under the cursor
            if (!Walking && !Dragged)
            {
                RequestPick(node, PressMouse, PickIntent.Select, input);
            }
        }

        if (!Walking && node.OnDoubleClick())
        {
            var intent = input.IsHeld(UiKey.Ctrl) ? PickIntent.Open : PickIntent.Details;
            RequestPick(node, mouse, intent, input);
        }

        if (Walking && !ui.TextFocused && input.IsHeld(UiKey.Escape))
        {
            MouseReleased = true;
        }

        // Taking the cursor needs it over the view, but keeping it does not, so a fast look keeps it
        var capture = WantsMouseLook && !MouseReleased && (CursorCaptured || node.OnHover());

        // A mouse drag looks with a hidden cursor; touch stays absolute
        if (Looking && Dragged && !input.Touch)
        {
            capture = true;
        }

        // The cursor keeps its position into a drag capture, but may have jumped since walking took it last
        if (capture && !CursorCaptured && !Looking)
        {
            LastMouse = mouse;
        }

        CursorCaptured = capture;

        if (capture)
        {
            ui.CaptureCursor();
            CapturedFrame = ui.FrameNumber;
        }

        var keys = TrackedKeys.None;

        if (Looking || capture)
        {
            // A captured cursor stays put, and its motion arrives as a delta
            MouseDelta += input.CapturedDelta + mouse - LastMouse;
            LastMouse = mouse;

            // Captured look moves the camera without a button, so a held button only means attack
            if (input.MouseDown)
            {
                keys |= TrackedKeys.MouseLeft;
            }

            if (input.RightDown)
            {
                keys |= TrackedKeys.MouseRight;
            }
        }

        if (node.OnHover() && input.WheelY != 0)
        {
            Wheel += input.WheelY;
        }

        // An unfocused view keeps the keys like a clicked viewport, and a captured cursor may sit outside it.
        // A control that takes keys keeps them all, so the Space that toggles it does not also jump.
        var ownsKeys = (node.OnHover() || capture || !ui.HasFocus) && !ui.KeysTaken;

        if (ownsKeys)
        {
            HandleSceneKeys(input);

            // Crouching while moving holds Ctrl, so these must not reach the tab shortcuts
            if (input.Ctrl)
            {
                input.Take(UiKey.W);
                input.Take(UiKey.S);
                input.Take(UiKey.Q);
                input.Take(UiKey.E);
            }

            keys |= Held(input, UiKey.W, TrackedKeys.W);
            keys |= Held(input, UiKey.A, TrackedKeys.A);
            keys |= Held(input, UiKey.S, TrackedKeys.S);
            keys |= Held(input, UiKey.D, TrackedKeys.D);
            keys |= Held(input, UiKey.Q, TrackedKeys.Q);
            keys |= Held(input, UiKey.E, TrackedKeys.E);
            keys |= Held(input, UiKey.Space, TrackedKeys.Space);
            keys |= Held(input, UiKey.Shift, TrackedKeys.Shift);
            keys |= Held(input, UiKey.Ctrl, TrackedKeys.Control);
            keys |= Held(input, UiKey.Alt, TrackedKeys.Alt);
            keys |= Held(input, UiKey.X, TrackedKeys.X);
            keys |= Held(input, UiKey.Z, TrackedKeys.Z);
            keys |= Held(input, UiKey.Escape, TrackedKeys.Escape);
            keys |= Held(input, UiKey.F, TrackedKeys.F);
            keys |= Held(input, UiKey.One, TrackedKeys.Slot1);
            keys |= Held(input, UiKey.Two, TrackedKeys.Slot2);
            keys |= Held(input, UiKey.Three, TrackedKeys.Slot3);
            keys |= Held(input, UiKey.Four, TrackedKeys.Slot4);
            keys |= Held(input, UiKey.Up, TrackedKeys.W);
            keys |= Held(input, UiKey.Left, TrackedKeys.A);
            keys |= Held(input, UiKey.Down, TrackedKeys.S);
            keys |= Held(input, UiKey.Right, TrackedKeys.D);
        }

        Keys = keys;
    }

    private void RequestPick(Node node, Vector2 mouse, PickIntent intent, InputState input)
    {
        var rect = node.Rect;
        var modifiers = PickModifiers.None;

        if (input.IsHeld(UiKey.Ctrl))
        {
            modifiers |= PickModifiers.Control;
        }

        if (input.IsHeld(UiKey.Shift))
        {
            modifiers |= PickModifiers.Shift;
        }

        Picker?.Request(new PickRequest((int)(mouse.X - rect.X), (int)(mouse.Y - rect.Y), intent, modifiers));
        Invalidate();
    }

    /// <summary>
    /// Sees the cursor in view pixels each UI frame, before a left press looks around; returns true to take the press.
    /// </summary>
    /// <param name="position">The cursor relative to the view.</param>
    /// <param name="hovered">Whether the cursor is over the view and not looking around.</param>
    /// <param name="pressed">Whether the left button went down over the view this frame.</param>
    /// <param name="down">Whether the left button is held.</param>
    protected virtual bool HandlePointer(Vector2 position, bool hovered, bool pressed, bool down) => false;

    /// <summary>Draws shapes over the scene in world space, on the render thread once the camera is final.</summary>
    protected virtual void UpdateOverlayShapes(ToolRenderContext context)
    {
    }

    /// <summary>Moves what the camera follows, on the render thread before the input tick commits the camera.</summary>
    protected virtual void BeforeInputTick(UserInput input)
    {
    }

    /// <summary>Queues text drawn over the viewport, on the render thread before the text renderer draws.</summary>
    protected virtual void AddOverlayText(Camera camera)
    {
    }

    /// <summary>Handles a resolved pick on the render thread, at the end of the frame that drew it.</summary>
    protected virtual void OnPicked(PickResult result)
    {
    }

    private static TrackedKeys Held(InputState input, UiKey key, TrackedKeys tracked) => input.IsHeld(key) ? tracked : TrackedKeys.None;

    protected override void Snapshot()
    {
        RenderKeys = Keys;

        // Wheel notches press a key for one render frame, which jumps while walking
        if (Wheel > 0)
        {
            RenderKeys |= TrackedKeys.MouseWheelUp;
        }
        else if (Wheel < 0)
        {
            RenderKeys |= TrackedKeys.MouseWheelDown;
        }

        RenderMouseDelta = MouseDelta;
        RenderWheel = Wheel;
        MouseDelta = Vector2.Zero;
        Wheel = 0;
    }

    protected override void Load(RendererContext threadContext)
    {
        var start = Stopwatch.GetTimestamp();

        FileLoader = new CachingFileLoader(Package, PackagePath, new ConsoleLogger(nameof(GameFileLoader)));
        AppSettings.ApplyGameSearchPaths(FileLoader);
        Context = new RendererContext(FileLoader, new ConsoleLogger(nameof(RendererContext)))
        {
            FieldOfView = AppSettings.FieldOfView,
            ViewmodelFieldOfView = AppSettings.ViewmodelFieldOfView,
            MaxTextureSize = AppSettings.MaxTextureSize,
        };
        // At least 1, as render targets are always multisample textures, and no more than the driver supports
        var samples = Math.Max(1, Math.Min(AppSettings.AntiAliasingSamples, GL.GetInteger(GetPName.MaxSamples)));
        LoadProgress.Report("Preparing renderer\u2026");

        // A separate context per view, so render state tracking never mixes between views
        Graphics = Context.Device.CreateContext();
        Graphics.Begin();
        GLEnvironment.SetDefaultRenderState();

        Renderer = new Renderer(Context);
        Input = new UserInput(Renderer);
        EntityVisuals = new HammerEntityVisuals(FileLoader, Context.Logger);
        Renderer.EntitySystem.ToolVisuals = EntityVisuals;
        Renderer.Settings.DrawFilter = Tools;
        Text = new TextRenderer(Context, Renderer.Camera);
        Text.Load();
        Renderer.Postprocess.Load(samples);

        SceneFramebuffer = Framebuffer.Prepare("SceneFramebuffer", 4, 4, samples, ImageFormat.RGBA16161616F, ImageFormat.D32FS8);
        SceneFramebuffer.Initialize();

        SelectionVisuals = new SelectionVisuals(Selection, EntityVisuals, Tools, Context);
        Picker = new ScenePicker(Context, OnPicked);
        Crosshair = new CrosshairRenderer(Context);
        ToolsPass = new ToolsPass(Context, SceneFramebuffer) { ShowGrid = ShowGrid && ShowsSceneControls && HasDisplayControls };

        var shadowResolution = AppSettings.ShadowResolution;
        Renderer.ShadowTextureSize = Math.Min(shadowResolution, 2048);
        Renderer.SunCascadeCount = shadowResolution >= 4096 ? 3 : 2;
        Renderer.Settings.StaticSunShadows = shadowResolution >= 1024;
        Renderer.Initialize();
        Renderer.MainFramebuffer = SceneFramebuffer;
        Renderer.LoadRendererResources();

        if (UsesDefaultLighting)
        {
            using var stream = typeof(SceneView).Assembly.GetManifestResourceStream("default_cubemap.vtex_c")!;
            using var cubemap = new Resource { FileName = "vrf_default_cubemap.vtex_c" };
            cubemap.Read(stream);
            Renderer.LoadDefaultLighting(Scene, cubemap);
        }

        LoadScene(FileLoader);
        LoadProgress.Report("Initializing scene\u2026");

        foreach (var scene in Renderer.Scenes)
        {
            scene.Initialize();
        }

        // The player collides with the map's physics, and walking without it falls through the floor
        Input.PhysicsWorld = Renderer.EntitySystem.PhysicsWorld;
        PlaceCamera(Input.Camera);
        Input.SetMoveSpeedRange(Scene.GetNodeBounds().Size.MaxComponent());
        MoveSpeedText = FormatMoveSpeed(Input.MoveSpeed);
        Renderer.Camera.CopyFrom(Input.Camera);
        Context.ShaderLoader.LinkLoadedShaders();

        if (PrewarmsRenderer)
        {
            PrewarmDrawCalls(threadContext);
        }

        AvailableRenderModes = CollectRenderModes();
#if DEBUG
        StartShaderHotReload();
#endif
        Thread.WakeUi();

        RenderThread.Log("scene loaded", start);
        LastFrame = Stopwatch.GetTimestamp();
    }

    /// <summary>Whether loading draws every node once, so the driver compiles their shaders before the first frame.</summary>
    protected virtual bool PrewarmsRenderer => false;

    // On the render thread, which the driver specializes shaders for
    private void PrewarmDrawCalls(RendererContext threadContext)
    {
        LoadProgress.Report("Compiling shaders\u2026");
        var start = Stopwatch.GetTimestamp();

        // A full frame as the view draws it, so the picker, tools and text passes compile too
        var target = Framebuffer.Prepare("PrewarmTarget", 4, 4, 0, ImageFormat.RGBA8888, null);
        target.Initialize();

        Renderer.Settings.DisableAllCulling = true;
        Renderer.Prewarming = true;

        var decals = Scene.ProjectedDecals;
        var camera = Renderer.Camera;
        var prewarmDecal = decals.SpawnImpactDecal(camera.Location, Vector3.UnitZ, -Vector3.UnitZ, surfacePropertyHash: 0);

        try
        {
            // A non-zero frame time so that particles actually simulate
            LastFrame = Stopwatch.GetTimestamp() - (Stopwatch.Frequency / 60);
            Render(threadContext, target);

            foreach (var particleNode in Scene.AllNodes.OfType<ParticleSceneNode>())
            {
                particleNode.Prewarm(camera);
            }
        }
        finally
        {
            decals.Remove(prewarmDecal);
            Renderer.Settings.DisableAllCulling = false;
            Renderer.Prewarming = false;
            target.Delete();
        }

        RenderThread.Log("prewarm", start);
    }

    protected override void Render(RendererContext threadContext, Framebuffer target)
    {
        var now = Stopwatch.GetTimestamp();
        var frameTime = MathF.Min((float)Stopwatch.GetElapsedTime(LastFrame, now).TotalSeconds, 0.1f);
        LastFrame = now;

        // Time stands still while paused, and the first frame after resuming does not catch up
        if (RenderPaused || WasPaused)
        {
            frameTime = 0;
        }

        WasPaused = RenderPaused;

        while (Pending.TryDequeue(out var action))
        {
            action();
        }

#if DEBUG
        ReloadChangedShaders();
#endif

        BeginPerfFrame();
        BeginFrameQuery();

        var input = Input!;
        var camera = Renderer.Camera;

        if (camera.WindowSize != new Vector2(target.Width, target.Height))
        {
            camera.SetViewportSize(target.Width, target.Height);
            input.Camera.SetViewportSize(target.Width, target.Height);
            SceneFramebuffer!.Resize(target.Width, target.Height);
            Picker!.Resize(target.Width, target.Height);
        }

        // The wheel jumps while walking, so it leaves the fly speed alone
        if (RenderWheel != 0 && !input.WalkMode)
        {
            input.OnMouseWheel(RenderWheel * 120);
            UpdateMoveSpeedText(input);
        }

        input.MouseSensitivity = AppSettings.MouseSensitivity;
        input.SmoothCameraEnabled = AppSettings.SmoothCamera;
        BeforeInputTick(input);
        input.Tick(frameTime, RenderKeys, RenderMouseDelta, camera);

        var wantsMouseLook = input.WalkMode || input.MouseLook;

        if (wantsMouseLook != WantsMouseLook)
        {
            // The UI captures the cursor while building
            WantsMouseLook = wantsMouseLook;
            Thread.WakeUi();
        }

        if (input.WalkMode != WalkingFlag)
        {
            WalkingFlag = input.WalkMode;

            // Cancel unintentional selection
            if (Walking)
            {
                Selection.Clear();
            }

            OnWalkModeChanged(Walking);
            Thread.WakeUi();
        }

        // The camera and input keep real time, the simulation may follow the automation clock
        var simulationTime = frameTime;
#if DEBUG
        // A held clock also holds the dither, so identical frames are identical to the pixel
        Renderer.Postprocess.AnimateDither = !Automation.AutomationClock.Advance(ref simulationTime);
#endif

        var updateContext = new Scene.UpdateContext
        {
            Camera = camera,
            TextRenderer = Text!,
            Timestep = simulationTime,
        };

        var toolsPass = ToolsPass!;

        // A timing region of its own, so the frame CPU time includes the update, as in Source 2 Viewer
        using (new GLDebugGroup("Update Loop"))
        {
            UpdateScene(simulationTime);
            Renderer.Update(updateContext);
            UpdateSound(camera);

            input.LateUpdate(camera);

            if (!OverlayShapes.IsEmpty)
            {
                OverlayShapes.Clear();
            }

            OverlayContext.Reset();

            if (ShowPhysicsTracesFlag && !Renderer.EntitySystem.PhysicsWorld.IsEmpty)
            {
                PhysicsTraceDebugRenderer.Draw(OverlayContext, Renderer.EntitySystem.PhysicsWorld, PlayerInput, Renderer.Camera);
            }

            UpdateOverlayShapes(OverlayContext);

            Renderer.ForceResolveSceneDepth = toolsPass.ShowGrid || !Selection.IsEmpty;
            SelectionVisuals!.Update(new Scene.RenderContext
            {
                Camera = camera,
                Framebuffer = SceneFramebuffer!,
                Textures = Renderer.Textures,
                Scene = Scene,
            }, updateContext);
        }

        var renderContext = new Scene.RenderContext
        {
            Camera = camera,
            Framebuffer = SceneFramebuffer!,
            Scene = Scene,
            Textures = Renderer.Textures,
        };

        GraphicsContext.RenderState.SetViewport(0, 0, target.Width, target.Height);
        Picker!.Render(Renderer, renderContext);
        Renderer.Render(renderContext);
        toolsPass.Render(Renderer, SelectionVisuals, OverlayShapes, Text!);
        toolsPass.Present(target);
        if (input.ShowCrosshair)
        {
            Crosshair!.Render(camera);
        }

        AddOverlayText(camera);
        AddDebugText(camera);
        if (RenderPaused)
        {
            DrawLowerCornerText(camera, "Paused", new Color32(255, 100, 0));
        }
        else
        {
            AddFpsText(camera, frameTime, now);
        }

        Text!.Render(camera);
        EndFrameQuery();
        Picker.DispatchResults();
        Renderer.PerfStats.MarkFrameEnd();
        OnFrameRendered();

        // The UI context composites the target next, with its own state
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
    }

    protected override void Unload()
    {
#if DEBUG
        StopShaderHotReload();
#endif

        DisposeSound();
        DeleteFrameQueries();
        OverlayShapes.Delete();
        SelectionVisuals?.Delete();
        Picker?.Delete();
        ToolsPass?.Dispose();
        Context?.Dispose();
        SceneFramebuffer?.Delete();
        Graphics?.End();
        FileLoader?.Dispose();
    }
}
