using System.Collections.Frozen;
using System.Globalization;
using System.Linq;
using ValveResourceFormat.Blocks;
using ValveResourceFormat.Renderer;
using ValveResourceFormat.Renderer.Editor;
using ValveResourceFormat.Renderer.SceneEnvironment;
using ValveResourceFormat.Renderer.SceneNodes;
using ValveResourceFormat.Utils;

namespace FastUi;

/// <summary>Source 2 Viewer's collision, Auto Vis Groups and Debug controls of scenes.</summary>
internal abstract partial class SceneView
{
    /// <summary>Checkboxes indented by the slashes in their paths.</summary>
    private sealed class CheckList(string[] paths, bool[] checkedItems)
    {
        public string[] Paths { get; } = paths;
        public string[] Labels { get; } = [.. paths.Select(static path => path[(path.LastIndexOf('/') + 1)..])];
        public float[] Indents { get; } = [.. paths.Select(static path => path.Count(static c => c == '/') * 16f)];
        public bool[] Checked { get; } = checkedItems;

        public FrozenSet<string> CheckedPaths() => Paths.Where((_, i) => Checked[i]).ToFrozenSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Debug choices, built on the render thread once the scene is loaded.</summary>
    private sealed record DebugChoices(CheckList? Collision, bool HasToolsShapes, CheckList? ToolBrushGroups, (string Group, string? EntityClass)[] ToolBrushItems, bool HasLightProbes);

    private static readonly string[] LightProbeGridModes = ["Off", "Closest", "Closest and keep", "All"];
    private static readonly string[] PerfDisplayNames = ["Off", "Stats", "Timings", "Allocations"];
    private static readonly string[] CubemapColorNames = ["Off", "Reflections and markers", "Markers only"];

    // Cubemap debug colors show only in the Cubemaps render mode; the choice is kept for when it is chosen again
    private volatile bool CubemapsMode;
    private volatile EnvMapDebugColorsMode CubemapColors;
    private volatile bool HasCubemapEntities;
    private int CubemapColorIndex;
    private bool CubemapColorOpen;

    private enum PerfDisplay
    {
        Off,
        Stats,
        Timings,
        Allocations,
    }

    // Chosen on the UI thread, read by the render thread
    private volatile PerfDisplay ShownPerf;
    private volatile bool ShowVisDebugFlag;
    private int PerfDisplayIndex;
    private bool PerfDisplayOpen;
    private bool ShowVisDebug;

    // Vis debug text, made again only when the cluster or visible count changes
    private int VisDebugCluster = int.MinValue;
    private int VisDebugVisible = -1;
    private string VisDebugClusterText = string.Empty;
    private string VisDebugVisibleText = string.Empty;
    private static readonly string[] LightProbeSurfaces = ["Diffuse", "Mirror"];

    private volatile DebugChoices? DebugInfo;
    private bool OpaqueCollision;
    private bool LockCullFrustum;
    private bool ShowTools = true;
    private int LightProbeGrid;
    private bool LightProbeGridOpen;
    private int LightProbeSurface;
    private bool LightProbeSurfaceOpen;
    private bool ShowOccludedBounds;
    private bool ShowSoundDebug;
    private bool DisableThreadedSimulation;

    /// <summary>Whether the Debug section offers the occlusion culling debug, which only worlds use.</summary>
    protected virtual bool HasOcclusionDebug => false;

    /// <summary>Lists collision labels and the Auto Vis Groups of tools materials. Call at the end of <see cref="LoadScene"/>.</summary>
    protected void ListToolsVisibility()
    {
        var labels = ToolsVisibility.GetCollisionLabels(Scene.AllNodes);
        var collision = labels.Length > 0 ? new CheckList(labels, new bool[labels.Length]) : null;
        var hasToolsShapes = Scene.AllNodes.Any(static node => node is ShapeSceneNode { ToolsMaterial: not null });

        DebugInfo = CreateDebugChoices(collision, hasToolsShapes);
    }

    private DebugChoices CreateDebugChoices(CheckList? collision, bool hasToolsShapes)
    {
        var nodes = Renderer.Scenes.SelectMany(static scene => scene.AllNodes).ToArray();
        var meshDraws = nodes
            .OfType<MeshCollectionNode>()
            .SelectMany(static node => node.RenderableMeshes
                .SelectMany(static mesh => mesh.DrawCalls)
                .Select(drawCall => (Node: (SceneNode)node, drawCall.Material)));
        var shapeDraws = nodes
            .OfType<ShapeSceneNode>()
            .Where(static node => node.ToolsMaterial != null)
            .Select(static node => (Node: (SceneNode)node, Material: node.ToolsMaterial!));

        var classesByGroup = meshDraws
            .Concat(shapeDraws)
            .Select(static draw => (Group: ToolBrushGroups.GetGroup(draw.Material.Material.Name), EntityClass: ToolBrushGroups.GetEntityClass(draw.Node)))
            .Where(static draw => draw.Group != null)
            .GroupBy(static draw => draw.Group!, static draw => draw.EntityClass, StringComparer.Ordinal)
            .ToDictionary(static group => group.Key, static group => group.Distinct(StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);

        // Group and entity class hidden by each item; a group that lists entity classes hides nothing itself
        var items = new Dictionary<string, (string Group, string? EntityClass)>(StringComparer.Ordinal);

        foreach (var (group, entityClasses) in classesByGroup)
        {
            foreach (var parent in ToolBrushGroups.GetGroupAndParents(group).Skip(1))
            {
                items.TryAdd(parent, (parent, null));
            }

            if (entityClasses is [_])
            {
                items.Add(group, (group, null));
                continue;
            }

            items.TryAdd(group, (group, null));

            foreach (var entityClass in entityClasses)
            {
                items.Add($"{group}/{entityClass}", (group, entityClass));
            }
        }

        var paths = items.Keys.Order(StringComparer.Ordinal).ToArray();
        CheckList? toolBrushGroups = null;

        if (paths.Length > 0)
        {
            var shown = new bool[paths.Length];

            for (var i = 0; i < paths.Length; i++)
            {
                shown[i] = !ToolBrushGroups.HiddenByDefault.Any(hidden => paths[i] == hidden || paths[i].StartsWith(hidden + "/", StringComparison.Ordinal));
            }

            toolBrushGroups = new CheckList(paths, shown);
            ApplyToolBrushGroups(toolBrushGroups, [.. paths.Select(path => items[path])], shown);
        }

        var hasLightProbes = Renderer.Scenes.Any(static scene => scene.LightingInfo.LightProbes.Count > 0);
        return new DebugChoices(collision, hasToolsShapes, toolBrushGroups, [.. paths.Select(path => items[path])], hasLightProbes);
    }

    private void ApplyToolBrushGroups(CheckList list, (string Group, string? EntityClass)[] items, bool[] shown)
    {
        var hidden = new HashSet<(string, string?)>();

        for (var i = 0; i < list.Paths.Length; i++)
        {
            if (!shown[i])
            {
                hidden.Add(items[i]);
            }
        }

        Tools.HiddenToolBrushGroups = hidden.ToFrozenSet();
    }

    private void ApplyCollision(IReadOnlySet<string> shown, bool opaque)
    {
        Tools.ShownCollision = shown;
        Tools.OpaqueCollision = opaque;

        foreach (var scene in Renderer.Scenes)
        {
            Tools.ApplyCollisionVisibility(scene.AllNodes);
        }
    }

    private void BuildToolsVisibility(Ui ui, DebugChoices choices)
    {
        if (choices.ToolBrushGroups is { } groups)
        {
            using var section = Sidebar.Section(ui, "AUTO VIS GROUPS");

            if (BuildCheckList(ui, groups))
            {
                var shown = (bool[])groups.Checked.Clone();
                Post(() => ApplyToolBrushGroups(groups, choices.ToolBrushItems, shown));
            }
        }

        if (choices.Collision == null && !choices.HasToolsShapes)
        {
            return;
        }

        using (Sidebar.Section(ui, "COLLISION"))
        {
            var changed = choices.Collision != null && BuildCheckList(ui, choices.Collision);
            changed |= Sidebar.Checkbox(ui, "Opaque Collision", ref OpaqueCollision);

            if (changed)
            {
                var shown = choices.Collision?.CheckedPaths() ?? [];
                var opaque = OpaqueCollision;
                Post(() => ApplyCollision(shown, opaque));
            }
        }
    }

    private static bool BuildCheckList(Ui ui, CheckList list)
    {
        var changed = false;

        for (var i = 0; i < list.Paths.Length; i++)
        {
            using var id = ui.PushId(i);
            using var row = ui.Node().ExpandWidth().PaddingLeft(list.Indents[i]).Enter();
            changed |= Sidebar.Checkbox(ui, list.Labels[i], ref list.Checked[i]);
        }

        return changed;
    }

    private void BuildDebug(Ui ui)
    {
        using var section = Sidebar.Section(ui, "DEBUG");

        if (Sidebar.Checkbox(ui, "Lock Cull Frustum", ref LockCullFrustum))
        {
            var locked = LockCullFrustum;
            Post(() =>
            {
                Renderer.LockedCullFrustum = locked ? Renderer.Camera.ViewFrustum.Clone() : null;
                Renderer.LockedCullPosition = locked ? Renderer.Camera.Location : null;
            });
        }

        if (Sidebar.Checkbox(ui, "Show Tools", ref ShowTools))
        {
            var show = ShowTools;
            Post(() =>
            {
                Tools.ShowTools = show;
                ReapplyLayers();
            });
        }

        if (DebugInfo is { HasLightProbes: true })
        {
            if (Sidebar.Dropdown(ui, "Light Probe Grid", LightProbeGridModes, ref LightProbeGrid, ref LightProbeGridOpen))
            {
                var mode = (LightProbeDebugGridMode)LightProbeGrid;
                Post(() => SetLightProbeGrid(mode));
            }

            // Mirror samples show the cubemaps reaching into each volume
            if (Sidebar.Dropdown(ui, "Light Probe Grid Surface", LightProbeSurfaces, ref LightProbeSurface, ref LightProbeSurfaceOpen))
            {
                var mirror = LightProbeSurface == 1;
                Post(() => SetLightProbeSurface(mirror));
            }
        }

        if (CubemapsMode && HasCubemapEntities && Sidebar.Dropdown(ui, "Cubemap Debug Colors", CubemapColorNames, ref CubemapColorIndex, ref CubemapColorOpen))
        {
            CubemapColors = (EnvMapDebugColorsMode)CubemapColorIndex;
            Post(ApplyCubemapColors);
        }

        if (HasOcclusionDebug && Sidebar.Checkbox(ui, "Show Occluded Bounds", ref ShowOccludedBounds))
        {
            var show = ShowOccludedBounds;
            Post(() => Renderer.Settings.OcclusionDebugEnabled = show);
        }

        if (HasOcclusionDebug && HasVoxelVisibility && Sidebar.Checkbox(ui, "Show Vis Debug", ref ShowVisDebug))
        {
            ShowVisDebugFlag = ShowVisDebug;
        }

        if (HasPhysicsWorld && Sidebar.Checkbox(ui, "Debug Physics Traces", ref ShowPhysicsTraces))
        {
            ShowPhysicsTracesFlag = ShowPhysicsTraces;
        }

        if (Sidebar.Checkbox(ui, "Debug Sound Sources", ref ShowSoundDebug))
        {
            var show = ShowSoundDebug;
            Post(() => Renderer.ShowSoundDebug = show);
        }

        if (Sidebar.Checkbox(ui, "Disable threaded sim", ref DisableThreadedSimulation))
        {
            var parallel = !DisableThreadedSimulation;
            Post(() => Renderer.ParallelSimulation = parallel);
        }

        if (Sidebar.Dropdown(ui, "Debug Performance", PerfDisplayNames, ref PerfDisplayIndex, ref PerfDisplayOpen))
        {
            ShownPerf = (PerfDisplay)PerfDisplayIndex;
        }
    }

    /// <summary>Whether the scene has voxel visibility for the vis debug text, published once loaded.</summary>
    private volatile bool HasVoxelVisibility;

    /// <summary>Whether the scene has physics to trace against, published once loaded.</summary>
    private volatile bool HasPhysicsWorld;

    private bool ShowPhysicsTraces;
    private volatile bool ShowPhysicsTracesFlag;

    /// <summary>Starts collecting the counters the chosen performance display shows, on the render thread.</summary>
    private void BeginPerfFrame()
    {
        var perf = ShownPerf;
        Renderer.PerfStats.Capture = perf == PerfDisplay.Stats;
        Renderer.PerfStats.Timings.Capture = perf == PerfDisplay.Timings;
        Renderer.PerfStats.Allocations.Capture = perf == PerfDisplay.Allocations;
        Renderer.PerfStats.MarkFrameBegin();
        HasVoxelVisibility = Scene.VoxelVisibility != null;
        HasPhysicsWorld = !Renderer.EntitySystem.PhysicsWorld.IsEmpty;
    }

    private void ApplyCubemapColors()
    {
        var mode = CubemapsMode ? CubemapColors : EnvMapDebugColorsMode.Off;
        HasCubemapEntities = Renderer.Scenes.Any(static scene => scene.LightingInfo.EnvMaps.Exists(static envMap => envMap.EntityData != null));

        foreach (var scene in Renderer.Scenes)
        {
            scene.LightingDebug.EnvMapColors = mode;
        }
    }

    /// <summary>Queues the vis debug and performance text, before the text renderer draws.</summary>
    private void AddDebugText(Camera camera)
    {
        if (ShowVisDebugFlag && Scene.VoxelVisibility is { } visibility)
        {
            AddVisDebugText(visibility, camera);
        }

        switch (ShownPerf)
        {
            case PerfDisplay.Stats:
                Renderer.PerfStats.DisplayStats(Text!, camera, Renderer.Scenes, Renderer.MainViewState?.LightBinner);
                break;
            case PerfDisplay.Timings:
                Renderer.PerfStats.Timings.DisplayTimings(Text!, camera);
                break;
            case PerfDisplay.Allocations:
                Renderer.PerfStats.Allocations.DisplayAllocations(Text!, camera);
                break;
        }
    }

    private void AddVisDebugText(IWorldVisibility visibility, Camera camera)
    {
        var position = Renderer.LockedCullPosition ?? camera.Location;
        var cluster = visibility.GetClusterForPosition(position);

        if (cluster != VisDebugCluster)
        {
            VisDebugCluster = cluster;
            VisDebugClusterText = cluster < 0 ? "No PVS at this position" : string.Create(CultureInfo.InvariantCulture, $"PVS cluster {cluster}");
        }

        var color = cluster < 0 ? new Color32(255, 0, 0) : Color32.White;
        Text!.AddText(new TextRenderer.TextRenderRequest { X = 4f, Y = 18f, Scale = 14f, Color = color, Text = VisDebugClusterText });

        var pvs = Renderer.MainViewState?.Pvs ?? default;

        if (pvs.IsEmpty)
        {
            return;
        }

        var visible = 0;

        foreach (var bits in pvs.Span)
        {
            visible += BitOperations.PopCount(bits);
        }

        if (visible != VisDebugVisible)
        {
            VisDebugVisible = visible;
            VisDebugVisibleText = string.Create(CultureInfo.InvariantCulture, $"PVS visible: {visible}/{visibility.ClusterCount} clusters");
        }

        Text.AddText(new TextRenderer.TextRenderRequest { X = 4f, Y = 34f, Scale = 14f, Color = Color32.White, Text = VisDebugVisibleText });
    }

    /// <summary>Shows or hides tools and the layers only tools use, on the render thread.</summary>
    protected void SetToolsShown(bool show)
    {
        Tools.ShowTools = show;
        ShowTools = show;
        ReapplyLayers();
    }

    /// <summary>Whether tools are shown, on the render thread.</summary>
    protected bool ToolsShown => Tools.ShowTools;

    /// <summary>Applies the chosen layers and collision again, after entities were spawned anew.</summary>
    protected void ReapplyVisibility()
    {
        ReapplyLayers();
        ApplyCollision(Tools.ShownCollision, Tools.OpaqueCollision);
    }

    private void SetLightProbeGrid(LightProbeDebugGridMode mode)
    {
        foreach (var scene in Renderer.Scenes)
        {
            scene.LightingDebug.LightProbeGrid = mode;
        }
    }

    private void SetLightProbeSurface(bool mirror)
    {
        var albedo = new Color32(128, 128, 128, 255);
        var roughness = 0.5f;
        var metalness = 0f;

        if (mirror)
        {
            albedo = new Color32(255, 255, 255, 255);
            roughness = 0f;
            metalness = 1f;
        }

        foreach (var scene in Renderer.Scenes)
        {
            scene.LightingDebug.LightProbeGridAlbedo = albedo;
            scene.LightingDebug.LightProbeGridRoughness = roughness;
            scene.LightingDebug.LightProbeGridMetalness = metalness;
        }
    }
}
