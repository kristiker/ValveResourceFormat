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

/// <summary>A material on a preview quad lit by the default sky.</summary>
internal sealed class MaterialView(RenderThread thread, Package? package, string packagePath, Resource resource) : SceneView(thread, package, packagePath)
{
    private const float QuadSize = 32;

    public override string TabName => "MATERIAL";

    protected override void LoadScene(GameFileLoader fileLoader)
    {
        var material = Renderer.RendererContext.MaterialLoader.LoadMaterial(resource);
        material.Shader.EnsureLoaded();
        material.IsOverlay = false;

        var quad = MeshSceneNode.CreateMaterialPreviewQuad(Scene, material, new Vector2(QuadSize));
        quad.Transform *= Matrix4x4.CreateRotationY(float.DegreesToRadians(90f)) * Matrix4x4.CreateRotationX(float.DegreesToRadians(90f));
        Scene.Add(quad, false);
    }

    protected override bool ShowsSceneControls => false;

    protected override void PlaceCamera(Camera camera) => camera.FrameObjectFromAngle(Vector3.Zero, 0, QuadSize, QuadSize, float.DegreesToRadians(180f), 0);
}

/// <summary>A sky material drawn as the background, with nothing culled in.</summary>
internal sealed class SkyboxView(RenderThread thread, Package? package, string packagePath, Resource resource) : SceneView(thread, package, packagePath)
{
    public override string TabName => "SKYBOX";

    protected override bool ShowsSceneControls => false;

    protected override void LoadScene(GameFileLoader fileLoader)
    {
        Renderer.LockedCullFrustum = Frustum.CreateEmpty();
        Renderer.Skybox2D = new SceneSkybox2D(Renderer.RendererContext.MaterialLoader.LoadMaterial(resource));
    }
}

/// <summary>A physics file's collision, simulated against a ground plane unless it is a map's.</summary>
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

    protected override void LoadScene(GameFileLoader fileLoader) => new WorldNodeLoader(Renderer.RendererContext, node, references).Load(Scene);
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

    protected override void LoadScene(GameFileLoader fileLoader)
    {
        Scene.Add(new VisibilitySceneNode(Scene, visibility) { Layers = [WorldLayer.VisibilityClusters] }, false);
    }
}

/// <summary>The baked bomb damage of each bombsite, with only the first shown at first so they do not overlap.</summary>
internal sealed class BombDamageView(RenderThread thread, Package? package, string packagePath, BombDamage bombDamage) : SceneView(thread, package, packagePath)
{
    public override string TabName => "BOMB DAMAGE";

    protected override void LoadScene(GameFileLoader fileLoader)
    {
        CS2BombDamageSceneNode.AddBakedBombDamageToScene(bombDamage, Scene);
        ListLayers(static (_, index) => index == 0);
    }

    protected override void BuildSceneSidebar(Ui ui) => BuildLayers(ui, "BOMBSITES");
}

/// <summary>A navigation mesh, with its layers listed.</summary>
internal sealed class NavMeshView(RenderThread thread, Package? package, string packagePath, NavMeshFile navMesh) : SceneView(thread, package, packagePath)
{
    public override string TabName => "NAV MESH";

    protected override void LoadScene(GameFileLoader fileLoader)
    {
        NavMeshSceneNode.AddNavNodesToScene(navMesh, Scene, NavHullNames.Read(fileLoader, navMesh.GenerationParams?.HullPresetName));
        ListLayers(static (_, _) => true);
    }

    protected override void BuildSceneSidebar(Ui ui) => BuildLayers(ui, "NAVIGATION LAYERS");
}

/// <summary>A navigation space, with only its first layer shown at first.</summary>
internal sealed class NavSpaceView(RenderThread thread, Package? package, string packagePath, NavSpaceFile navSpace) : SceneView(thread, package, packagePath)
{
    public override string TabName => "NAV SPACE";

    protected override void LoadScene(GameFileLoader fileLoader)
    {
        NavSpaceSceneNode.AddToScene(navSpace, Scene);
        ListLayers(static (_, index) => index == 0);
    }

    protected override void BuildSceneSidebar(Ui ui) => BuildLayers(ui, "NAVIGATION LAYERS");
}
