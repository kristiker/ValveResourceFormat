using ValveResourceFormat.Renderer;
using ValveResourceFormat.Renderer.Input;

namespace FastUi;

/// <summary>Show Root Motion: walks the model and the camera along the motion of the playing animation.</summary>
internal sealed partial class ModelView
{
    // Render thread state
    private bool RootMotionEnabled;
    private bool RootMotionResetPending;
    private bool RootMotionLatched;
    private Matrix4x4 RootMotionBase;
    private Matrix4x4 RootMotionTotal;
    private Vector3 RootMotionCameraOffset;

    // Published to the sidebar when the animation changes
    private volatile bool RootMotionAvailable;
    private volatile bool RootMotionChanged;
    private bool ShowRootMotion;

    private void BuildRootMotion(Ui ui)
    {
        if (RootMotionChanged)
        {
            RootMotionChanged = false;
            ShowRootMotion = RootMotionAvailable;
        }

        if (RootMotionAvailable && Sidebar.Checkbox(ui, "Show Root Motion", ref ShowRootMotion))
        {
            var show = ShowRootMotion;
            Post(() =>
            {
                RootMotionEnabled = show;
                RootMotionResetPending = true;
            });
        }
    }

    /// <summary>Turns root motion on for graphs and for animations that carry it, after the animation changed.</summary>
    private void SyncRootMotion()
    {
        var hasRootMotion = Node!.AnimationController.ActiveAnimation?.HasMovementData() ?? false;

        // A graph always moves the model, a clip only when it has motion
        RootMotionEnabled = PlayingGraph != null || hasRootMotion;
        RootMotionResetPending = true;
        RootMotionAvailable = hasRootMotion;
        RootMotionChanged = true;
        Thread.WakeUi();
    }

    // Runs ahead of the input tick, which commits the camera, so model and camera move in the same frame
    protected override void BeforeInputTick(UserInput input)
    {
        if (RootMotionResetPending)
        {
            RootMotionResetPending = false;
            ResetRootMotion(input);
        }

        UpdateRootMotion(input);
    }

    /// <summary>Walks the model and camera along the root motion the player advanced through since the last frame.</summary>
    private void UpdateRootMotion(UserInput input)
    {
        if (!RootMotionEnabled || Node == null)
        {
            return;
        }

        var delta = Node.AnimationController.ConsumeRootMotionDelta();

        if (delta.IsIdentity)
        {
            return;
        }

        if (!RootMotionLatched)
        {
            RootMotionBase = Node.Transform;
            RootMotionTotal = Matrix4x4.Identity;
            RootMotionCameraOffset = Vector3.Zero;
            RootMotionLatched = true;
        }

        var previousTranslation = (RootMotionTotal * RootMotionBase).Translation;
        RootMotionTotal *= delta;
        var transform = RootMotionTotal * RootMotionBase;

        MoveRootMotionCamera(input, transform.Translation - previousTranslation);
        SetRootMotionTransform(transform);
    }

    /// <summary>Returns the model and the camera to where root motion picked them up.</summary>
    private void ResetRootMotion(UserInput input)
    {
        if (RootMotionLatched)
        {
            SetRootMotionTransform(RootMotionBase);
            MoveRootMotionCamera(input, -RootMotionCameraOffset);
        }

        // Discard motion banked up while nothing was consuming it
        Node?.AnimationController.ConsumeRootMotionDelta();

        RootMotionTotal = Matrix4x4.Identity;
        RootMotionCameraOffset = Vector3.Zero;
        RootMotionLatched = false;
    }

    private void SetRootMotionTransform(Matrix4x4 transform)
    {
        MoveNode(Node, transform);
        MoveNode(Skeleton, transform);
    }

    private static void MoveNode(SceneNode? node, Matrix4x4 transform)
    {
        if (node == null)
        {
            return;
        }

        node.Transform = transform;
        node.Scene.DynamicSet.Update(node);
    }

    /// <summary>Carries the camera along with the model, keeping any orbit anchor pinned to it.</summary>
    private void MoveRootMotionCamera(UserInput input, Vector3 delta)
    {
        input.Camera.Location += delta;

        if (input.OrbitTarget is { } orbitTarget)
        {
            input.OrbitTarget = orbitTarget + delta;
        }

        input.ForceUpdate = true;
        RootMotionCameraOffset += delta;
    }
}
