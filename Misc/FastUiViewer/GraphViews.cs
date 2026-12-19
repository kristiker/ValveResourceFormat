using SkiaSharp;
using ValveKeyValue;
using ValvePak;
using ValveResourceFormat.Graphs;
using ValveResourceFormat.IO;
using ValveResourceFormat.ResourceTypes;

namespace FastUi;

/// <summary>AG1 animation graph, compiled or in the editor schema, with names resolved against its model.</summary>
internal sealed class AnimGraph1View(KVObject data, Package? package, string packagePath, Action wake) : GraphView(wake)
{
    private GameFileLoader? FileLoader;
    private AnimGraph1Builder? Builder;
    private bool DrawParameterWires;

    public override string TabName => "AG1 ANIMATION GRAPH";

    protected override void BuildDocument(GraphDocument document)
    {
        if (FileLoader == null)
        {
            FileLoader = new GameFileLoader(package, packagePath, new ConsoleLogger(nameof(GameFileLoader)));
            AppSettings.ApplyGameSearchPaths(FileLoader);
        }
        Builder ??= new AnimGraph1Builder(data, FileLoader);
        Builder.DrawParameterWires = DrawParameterWires;
        Builder.Build(document);
    }

    protected override bool HasParameterWireToggle => Builder?.HasParameterConsumers == true;

    protected override void SetDrawParameterWires(bool draw) => DrawParameterWires = draw;

    protected override void DisposeResources()
    {
        Builder?.Dispose();
        FileLoader?.Dispose();
    }
}

/// <summary>AG2 animation graph definition.</summary>
internal sealed class AnimGraph2View(KVObject data, Action wake) : GraphView(wake)
{
    private readonly NmGraphBuilder Builder = new(data);

    public override string TabName => "AG2 ANIMATION GRAPH";

    protected override void BuildDocument(GraphDocument document) => Builder.Build(document);

    protected override bool HasStateMachineToggle => true;

    protected override void SetDrawStateMachines(bool draw) => Builder.DrawStateMachines = draw;

    protected override bool HasParameterWireToggle => Builder.HasControlParameters;

    protected override void SetDrawParameterWires(bool draw) => Builder.DrawParameterWires = draw;
}

/// <summary>Pulse graph definition.</summary>
internal sealed class PulseGraphView(KVObject data, Action wake) : GraphView(wake)
{
    private readonly PulseGraphBuilder Builder = new(data);

    public override string TabName => "PULSE GRAPH";

    protected override void BuildDocument(GraphDocument document) => Builder.Build(document);
}

/// <summary>
/// The entity I/O graph of an entity lump and the child lumps its templates spawn: entities as nodes headed by their
/// Hammer editor icon, output to input connections as labeled wires.
/// </summary>
internal sealed class EntityIOGraphView(EntityLump? lump, Package? package, string packagePath, Action wake) : GraphView(wake)
{
    /// <summary>Entities to graph instead of those of a lump, such as all the entities of a loaded map.</summary>
    public IReadOnlyList<EntityLump.Entity>? Entities { get; init; }

    // Classes whose editor icon material is named after another class
    private static readonly Dictionary<string, string> IconAliases = new()
    {
        ["filter_multi"] = "filter_multiple",
        ["filter_activator_name"] = "filter_name",
        ["filter_activator_context"] = "filter_name",
        ["filter_activator_class"] = "filter_class",
        ["filter_activator_model"] = "filter_model",
        ["filter_damage_type"] = "filter_type",
        ["filter_activator_team"] = "filter_team",
        ["filter_activator_mass_greater"] = "filter_class",
        ["filter_activator_attribute_int"] = "filter_class",
        ["filter_enemy"] = "filter_class",
        ["filter_proximity"] = "filter_class",
        ["filter_los"] = "filter_class",
        ["filter_modifier"] = "filter_class",
        ["logic_activityevent"] = "logic_multicompare",
        ["logic_gamestate_report"] = "logic_case",
        ["logic_npc_counter_radius"] = "math_counter",
        ["logic_npc_counter_aabb"] = "math_counter",
        ["logic_npc_counter_obb"] = "math_counter",
    };

    /// <summary>Decoded editor icons by classname; classnames aliasing one material share an image.</summary>
    private readonly Dictionary<string, SKImage> Icons = [];
    private readonly Dictionary<(string Classname, int Size), AtlasImage> IconImages = [];
    private List<List<GraphNode>> Islands = [];
    private int EntityCount;
    private string IslandText = "Island: (all)";
    private GameFileLoader? FileLoader;

    public override string TabName => "ENTITY I/O GRAPH";

    protected override void BuildDocument(GraphDocument document)
    {
        if (FileLoader == null)
        {
            FileLoader = new GameFileLoader(package, packagePath, new ConsoleLogger(nameof(GameFileLoader)));
            AppSettings.ApplyGameSearchPaths(FileLoader);
        }
        var entities = CollectEntities(FileLoader);
        EntityCount = entities.Count;
        EntityIOGraphBuilder.Build(document, entities);

        document.Legend.AddRange(
        [
            new("Output", EntityIOGraphBuilder.OutputHue, GraphLegendKind.Wire),
            new("Input", EntityIOGraphBuilder.InputHue, GraphLegendKind.Wire),
            new("Template spawn", EntityIOGraphBuilder.TemplateSpawnHue, GraphLegendKind.DashedWire),
        ]);
        document.Legend.AddRange(EntityClassHues.Legend(entities.Select(entity => entity.GetStringProperty("classname") ?? "unknown")));
        document.Legend.AddRange(
        [
            new("Special target", EntityIOGraphBuilder.SpecialTargetHue),
            new("Unresolved target", EntityIOGraphBuilder.UnresolvedTargetHue),
        ]);

        Islands = document.GetComponents();
        Islands.Sort(static (a, b) => b.Count.CompareTo(a.Count));

        LoadIcons(document, FileLoader);

        // Icons widen their nodes, so lay out once the node content is final
        document.LayoutNodesPacked();
    }

    // A lump opened on its own still references entities of its child lumps, so resolve targets across the whole tree
    private List<EntityLump.Entity> CollectEntities(GameFileLoader fileLoader)
    {
        if (Entities != null)
        {
            return [.. Entities];
        }

        try
        {
            return [.. EntityLumpTraversal.EnumerateEntities(lump!, fileLoader, Matrix4x4.Identity).Select(traversed => traversed.Entity)];
        }
        catch (Exception e) when (e is IOException or InvalidDataException or NotSupportedException)
        {
            return lump!.GetEntities();
        }
    }

    private void LoadIcons(GraphDocument document, GameFileLoader fileLoader)
    {
        var byMaterial = new Dictionary<string, SKImage?>();

        foreach (var node in document.Nodes)
        {
            if (node.Tag is not EntityLump.Entity entity || entity.GetNonEmptyStringProperty("classname") is not { } classname)
            {
                continue;
            }

            if (!Icons.TryGetValue(classname, out _))
            {
                var material = IconAliases.GetValueOrDefault(classname, classname);

                if (!byMaterial.TryGetValue(material, out var image))
                {
                    image = LoadIcon(fileLoader, material);
                    byMaterial.Add(material, image);
                }

                if (image == null)
                {
                    continue;
                }

                Icons.Add(classname, image);
            }

            node.IconKey = classname;
        }
    }

    private static SKImage? LoadIcon(GameFileLoader fileLoader, string name)
    {
        try
        {
            if (fileLoader.LoadFileCompiled($"materials/editor/{name}.vmat")?.DataBlock is not Material material)
            {
                return null;
            }

            if (!material.TextureParams.TryGetValue("g_tColor", out var texturePath))
            {
                texturePath = material.TextureParams.Values.FirstOrDefault();
            }

            if (texturePath == null || fileLoader.LoadFileCompiled(texturePath)?.DataBlock is not Texture texture)
            {
                return null;
            }

            using var bitmap = texture.GenerateBitmap();
            return SKImage.FromBitmap(bitmap);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or NotSupportedException or NotImplementedException)
        {
            return null;
        }
    }

    protected override bool TryGetIcon(GlyphAtlas atlas, string key, int size, out AtlasImage image)
    {
        if (IconImages.TryGetValue((key, size), out image))
        {
            return true;
        }

        if (!Icons.TryGetValue(key, out var icon))
        {
            return false;
        }

        image = atlas.AddImage(size, size, Rasterize(icon, size));
        IconImages.Add((key, size), image);
        return true;
    }

    /// <summary>Scales an icon into a square of <paramref name="size"/> pixels, as premultiplied RGBA.</summary>
    private static unsafe byte[] Rasterize(SKImage icon, int size)
    {
        var info = new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Premul);
        var pixels = new byte[info.BytesSize];

        fixed (byte* data = pixels)
        {
            using var surface = SKSurface.Create(info, (nint)data, info.RowBytes);
            surface.Canvas.DrawImage(icon, new SKRect(0, 0, size, size), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            surface.Canvas.Flush();
        }

        return pixels;
    }

    protected override List<string> BuildStatsLines(int islandCount)
    {
        var lines = base.BuildStatsLines(islandCount);
        lines.Insert(0, Count(EntityCount, "entity", "entities"));
        lines.Add(IslandText);
        return lines;
    }

    protected override bool HasMultipleIslands => Islands.Count > 1;

    protected override void FocusIslandOf(GraphNode node)
    {
        base.FocusIslandOf(node);

        var island = Islands.Find(island => island.Contains(node));
        IslandText = island != null ? "Island: " + IslandLabel(island) : "Island: (all)";
        RefreshStats();
    }

    protected override void ShowAllIslands()
    {
        base.ShowAllIslands();
        IslandText = "Island: (all)";
        RefreshStats();
    }

    private static string IslandLabel(List<GraphNode> island)
    {
        var best = island.MaxBy(node => node.Inputs.Count + node.Outputs.Count)!;
        return $"{best.Title} ({Count(island.Count, "node", "nodes")})";
    }

    protected override void DisposeResources()
    {
        foreach (var icon in Icons.Values.Distinct())
        {
            icon.Dispose();
        }

        Icons.Clear();
        FileLoader?.Dispose();
    }
}
