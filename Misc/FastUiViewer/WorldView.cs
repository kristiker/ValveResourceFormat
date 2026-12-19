using System.Globalization;
using ValvePak;
using ValveResourceFormat;
using ValveResourceFormat.Blocks;
using ValveResourceFormat.IO;
using ValveResourceFormat.Renderer;
using ValveResourceFormat.Renderer.Editor.Entities;
using ValveResourceFormat.Renderer.Input;
using ValveResourceFormat.Renderer.World;
using ValveResourceFormat.ResourceTypes;

namespace FastUi;

/// <summary>
/// A world with its entities, from a world resource or the world a map points to, with Source 2 Viewer's world
/// layers, map cameras and world rendering switches.
/// </summary>
internal sealed class WorldView(RenderThread thread, Package? package, string packagePath, Resource resource) : SceneView(thread, package, packagePath)
{
    /// <summary>A switch of the World section, read and written on the render thread.</summary>
    private sealed record Toggle(string Label, Func<Renderer, bool> Get, Action<Renderer, bool> Set, Func<Renderer, bool> Shown);

    private static readonly Toggle[] Toggles =
    [
        new("Show Skybox", static r => r.Settings.ShowSkybox, static (r, v) => r.Settings.ShowSkybox = v, static r => r.HasSky),
        new("Show Fog", static r => r.Settings.FogEnabled, static (r, v) => r.Settings.FogEnabled = v, static _ => true),
        new("Show Volumetric Fog", static r => r.Settings.VolumetricFogEnabled, static (r, v) => r.Settings.VolumetricFogEnabled = v, static _ => true),
        new("Color Correction", static r => r.Postprocess.ColorCorrectionEnabled, static (r, v) => r.Postprocess.ColorCorrectionEnabled = v, static _ => true),
        new("PVS Culling", static r => r.Settings.EnablePvsCulling, static (r, v) => r.Settings.EnablePvsCulling = v, static r => r.Scene.VoxelVisibility != null),
        new("Visibility Boxes", static r => r.Settings.EnableVisBoxCulling, static (r, v) => r.Settings.EnableVisBoxCulling = v, static r => r.Scenes.Any(static scene => scene.VisibilityBoxes.Count > 0)),
        new("GPU Culling", static r => r.Settings.EnableIndirectDraws, static (r, v) => r.Settings.EnableIndirectDraws = v, static _ => true),
        new("GPU Occlusion Culling", static r => r.Settings.EnableOcclusionCulling, static (r, v) => r.Settings.EnableOcclusionCulling = v, static _ => true),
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
    private float Exposure;
    private volatile string ExposureText = string.Empty;

    protected override bool HasOcclusionDebug => true;

    public override string TabName => resource.ResourceType == ResourceType.Map ? "MAP" : "WORLD";

    protected override void LoadScene(GameFileLoader fileLoader)
    {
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
        };
        World.Load(references);
        SpawnPlayer(fileLoader);

        // Showing helpers also decides what a selected entity shows, so it is listed even while nothing needs it
        ListLayers((layer, _) => World.DefaultEnabledLayers.Contains(layer), HammerEntityVisuals.HelpersLayer);
        ListToolsVisibility();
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
        var mapName = Path.GetFileName(World!.MapName);
        var isKzMap = KzMapPrefixes.Any(prefix => mapName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        var movement = PlayerInput.PlayerMovement;

        movement.AutoBunnyHop = isKzMap;
        movement.CompactHull = fileLoader.GameInfo.Game is Game.Hlvr or Game.Steamtours or Game.Vr;
        movement.AirAccelerate = isKzMap ? PlayerMovement.AirAccelerateMovementMaps : PlayerMovement.AirAccelerateCompetitive;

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
            var request = playing ? SimulationState.Paused : SimulationState.Playing;
            Post(() => ApplySimulation(request));
        }

        if (Simulation != SimulationState.Stopped && ToolbarIcon(ui, "RendererStop"))
        {
            Post(() => ApplySimulation(SimulationState.Stopped));
        }

        if (ToolbarIcon(ui, "RendererWalk", Walking))
        {
            var walk = !Walking;
            Post(() => PlayerInput.SetWalkMode(walk));
        }

        if (Simulation != SimulationState.Stopped)
        {
            ui.Text(playing ? "PLAY MODE" : "PLAY MODE (PAUSED)").TextColor(PlayModeColor);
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

    private static readonly uint PlayModeColor = Rgba.Hex(0x5ADC5A);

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

    protected override void PlaceCamera(Camera camera)
    {
        if (World?.SpawnCameraMatrix is { } spawn)
        {
            camera.SetFromTransformMatrix(spawn);
            return;
        }

        base.PlaceCamera(camera);
    }

    protected override void BuildSceneSidebar(Ui ui)
    {
        if (Loaded is not { } choices)
        {
            return;
        }

        if (choices.Cameras.Length > 1)
        {
            using var section = Sidebar.Section(ui, "CAMERA");

            if (Sidebar.Dropdown(ui, "Map Camera", choices.Cameras, ref Camera, ref CameraOpen) && Camera > 0)
            {
                var matrix = World!.CameraMatrices[Camera - 1];
                Post(() => SetCamera(matrix));
            }
        }

        using (Sidebar.Section(ui, "WORLD"))
        {
            BuildExposure(ui);

            for (var i = 0; i < choices.Toggles.Length; i++)
            {
                using var id = ui.PushId(i);

                if (Sidebar.Checkbox(ui, choices.Toggles[i].Label, ref choices.Values[i]))
                {
                    var toggle = choices.Toggles[i];
                    var value = choices.Values[i];
                    Post(() => toggle.Set(Renderer, value));
                }
            }
        }

        BuildLayers(ui, "WORLD LAYERS");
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
        Post(() =>
        {
            Renderer.Postprocess.CustomExposure = exposure;
            Renderer.Postprocess.State = Renderer.Postprocess.State with { ExposureSettings = Renderer.Postprocess.State.ExposureSettings with { AutoExposureEnabled = false } };
        });
    }

    private static string FormatExposure(float exposure) => exposure.ToString("0.00", CultureInfo.InvariantCulture);
}
