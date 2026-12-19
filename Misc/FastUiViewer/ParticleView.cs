using ValvePak;
using ValveResourceFormat.Blocks;
using ValveResourceFormat.IO;
using ValveResourceFormat.Particles;
using ValveResourceFormat.Particles.Upgrade;
using ValveResourceFormat.Renderer;
using ValveResourceFormat.Renderer.Particles;
using ValveResourceFormat.Renderer.SceneNodes;
using ValveResourceFormat.ResourceTypes;
using ValveResourceFormat.Serialization.KeyValues;

namespace FastUi;

/// <summary>
/// A particle system playing at the origin, or a particle snapshot drawn as points, with Source 2 Viewer's detail
/// level and playback controls, the functions of the system and links to its children.
/// </summary>
internal sealed class ParticleView(RenderThread thread, Package? package, string packagePath, ParticleSystem system, ParticleSnapshot? snapshot = null)
    : SceneView(thread, package, packagePath)
{
    private static readonly string[] DetailLevels = ["Low", "Medium", "High", "Ultra"];
    private static readonly string[] PlaybackModes = ["Normal", "Normal + Endcap", "Endcap Only"];

    private static readonly (string Title, string ListName, Func<string, bool> IsSupported)[] FunctionGroups =
    [
        ("Pre-Emission Operators", "m_PreEmissionOperators", ParticleSupportInfo.IsPreEmissionOperatorSupported),
        ("Emitters", "m_Emitters", ParticleSupportInfo.IsEmitterSupported),
        ("Initializers", "m_Initializers", ParticleSupportInfo.IsInitializerSupported),
        ("Operators", "m_Operators", ParticleSupportInfo.IsOperatorSupported),
        ("Force Generators", "m_ForceGenerators", ParticleSupportInfo.IsForceGeneratorSupported),
        ("Constraints", "m_Constraints", ParticleSupportInfo.IsConstraintSupported),
        ("Renderers", "m_Renderers", ParticleRendererFactory.IsSupported),
    ];

    private static readonly uint UnsupportedColor = Rgba.Hex(0xE05050);
    private static readonly uint RemovedColor = Rgba.Hex(0x8C8C8C);

    /// <summary>A function row: its name with what the upgrade did to it, coloured by whether the viewer runs it.</summary>
    private sealed record FunctionRow(string Text, uint Color);

    /// <summary>A child system: its name, the path it opens, and whether it is turned off.</summary>
    private sealed record ChildRow(string Text, string Path, bool Disabled);

    // Built on first use, as the upgrade trace parses the whole system
    private List<(string Title, FunctionRow[] Rows)>? Functions;
    private List<ChildRow>? Children;

    private ParticleSceneNode? Node;

    // Sidebar state on the UI thread
    private int DetailLevel = (int)ParticleDetailLevel.PARTICLEDETAIL_ULTRA;
    private int PlaybackMode = (int)ParticlePlaybackMode.Normal;
    private bool PlaybackModeOpen;
    private bool Loop = true;
    private bool CollideWithFloor;
    private bool Paused;
    private float Speed = 1;
    private bool ShowBounds;

    // Point size as a fraction of the view height, for snapshots that store no radius
    private float ScreenSize = SnapshotParticleSystem.DefaultScreenSize;
    private float PointSizeSlider = SnapshotParticleSystem.DefaultScreenSize / MaxScreenSize;
    private const float MaxScreenSize = 0.05f;
    private readonly bool ConstantScreenSize = snapshot != null && SnapshotParticleSystem.UsesConstantScreenSize(snapshot);

    public override string TabName => snapshot == null ? "PARTICLE" : "SNAPSHOT";

    /// <summary>Opens a child system by its path.</summary>
    public Action<string>? OpenFile { get; init; }

    protected override void LoadScene(GameFileLoader fileLoader)
    {
        InitializeSoundPlayer();

        Scene.LightingInfo.UseSceneBoundsForSunLightFrustum = false;
        Node = new ParticleSceneNode(Scene, system, snapshot, preview: true)
        {
            Transform = Matrix4x4.Identity,
            Loop = true,
        };

        if (snapshot != null)
        {
            Node.SetTextureOverride(Renderer.RendererContext.MaterialLoader.GetDefaultColor());
        }

        Scene.Add(Node, true);
    }

    protected override void PlaceCamera(Camera camera)
    {
        if (snapshot != null)
        {
            var bounds = SnapshotParticleSystem.GetBounds(snapshot);
            var size = bounds.Size;
            camera.FrameObject(bounds.Center, size.X, size.Y, size.Z);
            return;
        }

        camera.SetLocation(new Vector3(200, 200, 200));
        camera.LookAt(Vector3.Zero);
    }

    protected override void OnFrameRendered()
    {
        // The size follows the field of view and the view height, so it is set again every frame
        if (ConstantScreenSize)
        {
            SnapshotParticleSystem.SetScreenSize(Node!.GetControlPoint(SnapshotParticleSystem.ScreenSizeControlPoint), ScreenSize, Renderer.Camera.GetFOV());
        }
    }

    protected override void BuildSceneSidebar(Ui ui)
    {
        using (Sidebar.Section(ui, "Particles"))
        {
            if (Sidebar.Segmented(ui, "Detail Level", DetailLevels, ref DetailLevel))
            {
                var level = (ParticleDetailLevel)DetailLevel;
                Post(() =>
                {
                    Node!.SetDetailLevel(level);
                    Node.Restart();
                });
            }
        }
    }

    protected override bool HasWireframeControl => false;

    protected override void BuildDisplayExtra(Ui ui)
    {
        if (Sidebar.Checkbox(ui, "Show Render Bounds", ref ShowBounds))
        {
            var show = ShowBounds;
            Post(() => Selection.Select(show ? Node : null));
        }
    }

    // Under the display section, as in Source 2 Viewer
    protected override void BuildSceneSidebarMiddle(Ui ui)
    {
        using (Sidebar.Section(ui, "Playback"))
        {
            if (Sidebar.Dropdown(ui, "Mode", PlaybackModes, ref PlaybackMode, ref PlaybackModeOpen))
            {
                var mode = (ParticlePlaybackMode)PlaybackMode;
                Post(() =>
                {
                    Node!.PlaybackMode = mode;
                    Node.Restart();
                });
            }

            if (Sidebar.Checkbox(ui, "Loop", ref Loop))
            {
                var loop = Loop;
                Post(() =>
                {
                    Node!.Loop = loop;
                    Node.Restart();
                });
            }

            if (Sidebar.Checkbox(ui, "Collide With Floor", ref CollideWithFloor))
            {
                float? ground = CollideWithFloor ? 0f : null;
                Post(() =>
                {
                    Renderer.EntitySystem.PhysicsWorld.GroundPlane = ground;
                    Node!.Restart();
                });
            }

            using (Sidebar.ButtonRow(ui))
            {
                if (Sidebar.Button(ui, "Restart"))
                {
                    Post(() => Node!.Restart());
                }

                if (Sidebar.Button(ui, Paused ? "Resume" : "Pause"))
                {
                    Paused = !Paused;
                    var paused = Paused;
                    Post(() => Node!.IsPaused = paused);
                }

                if (Sidebar.Button(ui, "Play Endcap"))
                {
                    Post(() => Node!.PlayEndCap());
                }
            }

            if (Sidebar.SliderContinuous(ui, "Speed", string.Empty, ref Speed))
            {
                var speed = Speed;
                Post(() => Node!.FrametimeMultiplier = speed);
            }

            if (ConstantScreenSize && Sidebar.SliderContinuous(ui, "Point Size", string.Empty, ref PointSizeSlider))
            {
                var size = Math.Max(0.0005f, PointSizeSlider * MaxScreenSize);
                Post(() => ScreenSize = size);
            }
        }

        BuildFunctionLists(ui);
        BuildChildren(ui);
    }

    private void BuildFunctionLists(Ui ui)
    {
        Functions ??= CollectFunctions();

        foreach (var (title, rows) in Functions)
        {
            using (Sidebar.Section(ui, title))
            {
                foreach (var row in rows)
                {
                    ui.Text(row.Text).TextColor(row.Color);
                }
            }
        }
    }

    private List<(string Title, FunctionRow[] Rows)> CollectFunctions()
    {
        var lists = system.GetUpgradeTrace();
        var groups = new List<(string Title, FunctionRow[] Rows)>();

        foreach (var (title, listName, isSupported) in FunctionGroups)
        {
            var functions = lists[listName];

            if (functions.Count == 0)
            {
                continue;
            }

            var rows = new FunctionRow[functions.Count];

            for (var i = 0; i < functions.Count; i++)
            {
                rows[i] = DescribeFunction(functions[i], isSupported);
            }

            groups.Add((title, rows));
        }

        return groups;
    }

    private static FunctionRow DescribeFunction(ParticleUpgradeTrace.TracedFunction function, Func<string, bool> isSupported)
    {
        var name = StripClassPrefix(function.Class);

        if (function.RemovedByUpgrade)
        {
            return new FunctionRow(name + " (removed by upgrade)", RemovedColor);
        }

        if (function.OriginalClass != null)
        {
            name = $"{name} (was {StripClassPrefix(function.OriginalClass)})";
        }

        return new FunctionRow(name, isSupported(function.Class) ? Theme.Contrast : UnsupportedColor);
    }

    private static string StripClassPrefix(string className)
    {
        if (className.StartsWith("C_OP_", StringComparison.Ordinal))
        {
            return className[5..];
        }

        if (className.StartsWith("C_INIT_", StringComparison.Ordinal))
        {
            return className[7..];
        }

        return className;
    }

    private void BuildChildren(Ui ui)
    {
        Children ??= CollectChildren();

        if (Children.Count == 0)
        {
            return;
        }

        using var section = Sidebar.Section(ui, "Children");

        foreach (var child in Children)
        {
            var link = ui.Node().Cursor(UiCursor.Hand);

            if (link.OnClick())
            {
                OpenFile?.Invoke(child.Path);
            }

            using var scope = link.Enter();
            var color = child.Disabled ? Theme.ContrastSoft : Theme.Accent;
            ui.Text(child.Text).TextColor(link.OnHover() ? Theme.Contrast : color);
        }
    }

    private List<ChildRow> CollectChildren()
    {
        var children = new List<ChildRow>();

        foreach (var child in system.GetUpgradedData().GetArray("m_Children") ?? [])
        {
            var path = child.GetStringProperty("m_ChildRef");

            if (string.IsNullOrEmpty(path))
            {
                continue;
            }

            var disabled = !system.IsChildEnabled(child);
            var name = Path.GetFileNameWithoutExtension(path);
            children.Add(new ChildRow(disabled ? name + " (disabled)" : name, path, disabled));
        }

        return children;
    }
}
