using ValveKeyValue;
using ValvePak;
using ValveResourceFormat;
using ValveResourceFormat.Blocks;
using ValveResourceFormat.IO;
using ValveResourceFormat.NavMesh;
using ValveResourceFormat.Serialization.KeyValues;
using ValveResourceFormat.Renderer;
using ValveResourceFormat.Renderer.Editor.Collision;
using ValveResourceFormat.Renderer.SceneEnvironment;
using ValveResourceFormat.Renderer.SceneNodes;
using ValveResourceFormat.Renderer.World;
using ValveResourceFormat.ResourceTypes;
using ValveResourceFormat.ResourceTypes.GenericData.CS2;

namespace FastUi;

/// <summary>A single mesh.</summary>
internal sealed class MeshView(RenderThread thread, Package? package, string packagePath, Mesh mesh) : SceneView(thread, package, packagePath)
{
    public override string TabName => "MESH";

    protected override void LoadScene(GameFileLoader fileLoader) => Scene.Add(new MeshSceneNode(Scene, mesh, 0), false);
}

/// <summary>A sky material drawn as the background, with nothing culled in.</summary>
internal sealed class SkyboxView(RenderThread thread, Package? package, string packagePath, Resource resource) : SceneView(thread, package, packagePath)
{
    public override string TabName => "SKYBOX";

    protected override bool ShowsSceneControls => false;

    protected override bool UsesDefaultLighting => false;

    protected override void LoadScene(GameFileLoader fileLoader)
    {
        Renderer.LockedCullFrustum = Frustum.CreateEmpty();
        Renderer.Skybox2D = new SceneSkybox2D(Renderer.RendererContext.MaterialLoader.LoadMaterial(resource));
    }
}

/// <summary>Collision of a physics file, simulated against a ground plane unless it belongs to a map.</summary>
internal sealed class PhysicsView(RenderThread thread, Package? package, string packagePath, PhysAggregateData physics, string fileName) : SceneView(thread, package, packagePath)
{
    public override string TabName => "PHYSICS";

    protected override void LoadScene(GameFileLoader fileLoader)
    {
        var isMapPhysics = Path.GetFileNameWithoutExtension(fileName).Equals("world_physics", StringComparison.OrdinalIgnoreCase);
        AddPhysics(physics, show: true, isMapPhysics);
    }
}

/// <summary>The geometry of one world node, without the world's entities.</summary>
internal sealed class WorldNodeView(RenderThread thread, Package? package, string packagePath, WorldNode node, ResourceExtRefList? references) : SceneView(thread, package, packagePath)
{
    public override string TabName => "WORLD NODE";

    protected override void LoadScene(GameFileLoader fileLoader)
    {
        var lighting = Scene.LightingInfo;

        // The default cubemap looks wrong on map geometry, so it keeps the flat reflection
        foreach (var envMap in lighting.EnvMaps)
        {
            envMap.EnvMapTexture.Delete();
        }

        lighting.EnvMaps.Clear();
        lighting.UseSceneBoundsForSunLightFrustum = false;
        lighting.SunLightShadowCoverageScale = 2f;
        Scene.PostProcessInfo.AddPostProcessVolume(new ScenePostProcessVolume(Scene) { HasBloom = true, IsMaster = true });

        new WorldNodeLoader(Renderer.RendererContext, node, references).Load(Scene);
    }
}

/// <summary>The models a smart prop places, including the choices of its groups.</summary>
internal sealed class SmartPropView(RenderThread thread, Package? package, string packagePath, SmartProp smartProp) : SceneView(thread, package, packagePath)
{
    public override string TabName => "SMART PROP";

    protected override void LoadScene(GameFileLoader fileLoader)
    {
        foreach (var child in smartProp.Data.Root.GetArray("m_Children"))
        {
            switch (child.GetStringProperty("_class"))
            {
                case "CSmartPropElement_Model":
                    AddModel(fileLoader, child);
                    break;

                case "CSmartPropElement_Group":
                case "CSmartPropElement_PickOne":
                    foreach (var choice in child.GetArray("m_Children"))
                    {
                        if (choice.GetStringProperty("_class") == "CSmartPropElement_Model")
                        {
                            AddModel(fileLoader, choice);
                        }
                    }

                    break;
            }
        }
    }

    private void AddModel(GameFileLoader fileLoader, KVObject element)
    {
        if (fileLoader.LoadFileCompiled(element.GetStringProperty("m_sModelName"))?.DataBlock is Model model)
        {
            Scene.Add(new ModelSceneNode(Scene, model), true);
        }
    }
}

/// <summary>A map's visibility clusters drawn as wireframe.</summary>
internal sealed class VisibilityView(RenderThread thread, Package? package, string packagePath, IWorldVisibility visibility) : SceneView(thread, package, packagePath)
{
    public override string TabName => "VISIBILITY";

    protected override bool UsesDefaultLighting => false;

    protected override bool HasWireframeControl => false;

    protected override bool HasDisplayControls => false;

    protected override void LoadScene(GameFileLoader fileLoader)
    {
        Scene.Add(new VisibilitySceneNode(Scene, visibility) { Layers = [WorldLayer.VisibilityClusters] }, false);
    }
}

/// <summary>The baked bomb damage of each bombsite, with only the first shown at first so they do not overlap.</summary>
internal sealed class BombDamageView(RenderThread thread, Package? package, string packagePath, BombDamage bombDamage) : SceneView(thread, package, packagePath)
{
    public override string TabName => "BOMB DAMAGE";

    protected override bool UsesDefaultLighting => false;

    protected override bool HasWireframeControl => false;

    protected override bool HasDisplayControls => false;

    protected override void LoadScene(GameFileLoader fileLoader)
    {
        CS2BombDamageSceneNode.AddBakedBombDamageToScene(bombDamage, Scene);
        ListLayers(static (_, index) => index == 0, foldGroups: false);
    }

    protected override void BuildSceneSidebar(Ui ui) => BuildLayers(ui, "Bombsites");
}

/// <summary>A navigation mesh, with its layers listed.</summary>
internal sealed class NavMeshView(RenderThread thread, Package? package, string packagePath, NavMeshFile navMesh) : SceneView(thread, package, packagePath)
{
    public override string TabName => "NAV MESH";

    protected override bool UsesDefaultLighting => false;

    protected override bool HasWireframeControl => false;

    protected override bool HasDisplayControls => false;

    protected override void LoadScene(GameFileLoader fileLoader)
    {
        NavMeshSceneNode.AddNavNodesToScene(navMesh, Scene, NavHullNames.Read(fileLoader, navMesh.GenerationParams?.HullPresetName));
        ListLayers(static (_, _) => true, foldGroups: false);
    }

    protected override void BuildSceneSidebar(Ui ui) => BuildLayers(ui, "Navigation Layers");
}

/// <summary>A navigation space, with only its first layer shown at first.</summary>
internal sealed class NavSpaceView(RenderThread thread, Package? package, string packagePath, NavSpaceFile navSpace) : SceneView(thread, package, packagePath)
{
    public override string TabName => "NAV SPACE";

    protected override bool UsesDefaultLighting => false;

    protected override bool HasWireframeControl => false;

    protected override bool HasDisplayControls => false;

    protected override void LoadScene(GameFileLoader fileLoader)
    {
        NavSpaceSceneNode.AddToScene(navSpace, Scene);
        ListLayers(static (_, index) => index == 0, foldGroups: false);
    }

    protected override void BuildSceneSidebar(Ui ui) => BuildLayers(ui, "Navigation Layers");
}
