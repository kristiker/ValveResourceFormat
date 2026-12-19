using System.Globalization;
using ValveKeyValue;
using ValvePak;
using ValveResourceFormat;
using ValveResourceFormat.IO;
using ValveResourceFormat.Renderer;
using ValveResourceFormat.Renderer.SceneNodes;
using ValveResourceFormat.ResourceTypes;
using ValveResourceFormat.ResourceTypes.ModelAnimation;
using ValveResourceFormat.ResourceTypes.ModelAnimation2;

namespace FastUi;

/// <summary>
/// A skeleton with its bones shown, playing an animation clip when opened from one, as Source 2 Viewer's animation
/// viewer. Clips with secondary animations choose between them by skeleton.
/// </summary>
internal sealed class AnimationView(RenderThread thread, Package? package, string packagePath, Resource resource) : SceneView(thread, package, packagePath)
{
    private readonly AnimationClip? Clip = resource.DataBlock as AnimationClip;

    private AnimationController? Controller;
    private SkeletonSceneNode? SkeletonNode;

    // Sidebar state on the UI thread
    private readonly string[] SecondaryNames = CreateSecondaryNames(resource.DataBlock as AnimationClip);
    private int Secondary;
    private bool SecondaryOpen;
    private bool Autoplay = true;
    private float Position;
    private float Speed = 1;
    private string[] FrameTexts = [];

    // Playback published by the render thread each frame
    private volatile int CurrentFrame;
    private volatile int CycleFrames;

    public override string TabName => Clip == null ? "SKELETON" : "ANIMATION CLIP";

    private static string[] CreateSecondaryNames(AnimationClip? clip)
    {
        if (clip == null || clip.SecondaryAnimations.Length == 0)
        {
            return [];
        }

        return [Path.GetFileNameWithoutExtension(clip.SkeletonName), .. clip.SecondaryAnimations.Select(static secondary => Path.GetFileNameWithoutExtension(secondary.SkeletonName))];
    }

    protected override void LoadScene(GameFileLoader fileLoader)
    {
        if (Clip == null)
        {
            LoadSkeleton(((BinaryKV3)resource.DataBlock!).Data);
            return;
        }

        LoadClip(fileLoader, Clip);
    }

    private void LoadClip(GameFileLoader fileLoader, AnimationClip clip)
    {
        if (fileLoader.LoadFileCompiled(clip.SkeletonName)?.DataBlock is not BinaryKV3 skeleton)
        {
            throw new InvalidDataException("The clip's skeleton could not be loaded.");
        }

        LoadSkeleton(skeleton.Data);
        Controller!.SetAnimation(new ClipAnimation(clip));
    }

    private void LoadSkeleton(KVObject data)
    {
        var skeleton = Skeleton.FromSkeletonData(data);
        Controller = new AnimationController(skeleton, [], []);

        if (SkeletonNode != null)
        {
            Scene.Remove(SkeletonNode, true);
            SkeletonNode.Delete();
        }

        SkeletonNode = new SkeletonSceneNode(Scene, Controller.Pose, skeleton)
        {
            ShowBones = true,
        };
        Scene.Add(SkeletonNode, true);

        // Updating once computes the bounds the camera is framed on
        SkeletonNode.Update(new Scene.UpdateContext
        {
            TextRenderer = TextRenderer,
            Timestep = 0,
            Camera = Renderer.Camera,
        });
    }

    protected override void UpdateScene(float frameTime) => Controller?.Update(frameTime);

    protected override void OnFrameRendered()
    {
        var cycleFrames = Controller?.ActiveAnimation?.CycleFrames ?? 0;
        var frame = Controller?.Frame ?? 0;

        if (cycleFrames == CycleFrames && frame == CurrentFrame)
        {
            return;
        }

        CycleFrames = cycleFrames;
        CurrentFrame = frame;
        Thread.WakeUi();
    }

    protected override void BuildSceneSidebar(Ui ui)
    {
        if (Clip == null)
        {
            return;
        }

        using var section = Sidebar.Section(ui, "Animation");

        if (SecondaryNames.Length > 0 && Sidebar.Dropdown(ui, "Secondary", SecondaryNames, ref Secondary, ref SecondaryOpen))
        {
            var clip = Secondary == 0 ? Clip : Clip.SecondaryAnimations[Secondary - 1];
            Post(clip, selected => LoadClip(Renderer.RendererContext.FileLoader, selected));
        }

        if (Sidebar.Checkbox(ui, "Autoplay", ref Autoplay))
        {
            Post(!Autoplay, paused => Controller!.IsPaused = paused);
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
                Post((int)MathF.Round(Position * cycleFrames), target => Controller!.Frame = target);
            }
        }

        if (Sidebar.SliderContinuous(ui, "Animation Speed", string.Empty, ref Speed))
        {
            Post(Speed, speed => Controller!.FrametimeMultiplier = speed);
        }
    }
}
