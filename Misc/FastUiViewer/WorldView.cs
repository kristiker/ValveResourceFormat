using System.Globalization;
using ValvePak;
using ValveResourceFormat;
using ValveResourceFormat.Blocks;
using ValveResourceFormat.IO;
using ValveResourceFormat.Renderer;
using ValveResourceFormat.Renderer.Editor.Collision;
using ValveResourceFormat.Renderer.Editor.Entities;
using ValveResourceFormat.Renderer.Editor.Picking;
using ValveResourceFormat.Renderer.Entities;
using ValveResourceFormat.Renderer.Input;
using ValveResourceFormat.Renderer.PostProcess;
using ValveResourceFormat.Renderer.SceneNodes;
using ValveResourceFormat.Renderer.World;
using ValveResourceFormat.ResourceTypes;
using ValveResourceFormat.Utils;
using static ValveResourceFormat.ResourceTypes.EntityLump;

namespace FastUi;

/// <summary>
/// A world with its entities, from a world resource or the world a map points to, with Source 2 Viewer's world
/// layers, map cameras and world rendering switches.
/// </summary>
internal sealed partial class WorldView(RenderThread thread, Package? package, string packagePath, Resource resource) : SceneView(thread, package, packagePath)
{
    /// <summary>A switch of the World section, read and written on the render thread.</summary>
    private sealed record Toggle(string Label, Func<Renderer, bool> Get, Action<Renderer, bool> Set, Func<Renderer, bool> Shown, bool NeedsGpuCulling = false);

    private static readonly Toggle GpuCulling = new("GPU Culling", static r => r.Settings.EnableIndirectDraws, static (r, v) => r.Settings.EnableIndirectDraws = v, static _ => true);

    private static readonly Toggle[] Toggles =
    [
        new("Show Skybox", static r => r.Settings.ShowSkybox, static (r, v) => r.Settings.ShowSkybox = v, static r => r.HasSky),
        new("Show Fog", static r => r.Settings.FogEnabled, static (r, v) => r.Settings.FogEnabled = v, static _ => true),
        new("Show Volumetric Fog", static r => r.Settings.VolumetricFogEnabled, static (r, v) => r.Settings.VolumetricFogEnabled = v, static _ => true),
        new("Color Correction", static r => r.Postprocess.ColorCorrectionEnabled, static (r, v) => r.Postprocess.ColorCorrectionEnabled = v, static _ => true),
        new("PVS Culling", static r => r.Settings.EnablePvsCulling, static (r, v) => r.Settings.EnablePvsCulling = v, static r => r.Scene.VoxelVisibility != null),
        new("Visibility Boxes", static r => r.Settings.EnableVisBoxCulling, static (r, v) => r.Settings.EnableVisBoxCulling = v, static r => r.Scenes.Any(static scene => scene.VisibilityBoxes.Count > 0)),
        GpuCulling,
        new("GPU Occlusion Culling", static r => r.Settings.EnableOcclusionCulling, static (r, v) => r.Settings.EnableOcclusionCulling = v, static _ => true, NeedsGpuCulling: true),
        new("Depth Prepass", static r => r.Settings.EnableDepthPrepass, static (r, v) => r.Settings.EnableDepthPrepass = v, static _ => true),
        new("Ambient Occlusion", static r => r.Settings.EnableScreenSpaceAo, static (r, v) => r.Settings.EnableScreenSpaceAo = v, static _ => true),
        new("Barn Lights", static r => r.Settings.EnableBarnLights, static (r, v) => r.Settings.EnableBarnLights = v, static _ => true),
        new("Tiled Light Culling", static r => r.Settings.EnableTiledLightCulling, static (r, v) => r.Settings.EnableTiledLightCulling = v, static _ => true),
    ];

    /// <summary>Choices for the sidebar, built on the render thread once the world is loaded.</summary>
    private sealed record Choices(Toggle[] Toggles, bool[] Values, string[] Cameras);

    private WorldLoader? World;
    private volatile Choices? Loaded;
    private int Camera;
    private bool CameraOpen;
    private enum SimulationState
    {
        Stopped,
        Playing,
        Paused,
    }

    private static readonly string[] KzMapPrefixes = ["bhop", "surf", "kz", "dr"];

    // Written on the render thread, read by the toolbar
    private volatile SimulationState Simulation;
    private bool ShowToolsBeforePlay;
    /// <summary>What a pick asked to show in the details pane, from the render thread.</summary>
    private sealed record PickedDetails(Entity? Entity, string Title, (string Name, string Value, string? File)[] Properties);

    // Entities that details link to, and the details waiting for the UI thread
    private volatile List<Entity>? LinkableEntities;
    private volatile PickedDetails? PendingDetails;
    private volatile string? PendingOpen;
    private volatile bool OpenDetailsRequested;
    private EntityDetails? Details;
    private bool DetailsOpen;

    // Tabs of the loaded world, built on the render thread and taken once by the file view
    private volatile List<ContentTab>? LateTabs;

    public override List<ContentTab>? TakeLateTabs() => Interlocked.Exchange(ref LateTabs, null);

    // Entity I/O graph tab of the map, and that tab when an entity was asked to be shown in it
    private volatile EntityIOGraphView? IoGraph;
    private IResourceViewer? TabRequest;

    public override IResourceViewer? TakeTabRequest()
    {
        var request = TabRequest;
        TabRequest = null;
        return request;
    }

    private void ShowEntityInGraph(Entity entity)
    {
        IoGraph!.FocusTag(entity);
        TabRequest = IoGraph;
    }

    /// <summary>
    /// Source 2 Viewer's tabs of a loaded world: the world and its main node as text, all of its entities, their I/O
    /// graph when any entity has connections, and the pulse graphs that point_pulse entities run.
    /// </summary>
    private List<ContentTab> CreateLoadedTabs(WorldLoader world, GameFileLoader fileLoader)
    {
        var tabs = new List<ContentTab>();
        var worldData = world.World;

        if (resource.ResourceType == ResourceType.Map)
        {
            tabs.Add(new ContentTab("World Data", () => new TextLines(worldData.ToString() ?? string.Empty)));
        }

        if (world.MainWorldNode is { } node)
        {
            tabs.Add(new ContentTab("Node Data", () => new TextLines(node.ToString() ?? string.Empty)));
        }

        var entities = world.Entities;
        tabs.Add(new ContentTab("Entity List", null) { Viewer = new EntityListView(entities, resource.FileName) { OpenFile = OpenFile } });

        if (entities.Any(static entity => entity.Connections is { Count: > 0 }))
        {
            var graph = new EntityIOGraphView(null, Package, PackagePath, Thread.WakeUi) { Entities = entities, SidebarOnLeft = true, OpenFile = OpenFile };
            tabs.Add(new ContentTab(graph.TabName, null) { Viewer = graph });
            IoGraph = graph;
        }

        var scripts = new List<string>();

        foreach (var entity in entities)
        {
            if (entity.GetStringProperty("classname") == "point_pulse" && entity.GetNonEmptyStringProperty("graph_def") is { } graphDef && !scripts.Contains(graphDef))
            {
                scripts.Add(graphDef);
            }
        }

        foreach (var script in scripts)
        {
            if (fileLoader.LoadFileCompiled(script)?.DataBlock is not BinaryKV3 pulse)
            {
                continue;
            }

            var name = scripts.Count > 1 ? $"PULSE GRAPH ({Path.GetFileNameWithoutExtension(script)})" : "PULSE GRAPH";
            tabs.Add(new ContentTab(name, null) { Viewer = new PulseGraphView(pulse.Data, Thread.WakeUi) });
        }

        return tabs;
    }

    /// <summary>Opens a file a picked node or a details row names.</summary>
    public Action<string>? OpenFile { get; init; }

    private float Exposure;

    // Saved camera names, read again after a change
    private volatile string[]? SavedCameras;
    private int SavedCamera;
    private bool SavedCameraOpen;

    // getpos text from the render thread, put on the clipboard by the UI thread
    private volatile string? PendingClipboard;
    private volatile string ExposureText = string.Empty;

    protected override bool HasOcclusionDebug => true;

    public override string TabName => resource.ResourceType == ResourceType.Map ? "MAP" : "WORLD";

    protected override void LoadScene(GameFileLoader fileLoader)
    {
        InitializeSoundPlayer();

        if (GLEnvironment.SlowMultiDrawIndirect)
        {
            Renderer.Settings.EnableIndirectDraws = false;
        }

        var world = resource.DataBlock as World;
        ResourceExtRefList? references = null;

        if (resource.ResourceType == ResourceType.Map)
        {
            var worldResource = fileLoader.LoadFileCompiled(WorldLoader.GetWorldNameFromMap(resource.FileName!));
            world = worldResource?.DataBlock as World;
            references = resource.ExternalReferences;
        }

        if (world == null)
        {
            throw new InvalidDataException("The map's world could not be loaded.");
        }

        Renderer.EntitySystem.Enabled = false;
        World = new WorldLoader(world, Scene, Renderer.EntitySystem)
        {
            DefaultEnabledLayers = { HammerEntityVisuals.MarkerLayer },
            LoadingProgress = LoadProgress,
        };
        World.Load(references);
        NavMeshSceneNode.AddNavNodesToScene(World.NavMesh, Scene, World.NavigationHullNames);
        NavSpaceSceneNode.AddToScene(World.NavSpace, Scene);
        NavMeshSceneNode.AddFlowMapNodesToScene(World.NavFlowMap, World.NavMesh, Scene, World.NavigationHullNames);
        CS2BombDamageSceneNode.AddBakedBombDamageToScene(World.BombDamage, Scene);
        SpawnPlayer(fileLoader);
        LateTabs = CreateLoadedTabs(World, fileLoader);

        // Showing helpers also decides what a selected entity shows, so it is listed even while nothing needs it
        ListLayers((layer, _) => World.DefaultEnabledLayers.Contains(layer), foldGroups: true, HammerEntityVisuals.HelpersLayer);
        ListToolsVisibility();
        LinkableEntities = [.. World.Entities, .. OwnSceneSpawnGroups().SelectMany(static group => group.Entities)];
        Exposure = Renderer.Postprocess.CurrentExposure / 10;
        ExposureText = FormatExposure(Renderer.Postprocess.CurrentExposure);

        var shown = Toggles.Where(toggle => toggle.Shown(Renderer)).ToArray();

        Loaded = new Choices(
            shown,
            [.. shown.Select(toggle => toggle.Get(Renderer))],
            ["Set view to camera\u2026", .. World.CameraNames]);
    }

    private void SpawnPlayer(GameFileLoader fileLoader)
    {
        LoadProgress.Report("Loading player model\u2026");
        var mapName = Path.GetFileName(World!.MapName);
        var isKzMap = KzMapPrefixes.Any(prefix => mapName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        var movement = PlayerInput.PlayerMovement;

        movement.AutoBunnyHop = isKzMap;
        ShowSpeed = isKzMap;
        movement.CompactHull = fileLoader.GameInfo.Game is Game.Hlvr or Game.Steamtours or Game.Vr;
        movement.AirAccelerate = isKzMap ? PlayerMovement.AirAccelerateMovementMaps : PlayerMovement.AirAccelerateCompetitive;

        PlayerInput.TryLoadViewmodel(Scene, Renderer.EntitySystem);
        PlayerInput.EntitySystem = Renderer.EntitySystem;
        Renderer.EntitySystem.SpawnPlayer(movement, Scene);
    }

    protected override void BuildToolbarActions(Ui ui)
    {
        if (Loaded == null)
        {
            return;
        }

        var playing = Simulation == SimulationState.Playing;
        var icon = playing ? "RendererPause" : "RendererPlay";

        if (ToolbarIcon(ui, icon))
        {
            Post(playing ? SimulationState.Paused : SimulationState.Playing, ApplySimulation);
        }

        if (Simulation != SimulationState.Stopped && ToolbarIcon(ui, "RendererStop"))
        {
            Post(() => ApplySimulation(SimulationState.Stopped));
        }

        if (ToolbarIcon(ui, "RendererWalk", Walking))
        {
            Post(!Walking, walk => PlayerInput.SetWalkMode(walk));
        }
    }

    protected override void AddOverlayText(Camera camera)
    {
        if (Simulation != SimulationState.Stopped)
        {
            var text = Simulation == SimulationState.Playing ? "PLAY MODE" : "PLAY MODE (PAUSED)";
            // Under the toolbar floating over the top of the view
            Text!.AddText(new TextRenderer.TextRenderRequest
            {
                X = camera.WindowSize.X / 2f,
                Y = 60f,
                Scale = 14f,
                Color = PlayModeColor,
                Text = text,
                CenterHorizontal = true,
            });
        }

        if (ShowSpeed && Walking)
        {
            var speed = PlayerInput.Velocity.AsVector2().Length();
            Text!.AddTextRelative(new TextRenderer.TextRenderRequest
            {
                X = 0.5f,
                Y = 0.85f,
                Scale = 12f,
                Color = Color32.Yellow,
                Text = SpeedText.Format($"Speed: {speed:0.0} u/s"),
                CenterHorizontal = true,
            }, camera);
        }
    }

    // Walking into a world at rest plays it
    protected override void OnWalkModeChanged(bool walk)
    {
        if (walk && Simulation == SimulationState.Stopped)
        {
            ApplySimulation(SimulationState.Playing);
        }
    }

    private static readonly Color32 PlayModeColor = new(90, 220, 90);

    // Movement maps show the player's horizontal speed while walking
    private bool ShowSpeed;
    private readonly TextRenderer.TextBuffer SpeedText = new("Speed: 100000.0 u/s");

    // On the render thread, which owns the entity world and the scene
    private void ApplySimulation(SimulationState request)
    {
        var entitySystem = Renderer.EntitySystem;

        switch (request, Simulation)
        {
            case (SimulationState.Playing, SimulationState.Stopped):
                // Before the respawn, so entities spawn hidden as the game has them
                entitySystem.Enabled = true;
                ResetScene();
                entitySystem.StartRound();

                ShowToolsBeforePlay = ToolsShown;
                SetToolsShown(false);
                break;

            case (SimulationState.Playing, SimulationState.Paused):
                entitySystem.Enabled = true;
                break;

            case (SimulationState.Paused, SimulationState.Playing):
                entitySystem.Enabled = false;
                break;

            case (SimulationState.Stopped, SimulationState.Playing or SimulationState.Paused):
                entitySystem.Enabled = false;
                PlayerInput.SetWalkMode(false);
                ResetScene();
                SetToolsShown(ShowToolsBeforePlay);
                break;

            default:
                return;
        }

        Simulation = request;
        Thread.WakeUi();
    }

    /// <summary>Removes every entity and what they left in the scene, and spawns them again from the entity lumps.</summary>
    private void ResetScene()
    {
        // The nodes of the selection are about to be removed
        Selection.Clear();

        Renderer.RemoveEntities();

        World!.LoadingProgress = null;
        World.LoadEntities();

        // Spawning again loaded the spawn groups with scenes of their own again
        foreach (var scene in Renderer.Scenes)
        {
            if (scene != Scene)
            {
                scene.Initialize();
            }
        }

        Scene.RebindLighting();
        Renderer.EntitySystem.SpawnPlayer(PlayerInput.PlayerMovement, Scene);
        ReapplyVisibility();
    }

    // Drawn as scenes of their own, such as the 3D sky, with entities the map does not list
    private IEnumerable<SpawnGroup> OwnSceneSpawnGroups()
        => Renderer.EntitySystem.SpawnGroupManager.Groups.Where(static group => group.HasOwnScene);

    protected override void OnPicked(PickResult result)
    {
        if (result.HitNothing)
        {
            Selection.Clear();
            return;
        }

        if (Renderer.FindPickedNode(result) is not { } node)
        {
            return;
        }

        switch (result.Intent)
        {
            case PickIntent.Select:
                if (result.Has(PickModifiers.Control))
                {
                    Selection.Toggle(node);
                }
                else
                {
                    Selection.Select(node);
                }

                // The details pane follows the selection while it is open
                PendingDetails = CreateDetails(node);
                break;

            case PickIntent.Details:
                PendingDetails = CreateDetails(node);
                OpenDetailsRequested = true;
                break;

            case PickIntent.Open:
                // A particle system entity opens its particle rather than its stand-in model
                PendingOpen = node.EntityData?.GetStringProperty("effect_name") ?? node.Name;
                break;
        }

        Thread.WakeUi();
    }

    private PickedDetails CreateDetails(SceneNode node)
    {
        // An entity's title is made by the details pane, and only gets the spawn group it is in
        if (node.EntityData is { } entity)
        {
            var suffix = string.Empty;

            if (OwnSceneSpawnGroups().FirstOrDefault(group => group.Entities.Contains(entity)) is { } spawnGroup)
            {
                suffix = SpawnGroupSuffix(spawnGroup);
            }

            return new PickedDetails(entity, suffix, [.. EntityPhysicsProperties(entity)]);
        }

        return new PickedDetails(null, $"{node.GetType().Name}: {node.Name}", [.. NodeProperties(node, Renderer.RendererContext.FileLoader.GetSurfacePropertyNames())]);
    }

    /// <summary>The physics of the model an entity spawned, listed after its keyvalues.</summary>
    private List<(string Name, string Value, string? File)> EntityPhysicsProperties(Entity entity)
    {
        var rows = new List<(string Name, string Value, string? File)>();
        var modelEntity = Renderer.EntitySystem.Entities.OfType<BaseModelEntity>().FirstOrDefault(candidate => candidate.Data == entity);

        if (modelEntity?.Physics is { } physics)
        {
            PhysicsDetails.AddEntityRows(rows, modelEntity, physics, Renderer.RendererContext.FileLoader.GetSurfacePropertyNames());
        }

        return rows;
    }

    private static string SpawnGroupSuffix(SpawnGroup spawnGroup)
        => spawnGroup.WorldGroup != null ? " (in 3D skybox)" : $" (in {spawnGroup.MapName})";

    /// <summary>Properties of a scene node that is not an entity, as Source 2 Viewer lists them.</summary>
    private static List<(string Name, string Value, string? File)> NodeProperties(SceneNode node, IReadOnlyDictionary<uint, string> surfacePropertyNames)
    {
        var properties = new List<(string Name, string Value, string? File)>();

        if (node is SceneAggregate.Fragment fragment)
        {
            var material = fragment.DrawCall.Material.Material;
            properties.Add(("Shader", material.ShaderName, null));
            properties.Add(("Material", material.Name, material.Name));
            properties.Add(("Aggregate Model", fragment.Name!, fragment.Name));
            var triangles = fragment.DrawCall.IndexCount / 3;

            if (fragment.DrawCall.NumMeshlets > 0)
            {
                var clusters = fragment.DrawCall.NumMeshlets;
                properties.Add(("Triangles / Clusters / Per Cluster", string.Create(CultureInfo.InvariantCulture, $"{triangles} / {clusters} / {triangles / clusters}"), null));
            }
            else
            {
                properties.Add(("Triangles", Invariant(triangles), null));
            }

            properties.Add(("Model Tint", RenderColor(fragment.DrawCall.TintColor), null));
            properties.Add(("Model Alpha", fragment.DrawCall.TintColor.W.ToString("F6", CultureInfo.InvariantCulture), null));

            if (fragment.TintAlpha != Vector4.One)
            {
                properties.Add(("Instance Tint", RenderColor(fragment.TintAlpha), null));
                properties.Add(("Final Tint", RenderColor(fragment.DrawCall.TintColor * fragment.TintAlpha), null));
            }
        }
        else if (node is SceneClutter clutter)
        {
            properties.Add(("Clutter Model", clutter.Name!, clutter.Name));

            foreach (var drawCall in clutter.RenderMesh.DrawCallsOpaque)
            {
                var material = drawCall.Material.Material;
                properties.Add(("Shader", material.ShaderName, null));
                properties.Add(("Material", material.Name, material.Name));
            }

            var triangles = 0;

            foreach (var drawCall in clutter.RenderMesh.DrawCallsOpaque)
            {
                triangles += drawCall.IndexCount / 3;
            }

            var instances = clutter.InstanceTransforms.Count;
            properties.Add(("Instances", Invariant(instances), null));
            properties.Add(("Triangles", ((long)triangles * instances).ToString(CultureInfo.InvariantCulture), null));
            properties.Add(("Triangles Per Instance", Invariant(triangles), null));
            properties.Add(("Instance Tint", RenderColor(clutter.TintAlpha), null));
            properties.Add(("Begin Cull Size", clutter.BeginCullSize.ToString("G6", CultureInfo.InvariantCulture), null));
            properties.Add(("End Cull Size", clutter.EndCullSize.ToString("G6", CultureInfo.InvariantCulture), null));
        }
        else if (node is ModelSceneNode model)
        {
            properties.Add(("Model", model.Name!, model.Name));
            properties.Add(("Model Tint", RenderColor(model.TintAlpha), null));
            properties.Add(("Model Alpha", model.Alpha.ToString("F6", CultureInfo.InvariantCulture), null));

            if (model.LightingOrigin is { } origin)
            {
                properties.Add(("Custom Lighting Origin", string.Create(CultureInfo.InvariantCulture, $"{origin.X:F2} {origin.Y:F2} {origin.Z:F2}"), null));
            }
        }
        else if (node is PhysSceneNode collision)
        {
            PhysicsDetails.AddNodeRows(properties, collision, surfacePropertyNames);
        }

        var handshakes = node.LightingCache?.Handshakes ?? default;

        if (handshakes.HasCubeMap)
        {
            properties.Add(("Cubemap Handshake", Invariant(handshakes.CubeMap), null));
        }

        if (handshakes.HasLightProbeVolume)
        {
            properties.Add(("Light Probe Handshake", Invariant(handshakes.LightProbeVolume), null));
        }

        properties.Add(("Flags", node.Flags.ToString(), null));
        properties.Add(("Layers", string.Join(", ", node.Layers.Select(static layer => layer.Name)), null));
        return properties;
    }

    private static string Invariant(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string RenderColor(Vector4 tint)
    {
        tint *= 255f;
        return string.Create(CultureInfo.InvariantCulture, $"{tint.X:F0} {tint.Y:F0} {tint.Z:F0}");
    }

    protected override void BuildBesideViewport(Ui ui)
    {
        if (PendingOpen is { } open)
        {
            PendingOpen = null;
            OpenFile?.Invoke(open);
        }

        if (PendingDetails is { } details && LinkableEntities is { } entities)
        {
            PendingDetails = null;
            Details ??= new EntityDetails(entities)
            {
                ShowLinked = ShowLinkedEntities,
                HasGraphNode = entity => IoGraph?.HasTag(entity) == true,
                ShowInGraph = ShowEntityInGraph,
                OpenFile = file => OpenFile?.Invoke(file),
                Close = () => DetailsOpen = false,
            };

            if (OpenDetailsRequested)
            {
                OpenDetailsRequested = false;
                DetailsOpen = true;
            }

            if (details.Entity != null)
            {
                Details.Show(details.Entity, details.Title, details.Properties);
            }
            else
            {
                Details.ShowProperties(details.Title, details.Properties);
            }
        }

        if (!DetailsOpen || Details == null)
        {
            return;
        }

        ui.Node(1, Size.Expand()).Background(Theme.Border);

        using var pane = ui.Node().Width(420).ExpandHeight().FlowDir(Axis.Y).Enter();
        Details.Build(ui);
    }

    /// <summary>Selects the nodes of linked entities and shows the first one's details.</summary>
    private void ShowLinkedEntities(List<Entity> entities)
    {
        Post(() =>
        {
            var nodes = Renderer.Scenes.SelectMany(static scene => scene.AllNodes).Where(node => node.EntityData != null && entities.Contains(node.EntityData)).ToList();

            if (nodes.Count == 0)
            {
                return;
            }

            Selection.Select(nodes[0]);

            for (var i = 1; i < nodes.Count; i++)
            {
                Selection.Toggle(nodes[i]);
            }

            PendingDetails = CreateDetails(nodes[0]);
            Thread.WakeUi();
        });
    }

    // Distance the camera glides forward when the map first shows, in units
    private const float IntroDistance = 150;

    private bool IntroPending;

    protected override void PlaceCamera(Camera camera)
    {
        if (World?.SpawnCameraMatrix is { } spawn)
        {
            camera.SetFromTransformMatrix(spawn);
        }
        else
        {
            base.PlaceCamera(camera);
        }

        // Start behind the place, then glide into it on the first frame, as Source 2 Viewer does
        camera.RecalculateDirectionVectors();
        camera.Location -= camera.Forward * IntroDistance;
        IntroPending = true;
    }

    protected override void BeforeInputTick(UserInput input)
    {
        if (IntroPending)
        {
            IntroPending = false;
            input.MoveCamera(new Vector3(0, IntroDistance, 0), transition: true);
        }
    }

    protected override bool HasDisplayControls => false;

    protected override bool PrewarmsRenderer => true;

    // A map spawns its own cubemaps, which the default one would push out of the cubemap array
    protected override bool UsesDefaultLighting => false;

    protected override bool HasMapTools => true;

    protected override bool HasToolsToggle => Loaded != null;

    protected override void BuildLayerSections(Ui ui) => BuildLayers(ui, "World Layers");

    protected override void BuildSceneSidebarMiddle(Ui ui)
    {
        if (Loaded is not { } choices)
        {
            return;
        }

        BuildCamera(ui, choices);

        using (Sidebar.Section(ui, "World"))
        {
            var gpuCulling = choices.Values[Array.IndexOf(choices.Toggles, GpuCulling)];

            for (var i = 0; i < choices.Toggles.Length; i++)
            {
                using var id = ui.PushId(i);
                var enabled = !choices.Toggles[i].NeedsGpuCulling || gpuCulling;

                if (Sidebar.Checkbox(ui, choices.Toggles[i].Label, ref choices.Values[i], enabled))
                {
                    Post(choices.Toggles[i], choices.Values[i], (toggle, value) => toggle.Set(Renderer, value));
                }
            }

            BuildExposure(ui);
        }
    }

    protected override void BuildSceneSidebarEnd(Ui ui)
    {
        if (Loaded != null)
        {
            BuildDepthOfField(ui);
        }
    }

    /// <summary>A depth of field setting: its label, how to read and write it, and its range.</summary>
    private sealed record DofField(string Label, Func<DOFRenderer, float> Get, Action<DOFRenderer, float> Set, float Max);

    private static readonly DofField[] DofFields =
    [
        new("Far blurry", static dof => dof.FarBlurry, static (dof, value) => dof.FarBlurry = value, 10000),
        new("Far crisp", static dof => dof.FarCrisp, static (dof, value) => dof.FarCrisp = value, 10000),

        // Stored negative, in front of the focal plane
        new("Near blurry", static dof => -dof.NearBlurry, static (dof, value) => dof.NearBlurry = -value, 100),
        new("Near crisp", static dof => dof.NearCrisp, static (dof, value) => dof.NearCrisp = value, 1000),
        new("Max Blur Size", static dof => dof.MaxBlurSize, static (dof, value) => dof.MaxBlurSize = value, 100),
        new("Radius Scale", static dof => dof.RadScale, static (dof, value) => dof.RadScale = value, 1),
        new("Focal Distance", static dof => dof.FocalDistance, static (dof, value) => dof.FocalDistance = value, 10000),
    ];

    private bool DofEnabled;

    // Published by the render thread, which owns the renderer the values are read from
    private volatile string[]? DofTexts;

    private void BuildDepthOfField(Ui ui)
    {
        using var section = Sidebar.Section(ui, "Depth Of Field");

        if (Sidebar.Checkbox(ui, "Enabled", ref DofEnabled))
        {
            Post(DofEnabled, enabled =>
            {
                Renderer.Postprocess.DOF.Enabled = enabled;
                DofTexts ??= ReadDofTexts(Renderer.Postprocess.DOF);
                Thread.WakeUi();
            });
        }

        if (!DofEnabled || DofTexts is not { } texts)
        {
            return;
        }

        for (var i = 0; i < DofFields.Length; i++)
        {
            using var id = ui.PushId(i);
            using var row = Sidebar.LabeledRow(ui, DofFields[i].Label);

            if (Sidebar.NumberField(ui, ref texts[i], Size.Expand()) && ValueParsing.TryParseFloat(texts[i], out var value))
            {
                Post(i, Math.Clamp(value, 0, DofFields[i].Max), (index, clamped) => DofFields[index].Set(Renderer.Postprocess.DOF, clamped));
            }
        }
    }

    private static string[] ReadDofTexts(DOFRenderer dof)
    {
        var texts = new string[DofFields.Length];

        for (var i = 0; i < DofFields.Length; i++)
        {
            texts[i] = DofFields[i].Get(dof).ToString(CultureInfo.InvariantCulture);
        }

        return texts;
    }

    private void BuildCamera(Ui ui, Choices choices)
    {
        if (PendingClipboard is { } text)
        {
            PendingClipboard = null;
            ui.Window.SetClipboard(text);
        }

        using var section = Sidebar.Section(ui, "Camera");

        SavedCameras ??= AppSettings.SavedCameraNames;
        var hasSaved = SavedCameras.Length > 0;

        if (hasSaved)
        {
            SavedCamera = Math.Min(SavedCamera, SavedCameras.Length - 1);
            Sidebar.DropdownField(ui, SavedCameras, [], ref SavedCamera, ref SavedCameraOpen, Size.Expand());
        }
        else
        {
            var placeholder = 0;
            Sidebar.DropdownField(ui, NoSavedCameras, [], ref placeholder, ref SavedCameraOpen, Size.Expand());
        }

        using (Sidebar.ButtonRow(ui))
        {
            if (Sidebar.Button(ui, "Save"))
            {
                Post(SaveCamera);
            }

            if (Sidebar.Button(ui, "Restore", hasSaved) && AppSettings.GetCamera(SavedCameras[SavedCamera]) is { } values)
            {
                Post(values, RestoreCamera);
            }

            if (Sidebar.Button(ui, "Delete", hasSaved))
            {
                AppSettings.DeleteCamera(SavedCameras[SavedCamera]);
                SavedCameras = null;
            }
        }

        using (Sidebar.LabeledRow(ui, "Clipboard:"))
        {
            if (Sidebar.Button(ui, "setpos") && ui.Window.GetClipboard() is { } clipboard)
            {
                Post(clipboard, SetPositionFromText);
            }

            if (Sidebar.Button(ui, "getpos"))
            {
                Post(CopyPosition);
            }
        }

        if (choices.Cameras.Length <= 1)
        {
            return;
        }

        // Label above a full width list, as the camera names can be long
        ui.Text("Map Camera:").TextColor(Theme.Contrast);

        if (Sidebar.DropdownField(ui, choices.Cameras, [], ref Camera, ref CameraOpen, Size.Expand()) && Camera > 0)
        {
            Post(World!.CameraMatrices[Camera - 1], SetCamera);
        }
    }

    private static readonly string[] NoSavedCameras = ["(no saved cameras)"];

    private void SaveCamera()
    {
        var camera = Renderer.Camera;

        // Saved pitch is positive upwards, as Source 2 Viewer stores it
        AppSettings.SaveCamera(camera.Location, -camera.Pitch, camera.Yaw);
        SavedCameras = null;
        Thread.WakeUi();
    }

    private void RestoreCamera(float[] values)
    {
        PlayerInput.SaveCameraForTransition();
        PlayerInput.Camera.SetLocationPitchYaw(new Vector3(values[0], values[1], values[2]), -values[3], values[4]);
    }

    private void CopyPosition()
    {
        var location = Renderer.Camera.Location;
        var angles = Renderer.Camera.GetQAngle();
        PendingClipboard = string.Create(CultureInfo.InvariantCulture, $"setpos {location.X:F6} {location.Y:F6} {location.Z:F6}; setang {angles.X:F6} {angles.Y:F6} {angles.Z:F6}");
        Thread.WakeUi();
    }

    /// <summary>Moves the camera to the position and angles of console setpos and setang commands.</summary>
    private void SetPositionFromText(string text)
    {
        Span<float> position = stackalloc float[3];
        Span<float> angles = stackalloc float[2];

        if (ReadCommand(text, "setpos", position) < 3)
        {
            Console.WriteLine("WorldView [Error]: Failed to find setpos in clipboard text.");
            return;
        }

        ReadCommand(text, "setang", angles);

        PlayerInput.SaveCameraForTransition(exitWalkMode: false);
        PlayerInput.Camera.SetLocation(new Vector3(position[0], position[1], position[2]));
        PlayerInput.Camera.SetFromQAngle(new Vector3(angles[0], angles[1], 0));
    }

    /// <summary>Reads the numbers after a console command or its _exact variant; returns how many were read.</summary>
    private static int ReadCommand(string text, string command, Span<float> values)
    {
        var start = text.IndexOf(command, StringComparison.Ordinal);

        if (start < 0)
        {
            values.Clear();
            return 0;
        }

        var arguments = text.AsSpan(start + command.Length);

        if (arguments.StartsWith("_exact", StringComparison.Ordinal))
        {
            arguments = arguments["_exact".Length..];
        }

        return ValueParsing.ParseFloatArray(arguments, values);
    }

    private void BuildExposure(Ui ui)
    {
        if (!Sidebar.SliderContinuous(ui, "Exposure", ExposureText, ref Exposure))
        {
            return;
        }

        var exposure = Exposure * 10;
        ExposureText = FormatExposure(exposure);

        // Auto exposure is turned off too, in case it slows things down while debugging
        Post(exposure, value =>
        {
            Renderer.Postprocess.CustomExposure = value;
            Renderer.Postprocess.State = Renderer.Postprocess.State with { ExposureSettings = Renderer.Postprocess.State.ExposureSettings with { AutoExposureEnabled = false } };
        });
    }

    private static string FormatExposure(float exposure) => exposure.ToString("0.00", CultureInfo.InvariantCulture);
}
