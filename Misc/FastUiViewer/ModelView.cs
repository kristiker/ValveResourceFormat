using System.Globalization;
using ValvePak;
using ValveResourceFormat.IO;
using ValveResourceFormat.Renderer.Editor.Picking;
using ValveResourceFormat.Renderer.SceneNodes;
using ValveResourceFormat.ResourceTypes;
using ValveResourceFormat.ResourceTypes.ModelAnimation;
using ValveResourceFormat.ResourceTypes.ModelData;
using ValveResourceFormat.Serialization.KeyValues;

namespace FastUi;

/// <summary>
/// A model with its meshes, or its physics hulls when it has no meshes, with Source 2 Viewer's animation, level of
/// detail, mesh group, material group and skeleton controls.
/// </summary>
internal sealed partial class ModelView(RenderThread thread, Package? package, string packagePath, Model model) : SceneView(thread, package, packagePath)
{
    /// <summary>Choices for the sidebar, built on the render thread once the model is loaded.</summary>
    private sealed record Choices(
        string[] Animations,
        bool[] AnimationHeaders,
        string?[] AnimationNames,
        GraphSession?[] AnimationGraphs,
        string[] Lods,
        BodyGroupSelection[] BodyGroups,
        string[] MeshGroups,
        bool[] ActiveMeshGroups,
        string[] MaterialGroups,
        int ActiveMaterialGroup,
        bool HasSkeleton,
        string[] Attachments,
        bool[] AttachmentsShown,
        string[] HitboxSets,
        bool HasParticles,
        RangeControl[] PoseParameters,
        RangeControl[] FlexControllers);

    /// <summary>A pose parameter or flex controller slider, with the value text rebuilt only when it changes.</summary>
    private sealed class RangeControl(string name, float min, float max, float value)
    {
        public string Name { get; } = name;
        public RangeValue Range { get; } = new(min, max, value);
    }

    /// <summary>A body group with more than one choice, shown as a dropdown of its choices.</summary>
    private sealed class BodyGroupSelection(string name, string[] texts, string[] meshGroups, int selected)
    {
        public string Name { get; } = name;
        public string[] Texts { get; } = texts;
        public string[] MeshGroups { get; } = meshGroups;
        public int Selected = selected;
        public bool Open;
    }

    private volatile Choices? Loaded;

    /// <summary>Opens a mesh picked with Ctrl+double-click.</summary>
    public Action<string>? OpenFile { get; init; }

    // Mesh name picked on the render thread, opened by the UI thread
    private volatile string? PendingOpen;
    private ModelSceneNode? Node;
    private SkeletonSceneNode? Skeleton;

    // Sidebar state on the UI thread
    private int Animation;
    private bool AnimationOpen;
    private bool Autoplay = true;
    private float Speed = 1;
    private float Position;
    private string[] FrameTexts = [];
    private int Lod;
    private bool LodOpen;
    private int MaterialGroup;
    private bool MaterialGroupOpen;
    private bool ShowSkeleton;
    private bool ShowAttachments;
    private bool ShowParticles = true;
    private int HitboxSet;
    private bool HitboxSetOpen;
    private bool Additive;
    private HitboxSetSceneNode? Hitboxes;
    private List<ParticleSceneNode> Particles = [];

    // Whether the playing animation can be applied additively, published by the render thread
    private volatile bool AdditiveAvailable;

    // Playback published by the render thread each frame
    private volatile int CurrentFrame;
    private volatile int CycleFrames;

    public override string TabName => "MODEL";

    // Models with more than one physics file are not known, so the first is used
    private PhysAggregateData? FindPhysics(GameFileLoader fileLoader)
    {
        if (model.GetEmbeddedPhys() is { } embedded)
        {
            return embedded;
        }

        var referenced = model.GetReferencedPhysNames().FirstOrDefault();

        if (referenced == null)
        {
            return null;
        }

        return fileLoader.LoadFileCompiled(referenced)?.DataBlock as PhysAggregateData;
    }

    // Animation graph tabs, built on the render thread and taken once by the file view
    private volatile List<ContentTab>? LateTabs;

    public override List<ContentTab>? TakeLateTabs() => Interlocked.Exchange(ref LateTabs, null);

    /// <summary>A graph tab for each animation graph the model binds, AG2 through its refs and AG1 through its keyvalues.</summary>
    private List<ContentTab> CreateAnimGraphTabs(GameFileLoader fileLoader)
    {
        var paths = new List<string>();

        void AddPath(string? path)
        {
            if (!string.IsNullOrEmpty(path) && !paths.Contains(path))
            {
                paths.Add(path);
            }
        }

        if (model.Data.GetArray("m_animGraph2Refs") is { } graphRefs)
        {
            foreach (var graphRef in graphRefs)
            {
                AddPath(graphRef.GetStringProperty("m_hGraph"));
            }
        }

        if (model.Data.ContainsKey("m_refAnimGraph"))
        {
            AddPath(model.Data.GetStringProperty("m_refAnimGraph"));
        }

        AddPath(model.KeyValues.GetStringProperty("anim_graph_resource"));

        var tabs = new List<ContentTab>();

        foreach (var path in paths)
        {
            GraphView graph;
            string baseName;

            switch (fileLoader.LoadFileCompiled(path)?.DataBlock)
            {
                case AnimGraph ag1:
                    graph = new AnimGraph1View(ag1.Data, Package, PackagePath, Thread.WakeUi);
                    baseName = "AG1 ANIMATION GRAPH";
                    break;
                case BinaryKV3 ag2:
                    graph = new AnimGraph2View(ag2.Data, Thread.WakeUi);
                    baseName = "AG2 ANIMATION GRAPH";
                    break;
                default:
                    continue;
            }

            var name = paths.Count > 1 ? $"{baseName} ({Path.GetFileNameWithoutExtension(path)})" : baseName;
            tabs.Add(new ContentTab(name, null) { Viewer = graph });
        }

        return tabs;
    }

    protected override void LoadScene(GameFileLoader fileLoader)
    {
        InitializeSoundPlayer();

        Node = new ModelSceneNode(Scene, model);
        Scene.Add(Node, true);
        LateTabs = CreateAnimGraphTabs(fileLoader);

        if (FindPhysics(fileLoader) is { } physics)
        {
            AddPhysics(physics, show: Node.RenderableMeshes.Count == 0);
        }

        var hasSkeleton = model.Skeleton.Bones.Length > 0;

        if (hasSkeleton)
        {
            Skeleton = new SkeletonSceneNode(Scene, Node.AnimationController.Pose, model.Skeleton, model.Attachments);
            Scene.Add(Skeleton, true);
        }

        if (hasSkeleton && model.HitboxSets is { Count: > 0 })
        {
            Hitboxes = new HitboxSetSceneNode(Scene, Node.AnimationController, model.HitboxSets);
            Scene.Add(Hitboxes, true);
        }

        Particles = [.. ParticleSceneNode.CreateModelParticles(Scene, model, Node)];

        foreach (var particleNode in Particles)
        {
            Scene.Add(particleNode, true);
        }

        var attachments = model.Attachments.Keys.ToArray();
        Skeleton?.SelectedAttachments.UnionWith(attachments);
        var controller = Node.AnimationController;

        LoadModelConfigs();
        LoadGraphSessions();
        HasSelectableLods = model.LodInfo.HasDistinctLevels;

        var (animations, headers, names, graphs) = ListAnimations(Node);
        var active = Node.GetActiveMeshGroups();
        var bodyGroups = model.MeshGroups.BodyGroups
            .Where(static group => group.Choices.Count > 1)
            .Select(group => new BodyGroupSelection(
                group.Name,
                [.. group.Choices.Select(static (choice, index) => string.IsNullOrEmpty(choice.Name) ? string.Create(CultureInfo.InvariantCulture, $"Model {index}") : choice.Name)],
                [.. group.Choices.Select(static choice => choice.FullName)],
                FindActiveChoice(group, active)))
            .ToArray();
        var choiceNames = bodyGroups.SelectMany(static group => group.MeshGroups).ToHashSet();
        var meshGroups = Node.GetMeshGroups().Where(name => !choiceNames.Contains(name)).ToArray();
        var materialGroups = model.GetMaterialGroups().Select(static group => group.Name).ToArray();

        Loaded = new Choices(
            animations,
            headers,
            names,
            graphs,
            ListLods(model.LodInfo),
            bodyGroups,
            meshGroups,
            [.. meshGroups.Select(active.Contains)],
            materialGroups,
            Math.Max(0, Array.IndexOf(materialGroups, Node.ActiveMaterialGroup)),
            hasSkeleton,
            attachments,
            [.. attachments.Select(static _ => true)],
            Hitboxes == null ? [] : ["", .. model.HitboxSets.Keys],
            Particles.Count > 0,
            [.. controller.PoseParameters.Select(parameter => new RangeControl(parameter.Name, parameter.Min, parameter.Max, controller.GetPoseParameter(parameter.Name)))],
            [.. model.FlexControllers.Select(static flex => new RangeControl(flex.Name, flex.Min, flex.Max, Math.Clamp(0f, flex.Min, flex.Max)))]);

        ListToolsVisibility();
    }

    private static int FindActiveChoice(BodyGroup group, ICollection<string> active)
    {
        for (var i = 0; i < group.Choices.Count; i++)
        {
            if (active.Contains(group.Choices[i].FullName))
            {
                return i;
            }
        }

        return 0;
    }

    /// <summary>The model's graphs, then animations grouped under their faceposer or clip folders, as Source 2 Viewer lists them.</summary>
    private (string[] Texts, bool[] Headers, string?[] Names, GraphSession?[] Graphs) ListAnimations(ModelSceneNode node)
    {
        var animations = node.Animations
            .Where(static pair => pair.Value is not SequenceAnimation { Hidden: true })
            .Select(static pair => pair.Key)
            .ToArray();

        var texts = new List<string>();
        var headers = new List<bool>();
        var names = new List<string?>();
        var graphs = new List<GraphSession?>();

        void Add(string text, bool header, string? name, GraphSession? graph = null)
        {
            texts.Add(text);
            headers.Add(header);
            names.Add(name);
            graphs.Add(graph);
        }

        var suffix = animations.Length == 1 ? "animation" : "animations";
        Add(animations.Length > 0 ? string.Create(CultureInfo.InvariantCulture, $"({animations.Length} {suffix} available)") : "(bind pose)", false, null);

        if (GraphSessions.Length > 0)
        {
            Add("Animation Graphs", true, null);

            foreach (var session in GraphSessions)
            {
                Add(session.DisplayName, false, null, session);
            }
        }

        var folders = model.SequenceGroup.GetFaceposerFolders();

        foreach (var animation in animations)
        {
            folders.TryAdd(animation, (Path.GetDirectoryName(animation) ?? string.Empty).Replace('\\', '/'));
        }

        var groups = animations.GroupBy(animation => folders.GetValueOrDefault(animation, string.Empty)).ToList();

        foreach (var group in groups.Where(static group => group.Key.Length > 0).OrderBy(static group => group.Key, StringComparer.Ordinal))
        {
            Add(group.Key, true, null);

            foreach (var animation in group.Order(StringComparer.Ordinal))
            {
                Add(Path.GetFileNameWithoutExtension(animation), false, animation);
            }
        }

        var ungrouped = groups.Where(static group => group.Key.Length == 0).SelectMany(static group => group).Order(StringComparer.Ordinal).ToList();

        if (ungrouped.Count > 0)
        {
            Add("Ungrouped", true, null);

            foreach (var animation in ungrouped)
            {
                Add(Path.GetFileNameWithoutExtension(animation), false, animation);
            }
        }

        return ([.. texts], [.. headers], [.. names], [.. graphs]);
    }

    private static string[] ListLods(ModelLodInfo info)
    {
        if (!info.HasDistinctLevels)
        {
            return [];
        }

        var lods = new string[info.LevelCount + 1];
        lods[0] = "Auto";

        for (var level = 0; level < info.LevelCount; level++)
        {
            lods[level + 1] = FormatLod(info, level);
        }

        return lods;
    }

    private static string FormatLod(ModelLodInfo info, int level)
    {
        if (!info.AvailableLevels.Contains(level))
        {
            return string.Create(CultureInfo.InvariantCulture, $"LOD {level} (Empty)");
        }

        if (info.SwitchDistances.Count <= 1 || level >= info.SwitchDistances.Count)
        {
            return string.Create(CultureInfo.InvariantCulture, $"LOD {level}");
        }

        var (min, max) = info.GetMetricRange(level);

        if (max is float upper)
        {
            return string.Create(CultureInfo.InvariantCulture, $"LOD {level} ({min:0.#}-{upper:0.#})");
        }

        return string.Create(CultureInfo.InvariantCulture, $"LOD {level} ({min:0.#}+)");
    }

    protected override void OnPicked(PickResult result)
    {
        if (result.HitNothing)
        {
            Selection.Clear();
            return;
        }

        if (result.Intent == PickIntent.Select)
        {
            Selection.Select(Scene.Find(result.Pixel.ObjectId));
            return;
        }

        if (result.Intent != PickIntent.Open)
        {
            return;
        }

        foreach (var mesh in Node!.GetReferenceMeshes())
        {
            if (mesh.MeshIndex == result.Pixel.MeshId && mesh.MeshName != null)
            {
                PendingOpen = mesh.MeshName;
                Thread.WakeUi();
                return;
            }
        }
    }

    protected override void BuildSceneSidebar(Ui ui)
    {
        if (PendingOpen is { } open)
        {
            PendingOpen = null;
            OpenFile?.Invoke(open);
        }

        if (Loaded is not { } choices)
        {
            return;
        }

        if (choices.Animations.Length > 1)
        {
            BuildAnimation(ui, choices);
        }

        BuildGraph(ui);

        BuildRanges(ui, "Pose Parameters", choices.PoseParameters, flex: false);
        BuildModel(ui, choices);
        BuildRanges(ui, "Flex Controllers", choices.FlexControllers, flex: true);
    }

    private void BuildModel(Ui ui, Choices choices)
    {
        BuildModelConfig(ui, choices);

        var hasLods = choices.Lods.Length > 0;
        var hasMeshGroups = choices.MeshGroups.Length > 1 || choices.BodyGroups.Length > 0;
        var hasMaterialGroups = choices.MaterialGroups.Length > 1;
        var hasExtras = choices.Attachments.Length > 0 || choices.HitboxSets.Length > 0 || choices.HasParticles;

        if (!hasLods && !hasMeshGroups && !hasMaterialGroups && !choices.HasSkeleton && !hasExtras)
        {
            return;
        }

        using var section = Sidebar.Section(ui, "Model");

        if (choices.HasSkeleton && Sidebar.Checkbox(ui, "Show skeleton", ref ShowSkeleton))
        {
            Post(ShowSkeleton, show => Skeleton!.ShowBones = show);
        }

        if (choices.Attachments.Length > 0)
        {
            BuildAttachments(ui, choices);
        }

        if (choices.HasParticles && Sidebar.Checkbox(ui, "Show particles", ref ShowParticles))
        {
            Post(ShowParticles, SetParticlesVisible);
        }

        if (choices.HitboxSets.Length > 0 && Sidebar.Dropdown(ui, "Hitbox Set", choices.HitboxSets, ref HitboxSet, ref HitboxSetOpen))
        {
            Post<string?>(HitboxSet == 0 ? null : choices.HitboxSets[HitboxSet], set => Hitboxes!.SetHitboxSet(set));
        }

        if (hasLods && Sidebar.Dropdown(ui, "Level of Detail", choices.Lods, ref Lod, ref LodOpen))
        {
            Post<int?>(Lod == 0 ? null : Lod - 1, level => Node!.SetOverrideLod(level));
        }

        if (hasMaterialGroups && Sidebar.Dropdown(ui, "Material Group", choices.MaterialGroups, ref MaterialGroup, ref MaterialGroupOpen))
        {
            Post(choices.MaterialGroups[MaterialGroup], name => Node!.SetMaterialGroup(name));
        }

        if (hasMeshGroups)
        {
            BuildMeshGroups(ui, choices);
        }
    }

    private void BuildAttachments(Ui ui, Choices choices)
    {
        if (Sidebar.Checkbox(ui, "Show attachments", ref ShowAttachments))
        {
            Post(ShowAttachments, show => Skeleton!.ShowAttachments = show);
        }

        if (!ShowAttachments)
        {
            return;
        }

        for (var i = 0; i < choices.Attachments.Length; i++)
        {
            using var id = ui.PushId(i);
            using var row = ui.Node().ExpandWidth().PaddingLeft(16).Enter();

            if (Sidebar.Checkbox(ui, choices.Attachments[i], ref choices.AttachmentsShown[i]))
            {
                Post(choices.Attachments[i], choices.AttachmentsShown[i], SetAttachmentShown);
            }
        }
    }

    private void SetParticlesVisible(bool visible)
    {
        foreach (var particle in Particles)
        {
            particle.Visible = visible;
        }
    }

    private void SetAttachmentShown(string name, bool shown)
    {
        if (shown)
        {
            Skeleton!.SelectedAttachments.Add(name);
        }
        else
        {
            Skeleton!.SelectedAttachments.Remove(name);
        }
    }

    /// <summary>Sliders for pose parameters, or for flex controllers when <paramref name="flex"/> is set.</summary>
    private void BuildRanges(Ui ui, string title, RangeControl[] controls, bool flex)
    {
        if (controls.Length == 0)
        {
            return;
        }

        using var section = Sidebar.Section(ui, title);

        for (var i = 0; i < controls.Length; i++)
        {
            using var id = ui.PushId(i);
            var control = controls[i];

            if (!control.Range.Build(ui, control.Name))
            {
                continue;
            }

            if (flex)
            {
                Post(i, control.Range.Value, (index, value) => Node!.SetFlexControllerOverride(index, value));
            }
            else
            {
                Post(control.Name, control.Range.Value, (name, value) => Node!.AnimationController.SetPoseParameter(name, value));
            }
        }
    }

    private void BuildAnimation(Ui ui, Choices choices)
    {
        using var section = Sidebar.Section(ui, "Animation");

        if (Sidebar.DropdownField(ui, choices.Animations, choices.AnimationHeaders, ref Animation, ref AnimationOpen, Size.Expand()))
        {
            var graph = choices.AnimationGraphs[Animation];
            ShowGraph(graph);
            Post(choices.AnimationNames[Animation], graph, SelectAnimation);
        }

        // Playback controls only apply to clips
        if (ShownGraph != null)
        {
            return;
        }

        if (Sidebar.Checkbox(ui, "Autoplay", ref Autoplay))
        {
            Post(!Autoplay, paused => Node!.AnimationController.IsPaused = paused);
        }

        var cycleFrames = CycleFrames;

        // Shown disabled while nothing plays, so the controls below keep their place as in Source 2 Viewer
        if (cycleFrames == 0)
        {
            var none = 0f;
            Sidebar.SliderContinuous(ui, "Animation Frame", string.Empty, ref none, enabled: false);
        }
        else
        {
            if (FrameTexts.Length != cycleFrames + 1)
            {
                FrameTexts = new string[cycleFrames + 1];

                for (var i = 0; i <= cycleFrames; i++)
                {
                    FrameTexts[i] = string.Create(CultureInfo.InvariantCulture, $"{i} / {cycleFrames}");
                }
            }

            var frame = Math.Clamp(CurrentFrame, 0, cycleFrames);
            Position = (float)frame / cycleFrames;

            if (Sidebar.SliderContinuous(ui, "Animation Frame", FrameTexts[frame], ref Position))
            {
                Post((int)MathF.Round(Position * cycleFrames), target => Node!.AnimationController.Frame = target);
            }
        }

        if (Sidebar.SliderContinuous(ui, "Animation Speed", string.Empty, ref Speed))
        {
            Post(Speed, speed => Node!.AnimationController.FrametimeMultiplier = speed);
        }

        BuildRootMotion(ui);

        if (Sidebar.Checkbox(ui, "Additive (over bind pose)", ref Additive, AdditiveAvailable))
        {
            Post(Additive, additive => Node!.AnimationController.ApplyAdditive = additive);
        }
    }

    private void SelectAnimation(string? name, GraphSession? graph)
    {
        var node = Node!;
        PlayGraph(graph);

        if (graph == null && name != null)
        {
            node.SetAnimationByName(name);
        }
        else if (graph == null)
        {
            node.SetAnimation(null);
        }

        SyncRootMotion();
    }

    private void BuildMeshGroups(Ui ui, Choices choices)
    {
        var changed = false;

        for (var i = 0; i < choices.BodyGroups.Length; i++)
        {
            using var id = ui.PushId(i);
            var group = choices.BodyGroups[i];
            changed |= Sidebar.Dropdown(ui, group.Name, group.Texts, ref group.Selected, ref group.Open);
        }

        if (choices.MeshGroups.Length > 1)
        {
            ui.SetFont(Sidebar.SmallFont);
            ui.Text("Mesh Group").TextColor(Theme.ContrastSoft);

            for (var i = 0; i < choices.MeshGroups.Length; i++)
            {
                using var id = ui.PushId(i);
                changed |= Sidebar.Checkbox(ui, choices.MeshGroups[i], ref choices.ActiveMeshGroups[i]);
            }
        }

        if (!changed)
        {
            return;
        }

        Post(ActiveMeshGroups(choices), active => Node!.SetActiveMeshGroups(active));
    }

    private static string[] ActiveMeshGroups(Choices choices) => [.. choices.MeshGroups
        .Where((_, index) => choices.ActiveMeshGroups[index])
        .Concat(choices.BodyGroups.Select(static group => group.MeshGroups[group.Selected]))];

    protected override void OnFrameRendered()
    {
        PublishGraphEvents();

        if (Node?.AnimationController is not { } controller)
        {
            return;
        }

        var active = controller.ActiveAnimation;
        var cycleFrames = active?.CycleFrames ?? 0;
        var frame = controller.Frame;
        var additiveAvailable = active is not null && (active is not ClipAnimation || active.IsAdditive);

        if (cycleFrames == CycleFrames && frame == CurrentFrame && additiveAvailable == AdditiveAvailable)
        {
            return;
        }

        CycleFrames = cycleFrames;
        CurrentFrame = frame;
        AdditiveAvailable = additiveAvailable;
        Thread.WakeUi();
    }
}
