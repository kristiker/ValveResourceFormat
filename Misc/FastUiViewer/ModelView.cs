using System.Globalization;
using ValvePak;
using ValveResourceFormat.IO;
using ValveResourceFormat.Renderer.SceneNodes;
using ValveResourceFormat.ResourceTypes;
using ValveResourceFormat.ResourceTypes.ModelAnimation;
using ValveResourceFormat.ResourceTypes.ModelData;

namespace FastUi;

/// <summary>
/// A model with its meshes, or its physics hulls when it has no meshes, with Source 2 Viewer's animation, level of
/// detail, mesh group, material group and skeleton controls.
/// </summary>
internal sealed class ModelView(RenderThread thread, Package? package, string packagePath, Model model) : SceneView(thread, package, packagePath)
{
    /// <summary>Choices for the sidebar, built on the render thread once the model is loaded.</summary>
    private sealed record Choices(
        string[] Animations,
        bool[] AnimationHeaders,
        string?[] AnimationNames,
        string[] Lods,
        BodyGroupSelection[] BodyGroups,
        string[] MeshGroups,
        bool[] ActiveMeshGroups,
        string[] MaterialGroups,
        int ActiveMaterialGroup,
        bool HasSkeleton);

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

    protected override void LoadScene(GameFileLoader fileLoader)
    {
        Node = new ModelSceneNode(Scene, model);
        Scene.Add(Node, true);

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

        foreach (var particleNode in ParticleSceneNode.CreateModelParticles(Scene, model, Node))
        {
            Scene.Add(particleNode, true);
        }

        var (animations, headers, names) = ListAnimations(Node);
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
            ListLods(model.LodInfo),
            bodyGroups,
            meshGroups,
            [.. meshGroups.Select(active.Contains)],
            materialGroups,
            Math.Max(0, Array.IndexOf(materialGroups, Node.ActiveMaterialGroup)),
            hasSkeleton);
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

    /// <summary>Animations grouped under their faceposer or clip folders, as Source 2 Viewer lists them.</summary>
    private (string[] Texts, bool[] Headers, string?[] Names) ListAnimations(ModelSceneNode node)
    {
        var animations = node.Animations
            .Where(static pair => pair.Value is not SequenceAnimation { Hidden: true })
            .Select(static pair => pair.Key)
            .ToArray();

        var texts = new List<string>();
        var headers = new List<bool>();
        var names = new List<string?>();

        void Add(string text, bool header, string? name)
        {
            texts.Add(text);
            headers.Add(header);
            names.Add(name);
        }

        var suffix = animations.Length == 1 ? "animation" : "animations";
        Add(animations.Length > 0 ? string.Create(CultureInfo.InvariantCulture, $"({animations.Length} {suffix} available)") : "(bind pose)", false, null);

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

        return ([.. texts], [.. headers], [.. names]);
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

    protected override void BuildSceneSidebar(Ui ui)
    {
        if (Loaded is not { } choices)
        {
            return;
        }

        if (choices.Animations.Length > 1)
        {
            BuildAnimation(ui, choices);
        }

        var hasLods = choices.Lods.Length > 0;
        var hasMeshGroups = choices.MeshGroups.Length > 1 || choices.BodyGroups.Length > 0;
        var hasMaterialGroups = choices.MaterialGroups.Length > 1;

        if (!hasLods && !hasMeshGroups && !hasMaterialGroups && !choices.HasSkeleton)
        {
            return;
        }

        using var section = Sidebar.Section(ui, "MODEL");

        if (choices.HasSkeleton && Sidebar.Checkbox(ui, "Show skeleton", ref ShowSkeleton))
        {
            var show = ShowSkeleton;
            Post(() => Skeleton!.ShowBones = show);
        }

        if (hasLods && Sidebar.Dropdown(ui, "Level of Detail", choices.Lods, ref Lod, ref LodOpen))
        {
            int? level = Lod == 0 ? null : Lod - 1;
            Post(() => Node!.SetOverrideLod(level));
        }

        if (hasMaterialGroups && Sidebar.Dropdown(ui, "Material Group", choices.MaterialGroups, ref MaterialGroup, ref MaterialGroupOpen))
        {
            var name = choices.MaterialGroups[MaterialGroup];
            Post(() => Node!.SetMaterialGroup(name));
        }

        if (hasMeshGroups)
        {
            BuildMeshGroups(ui, choices);
        }
    }

    private void BuildAnimation(Ui ui, Choices choices)
    {
        using var section = Sidebar.Section(ui, "ANIMATION");

        if (Sidebar.DropdownField(ui, choices.Animations, choices.AnimationHeaders, ref Animation, ref AnimationOpen, Size.Expand()))
        {
            var name = choices.AnimationNames[Animation];
            Post(() => SelectAnimation(name));
        }

        if (Sidebar.Checkbox(ui, "Autoplay", ref Autoplay))
        {
            var paused = !Autoplay;
            Post(() => Node!.AnimationController.IsPaused = paused);
        }

        var cycleFrames = CycleFrames;

        if (cycleFrames > 0)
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
                var target = (int)MathF.Round(Position * cycleFrames);
                Post(() => Node!.AnimationController.Frame = target);
            }
        }

        if (Sidebar.SliderContinuous(ui, "Animation Speed", string.Empty, ref Speed))
        {
            var speed = Speed;
            Post(() => Node!.AnimationController.FrametimeMultiplier = speed);
        }
    }

    private void SelectAnimation(string? name)
    {
        var node = Node!;

        if (name == null)
        {
            node.SetAnimation(null);
            return;
        }

        node.SetAnimationByName(name);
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

        var active = choices.MeshGroups
            .Where((_, index) => choices.ActiveMeshGroups[index])
            .Concat(choices.BodyGroups.Select(static group => group.MeshGroups[group.Selected]))
            .ToArray();
        Post(() => Node!.SetActiveMeshGroups(active));
    }

    protected override void OnFrameRendered()
    {
        if (Node?.AnimationController is not { } controller)
        {
            return;
        }

        CycleFrames = controller.ActiveAnimation?.CycleFrames ?? 0;
        CurrentFrame = controller.Frame;
    }
}
