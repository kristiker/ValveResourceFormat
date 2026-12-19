using ValvePak;
using ValveResourceFormat;
using ValveResourceFormat.Blocks;
using ValveResourceFormat.IO;
using ValveResourceFormat.Renderer;
using ValveResourceFormat.Renderer.Editor.Collision;
using ValveResourceFormat.Renderer.SceneNodes;
using ValveResourceFormat.Renderer.World;
using ValveResourceFormat.ResourceTypes;

namespace FastUi;

/// <summary>A model with its meshes, or its physics hulls when it has no meshes.</summary>
internal sealed class ModelView(RenderThread thread, Package package, string packagePath, Model model) : SceneView(thread, package, packagePath)
{
    public override string TabName => "MODEL";

    protected override void LoadScene(GameFileLoader fileLoader)
    {
        var node = new ModelSceneNode(Scene, model);
        Scene.Add(node, true);

        if (node.RenderableMeshes.Count > 0 || model.GetEmbeddedPhys() is not { } physics)
        {
            return;
        }

        foreach (var physicsNode in PhysSceneNode.Create(Scene, physics, null))
        {
            physicsNode.Enabled = true;
            physicsNode.IsTranslucentRenderMode = false;
            Scene.Add(physicsNode, false);
        }
    }
}

/// <summary>A single mesh.</summary>
internal sealed class MeshView(RenderThread thread, Package package, string packagePath, Mesh mesh) : SceneView(thread, package, packagePath)
{
    public override string TabName => "MESH";

    protected override void LoadScene(GameFileLoader fileLoader) => Scene.Add(new MeshSceneNode(Scene, mesh, 0), false);
}

/// <summary>A particle system playing in place.</summary>
internal sealed class ParticleView(RenderThread thread, Package package, string packagePath, ParticleSystem system) : SceneView(thread, package, packagePath)
{
    public override string TabName => "PARTICLE";

    protected override void LoadScene(GameFileLoader fileLoader)
    {
        var node = new ParticleSceneNode(Scene, system, null, preview: true);
        Scene.Add(node, true);

        // Simulate a moment so the bounds cover emitted particles before framing
        Scene.Update(new Scene.UpdateContext
        {
            Camera = Renderer.Camera,
            TextRenderer = null!,
            Timestep = 0.1f,
        });
    }
}

/// <summary>A material on a preview quad lit by the default sky.</summary>
internal sealed class MaterialView(RenderThread thread, Package package, string packagePath, Resource resource) : SceneView(thread, package, packagePath)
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

/// <summary>A world with its entities, from a world resource or the world a map points to.</summary>
internal sealed class WorldView(RenderThread thread, Package package, string packagePath, Resource resource) : SceneView(thread, package, packagePath)
{
    private WorldLoader? World;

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
        World = new WorldLoader(world, Scene, Renderer.EntitySystem);
        World.Load(references);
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
}
