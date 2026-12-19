using ValvePak;
using ValveResourceFormat;
using ValveResourceFormat.Blocks;
using ValveResourceFormat.IO;
using ValveResourceFormat.Renderer;
using ValveResourceFormat.Renderer.Editor.Entities;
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
    private sealed record Choices(Toggle[] Toggles, bool[] Values, WorldLayer[] Layers, string[] LayerLabels, float[] LayerIndents, bool[] LayersEnabled, string[] Cameras);

    private WorldLoader? World;
    private volatile Choices? Loaded;
    private int Camera;
    private bool CameraOpen;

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

        // Layers that have no nodes yet, such as particles spawned later, are not listed and stay enabled
        var layers = Scene.AllNodes.SelectMany(static node => node.Layers).Where(static layer => !layer.IsInternal).Distinct().ToList();

        if (layers.Count > 0)
        {
            layers.Add(HammerEntityVisuals.HelpersLayer);
        }

        var listed = layers.Distinct().OrderBy(static layer => layer.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        var enabled = listed.Select(World.DefaultEnabledLayers.Contains).ToArray();
        ApplyLayers(listed, enabled);

        var shown = Toggles.Where(toggle => toggle.Shown(Renderer)).ToArray();

        Loaded = new Choices(
            shown,
            [.. shown.Select(toggle => toggle.Get(Renderer))],
            listed,
            [.. listed.Select(static layer => layer.Name[(layer.Name.LastIndexOf('/') + 1)..])],
            [.. listed.Select(static layer => layer.Name.Count(static c => c == '/') * 16f)],
            enabled,
            ["Set view to camera\u2026", .. World.CameraNames]);
    }

    private void ApplyLayers(WorldLayer[] layers, bool[] enabled)
    {
        foreach (var scene in Renderer.Scenes)
        {
            for (var i = 0; i < layers.Length; i++)
            {
                scene.SetLayersEnabled([layers[i]], enabled[i]);
            }
        }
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

        if (choices.Layers.Length == 0)
        {
            return;
        }

        using (Sidebar.Section(ui, "WORLD LAYERS"))
        {
            for (var i = 0; i < choices.Layers.Length; i++)
            {
                using var id = ui.PushId(i);
                using var row = ui.Node().ExpandWidth().PaddingLeft(choices.LayerIndents[i]).Enter();

                if (Sidebar.Checkbox(ui, choices.LayerLabels[i], ref choices.LayersEnabled[i]))
                {
                    var layers = choices.Layers;
                    var enabled = (bool[])choices.LayersEnabled.Clone();
                    Post(() => ApplyLayers(layers, enabled));
                }
            }
        }
    }
}
