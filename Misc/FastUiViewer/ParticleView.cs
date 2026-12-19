using ValvePak;
using ValveResourceFormat.IO;
using ValveResourceFormat.Particles;
using ValveResourceFormat.Renderer;
using ValveResourceFormat.Renderer.SceneNodes;
using ValveResourceFormat.ResourceTypes;

namespace FastUi;

/// <summary>A particle system playing at the origin, with Source 2 Viewer's detail level and playback controls.</summary>
internal sealed class ParticleView(RenderThread thread, Package? package, string packagePath, ParticleSystem system) : SceneView(thread, package, packagePath)
{
    private static readonly string[] DetailLevels = ["Low", "Medium", "High", "Ultra"];
    private static readonly string[] PlaybackModes = ["Normal", "Normal + Endcap", "Endcap Only"];

    private ParticleSceneNode? Node;

    // Sidebar state on the UI thread
    private int DetailLevel = (int)ParticleDetailLevel.PARTICLEDETAIL_ULTRA;
    private int PlaybackMode = (int)ParticlePlaybackMode.Normal;
    private bool PlaybackModeOpen;
    private bool Loop = true;
    private bool CollideWithFloor;
    private bool Paused;
    private float Speed = 1;
    private bool ShowBounds;

    public override string TabName => "PARTICLE";

    protected override void LoadScene(GameFileLoader fileLoader)
    {
        Scene.LightingInfo.UseSceneBoundsForSunLightFrustum = false;
        Node = new ParticleSceneNode(Scene, system, null, preview: true)
        {
            Transform = Matrix4x4.Identity,
            Loop = true,
        };
        Scene.Add(Node, true);
    }

    protected override void PlaceCamera(Camera camera)
    {
        camera.SetLocation(new Vector3(200, 200, 200));
        camera.LookAt(Vector3.Zero);
    }

    protected override void BuildSceneSidebar(Ui ui)
    {
        using (Sidebar.Section(ui, "PARTICLES"))
        {
            if (Sidebar.Segmented(ui, "Detail Level", DetailLevels, ref DetailLevel))
            {
                var level = (ParticleDetailLevel)DetailLevel;
                Post(() =>
                {
                    Node!.SetDetailLevel(level);
                    Node.Restart();
                });
            }
        }

        using (Sidebar.Section(ui, "PLAYBACK"))
        {
            if (Sidebar.Dropdown(ui, "Mode", PlaybackModes, ref PlaybackMode, ref PlaybackModeOpen))
            {
                var mode = (ParticlePlaybackMode)PlaybackMode;
                Post(() =>
                {
                    Node!.PlaybackMode = mode;
                    Node.Restart();
                });
            }

            if (Sidebar.Checkbox(ui, "Loop", ref Loop))
            {
                var loop = Loop;
                Post(() =>
                {
                    Node!.Loop = loop;
                    Node.Restart();
                });
            }

            if (Sidebar.Checkbox(ui, "Collide With Floor", ref CollideWithFloor))
            {
                float? ground = CollideWithFloor ? 0f : null;
                Post(() =>
                {
                    Renderer.EntitySystem.PhysicsWorld.GroundPlane = ground;
                    Node!.Restart();
                });
            }

            using (Sidebar.ButtonRow(ui))
            {
                if (Sidebar.Button(ui, "Restart"))
                {
                    Post(() => Node!.Restart());
                }

                if (Sidebar.Button(ui, Paused ? "Resume" : "Pause"))
                {
                    Paused = !Paused;
                    var paused = Paused;
                    Post(() => Node!.IsPaused = paused);
                }

                if (Sidebar.Button(ui, "Play Endcap"))
                {
                    Post(() => Node!.PlayEndCap());
                }
            }

            if (Sidebar.SliderContinuous(ui, "Speed", string.Empty, ref Speed))
            {
                var speed = Speed;
                Post(() => Node!.FrametimeMultiplier = speed);
            }

            if (Sidebar.Checkbox(ui, "Show Render Bounds", ref ShowBounds))
            {
                var show = ShowBounds;
                Post(() => Selection.Select(show ? Node : null));
            }
        }
    }
}
