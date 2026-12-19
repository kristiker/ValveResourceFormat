#if DEBUG
using System.Globalization;
using System.Text.Json.Nodes;
using FastUi.Automation;
using ValveResourceFormat;
using ValveResourceFormat.IO;
using ValveResourceFormat.Particles;
using ValveResourceFormat.Renderer;
using ValveResourceFormat.Renderer.Particles;
using ValveResourceFormat.Renderer.SceneNodes;
using ValveResourceFormat.ResourceTypes;
using ValveResourceFormat.Utils;

namespace FastUi;

/// <summary>The particle systems of a scene as the automation tools list, spawn and change them, on the render thread.</summary>
internal abstract partial class SceneView
{
    private const int MaxControlPoint = 63;

    // Node ids for automation, given when a node is first described
    private readonly Dictionary<SceneNode, int> NodeIds = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<int, SceneNode> NodesById = [];

    // The systems spawn_particle added, the only ones set_particles removes
    private readonly HashSet<ParticleSceneNode> SpawnedParticles = new(ReferenceEqualityComparer.Instance);

    /// <summary>What get_particles lists, and the control points spawn_particle and set_particles set.</summary>
    public sealed record ParticleQuery(int? Entity, Vector3? Near, float Radius, int Limit, bool Tree);

    protected int IdOfNode(SceneNode node)
    {
        if (!NodeIds.TryGetValue(node, out var id))
        {
            id = NodeIds.Count + 1;
            NodeIds.Add(node, id);
            NodesById.Add(id, node);
        }

        return id;
    }

    /// <summary>The map entity an automation id names; views without entities have none.</summary>
    protected virtual EntityLump.Entity AutomationEntityById(int id) => throw new ToolException("This tab has no map entities.");

    private IEnumerable<SceneNode> AllNodes() => Renderer.Scenes.SelectMany(static scene => scene.AllNodes);

    public Task<JsonObject> AutomationGetParticles(ParticleQuery query) => AutomationOnRender(() =>
    {
        EntityLump.Entity? data = null;

        if (query.Entity is { } entity)
        {
            data = AutomationEntityById(entity);
        }

        var systems = new List<(ParticleSceneNode Node, Vector3 Position, float Distance)>();

        foreach (var node in AllNodes().OfType<ParticleSceneNode>())
        {
            if (data != null && !ReferenceEquals(node.EntityData, data))
            {
                continue;
            }

            var position = Vector3.Transform(node.Transform.Translation, node.Scene.ToViewerWorld);
            var distance = query.Near is { } near ? Vector3.Distance(position, near) : 0f;

            if (distance <= query.Radius || query.Near == null)
            {
                systems.Add((node, position, distance));
            }
        }

        systems.Sort(static (a, b) => a.Distance.CompareTo(b.Distance));

        var described = new JsonArray();

        foreach (var (node, position, _) in systems.Take(query.Limit))
        {
            described.Add((JsonNode)DescribeParticleSystem(node, position, query.Tree));
        }

        return new JsonObject { ["systems"] = described, ["total"] = systems.Count };
    });

    private JsonObject DescribeParticleSystem(ParticleSceneNode node, Vector3 position, bool tree)
    {
        var simulation = node.ParticleSimulation;
        var description = new JsonObject
        {
            ["name"] = node.Name ?? simulation.Name,
            ["node"] = IdOfNode(node),
            ["age"] = MathF.Round(simulation.RenderState.Age, 4),
            ["particles"] = CountParticles(simulation),
            ["position"] = AutomationVector(position),
            ["control_points"] = UsedControlPoints(simulation.RenderState),
        };

        if (AutomationEntityId(node.EntityData) is { } entity)
        {
            description["entity"] = entity;
        }

        if (!node.LayerEnabled || !node.Visible)
        {
            description["hidden"] = true;
        }

        if (node.IsPaused)
        {
            description["paused"] = true;
        }

        if (node.IsFinished)
        {
            description["finished"] = true;
        }

        var skipped = node.SkippedRendererClasses.Distinct().ToArray();

        if (skipped.Length > 0)
        {
            description["skipped_renderers"] = new JsonArray([.. skipped.Select(static name => (JsonNode)name)]);
        }

        if (tree)
        {
            description["tree"] = DescribeParticleTree(simulation, node.Scene.ToViewerWorld);
        }

        return description;
    }

    /// <summary>Control point positions by index; points above 0 still at zero are left out.</summary>
    private static JsonObject UsedControlPoints(ParticleSystemState state)
    {
        var points = new JsonObject { ["0"] = AutomationVector(state.GetControlPoint(0).Position) };

        for (var i = 1; i <= state.HighestControlPoint; i++)
        {
            var position = state.GetControlPoint(i).Position;

            if (position != Vector3.Zero)
            {
                points[i.ToString(CultureInfo.InvariantCulture)] = AutomationVector(position);
            }
        }

        return points;
    }

    private static int CountParticles(ParticleSystemSimulation simulation) => simulation.Particles.Count + simulation.Children.Sum(CountParticles);

    private static JsonObject DescribeParticleTree(ParticleSystemSimulation simulation, Matrix4x4 toViewerWorld)
    {
        var particles = simulation.Particles.Current;
        var description = new JsonObject
        {
            ["name"] = simulation.Name,
            ["particles"] = particles.Length,
            ["age"] = MathF.Round(simulation.RenderState.Age, 4),
        };

        if (simulation.IsFinished())
        {
            description["finished"] = true;
        }

        if (!particles.IsEmpty)
        {
            description["average"] = AverageParticle(particles, toViewerWorld);
        }

        if (simulation.Children.Count > 0)
        {
            var children = new JsonArray();

            foreach (var child in simulation.Children)
            {
                children.Add((JsonNode)DescribeParticleTree(child, toViewerWorld));
            }

            description["children"] = children;
        }

        return description;
    }

    private static JsonObject AverageParticle(ParticleSpan particles, Matrix4x4 toViewerWorld)
    {
        var color = Vector3.Zero;
        var alpha = 0f;
        var radius = 0f;
        var position = Vector3.Zero;

        for (var i = 0; i < particles.Length; i++)
        {
            color += particles.ReadVector(ParticleField.Color, i);
            alpha += particles.ReadFloat(ParticleField.Alpha, i);
            radius += particles.ReadFloat(ParticleField.Radius, i);
            position += particles.ReadVector(ParticleField.Position, i);
        }

        var count = particles.Length;

        return new JsonObject
        {
            ["color"] = AutomationVector(color / count),
            ["alpha"] = MathF.Round(alpha / count, 3),
            ["radius"] = MathF.Round(radius / count, 2),
            ["position"] = AutomationVector(Vector3.Transform(position / count, toViewerWorld)),
        };
    }

    /// <summary>Loads a particle system from the tab's files and adds it to the scene.</summary>
    public async Task<JsonObject> AutomationSpawnParticle(string path, Vector3 position, Vector3 angles, Dictionary<int, Vector3>? controlPoints, int? seed, bool loop, bool preview)
    {
        CheckControlPoints(controlPoints);

        // The loader adds the compiled suffix itself
        var fileName = path.EndsWith(GameFileLoader.CompiledFileSuffix, StringComparison.Ordinal) ? path[..^GameFileLoader.CompiledFileSuffix.Length] : path;

        // Read off the render thread, which would otherwise stop drawing for the whole read
        var resource = await Task.Run(() => Renderer.RendererContext.FileLoader.LoadFileCompiled(fileName)).ConfigureAwait(false);

        if (resource?.DataBlock is not ParticleSystem system)
        {
            throw new ToolException($"This tab could not load '{path}' as a particle system. get_log may say why.");
        }

        return await AutomationOnRender(() =>
        {
            var spawned = new ParticleSceneNode(Scene, system, preview: preview)
            {
                Name = path,
                Layers = [WorldLayer.Particles],
                Loop = loop,
                Transform = EntityTransformHelper.ToRigidTransformationMatrix(angles, position),
            };

            // The scene holds the preview model beside the system, so the model goes on the system's layer
            spawned.PreviewModel?.Layers = spawned.Layers;

            SetUpParticles(spawned, seed, controlPoints, restart: seed != null);
            Scene.Add(spawned, true);
            SpawnedParticles.Add(spawned);

            // The constructor added the preview model before it had a layer, so it copies the layer state of the system
            spawned.PreviewModel?.LayerEnabled = spawned.LayerEnabled;

            var reply = new JsonObject { ["node"] = IdOfNode(spawned) };
            var skipped = spawned.SkippedRendererClasses.Distinct().ToArray();

            if (skipped.Length > 0)
            {
                reply["skipped_renderers"] = new JsonArray([.. skipped.Select(static name => (JsonNode)name)]);
            }

            return reply;
        }).ConfigureAwait(false);
    }

    /// <summary>Changes, restarts or removes the given particle systems, or every one.</summary>
    /// <param name="seed">The seed to pin, -1 to unpin it, or null to keep the current one.</param>
    public Task<JsonObject> AutomationSetParticles(int[]? nodes, int? seed, Dictionary<int, Vector3>? controlPoints, bool? restart, bool remove) => AutomationOnRender(() =>
    {
        CheckControlPoints(controlPoints);

        var targets = new List<ParticleSceneNode>();

        if (nodes != null)
        {
            foreach (var id in nodes)
            {
                if (!NodesById.TryGetValue(id, out var found) || found is not ParticleSceneNode node || !found.Scene.AllNodes.Contains(found))
                {
                    throw new ToolException(string.Create(CultureInfo.InvariantCulture, $"Node {id} is not a particle system of this tab."));
                }

                targets.Add(node);
            }
        }
        else
        {
            targets.AddRange(AllNodes().OfType<ParticleSceneNode>());
        }

        var ids = new JsonArray();

        if (!remove)
        {
            foreach (var node in targets)
            {
                SetUpParticles(node, seed, controlPoints, restart ?? seed != null);
                ids.Add((JsonNode)IdOfNode(node));
            }

            return new JsonObject { ["nodes"] = ids };
        }

        var removed = new List<ParticleSceneNode>();

        foreach (var node in targets)
        {
            if (SpawnedParticles.Contains(node))
            {
                removed.Add(node);
            }
            else if (nodes != null)
            {
                throw new ToolException(string.Create(CultureInfo.InvariantCulture, $"spawn_particle did not add node {IdOfNode(node)}, so it cannot be removed."));
            }
        }

        Selection.Clear();

        foreach (var node in removed)
        {
            ids.Add((JsonNode)IdOfNode(node));
            SpawnedParticles.Remove(node);
            NodesById.Remove(NodeIds[node]);
            NodeIds.Remove(node);
            node.Scene.Remove(node, true);
            node.Delete();

            if (node.PreviewModel is { } previewModel && previewModel.Scene.Remove(previewModel, true))
            {
                previewModel.Delete();
            }
        }

        return new JsonObject { ["removed"] = ids };
    });

    private static void CheckControlPoints(Dictionary<int, Vector3>? controlPoints)
    {
        foreach (var index in controlPoints?.Keys ?? Enumerable.Empty<int>())
        {
            if (index is < 0 or > MaxControlPoint)
            {
                throw new ToolException(string.Create(CultureInfo.InvariantCulture, $"Control point {index} is out of the range 0 to {MaxControlPoint}."));
            }
        }
    }

    private static void SetUpParticles(ParticleSceneNode node, int? seed, Dictionary<int, Vector3>? controlPoints, bool restart)
    {
        if (seed != null)
        {
            node.ParticleSimulation.PinRandomSeed(seed == -1 ? null : seed);
        }

        foreach (var (index, position) in controlPoints ?? [])
        {
            node.GetControlPoint(index).Position = position;
        }

        if (restart)
        {
            node.Restart();
        }
    }
}
#endif
