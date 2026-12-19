using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using OpenTK.Graphics.OpenGL;
using ValvePak;
using ValveResourceFormat;
using ValveResourceFormat.CompiledShader;
using ValveResourceFormat.IO;
using ValveResourceFormat.Renderer;
using ValveResourceFormat.Renderer.Input;
using ValveResourceFormat.Utils;

namespace FastUi;

/// <summary>
/// A 3D view of a resource drawn by the VRF renderer, with its own renderer context and file loader so dependencies
/// load from the package and its game. It renders continuously while shown. Dragging with the left button looks
/// around, WASD moves, Q and E move down and up, Shift speeds up, and the wheel changes the move speed.
/// </summary>
internal abstract class SceneView : RenderView
{
    private const int Samples = 4;

    private readonly Package Package;
    private readonly string PackagePath;

    // UI thread input, handed to the render thread in Snapshot
    private TrackedKeys Keys;
    private Vector2 MouseDelta;
    private float Wheel;
    private bool Looking;
    private Vector2 LastMouse;

    // Render thread copies
    private TrackedKeys RenderKeys;
    private Vector2 RenderMouseDelta;
    private float RenderWheel;

    private GameFileLoader? FileLoader;
    private RendererContext? Context;
    private GraphicsContext? Graphics;
    private Framebuffer? SceneFramebuffer;
    private TextRenderer? Text;
    private UserInput? Input;
    private long LastFrame;

    protected SceneView(RenderThread thread, Package package, string packagePath) : base(thread)
    {
        Package = package;
        PackagePath = packagePath;
    }

    protected Renderer Renderer { get; private set; } = null!;

    protected Scene Scene => Renderer.Scene;

    protected override bool Continuous => true;

    /// <summary>Adds the resource's nodes to <see cref="Scene"/>, on the render thread.</summary>
    protected abstract void LoadScene(GameFileLoader fileLoader);

    /// <summary>Places the camera once the scene is loaded; frames all nodes unless overridden.</summary>
    protected virtual void PlaceCamera(Camera camera)
    {
        var bounds = SceneBounds();
        var size = bounds.Size * 1.5f;
        camera.FrameObject(bounds.Center, size.X, size.Z, size.Y);
    }

    protected override void BuildSidebar(Ui ui)
    {
    }

    protected override void HandleInput(Ui ui, Node node)
    {
        var input = ui.Input;
        var mouse = new Vector2(input.MouseX, input.MouseY);

        if (node.OnPress())
        {
            Looking = true;
            LastMouse = mouse;
        }

        if (!input.MouseDown)
        {
            Looking = false;
        }

        var keys = TrackedKeys.None;

        if (Looking)
        {
            keys |= TrackedKeys.MouseLeft;
            MouseDelta += (mouse - LastMouse) / ui.Scale;
            LastMouse = mouse;
        }

        if (node.OnHover() && input.WheelY != 0)
        {
            Wheel += input.WheelY;
        }

        if (!ui.TextFocused)
        {
            keys |= Held(input, UiKey.W, TrackedKeys.W);
            keys |= Held(input, UiKey.A, TrackedKeys.A);
            keys |= Held(input, UiKey.S, TrackedKeys.S);
            keys |= Held(input, UiKey.D, TrackedKeys.D);
            keys |= Held(input, UiKey.Q, TrackedKeys.Q);
            keys |= Held(input, UiKey.E, TrackedKeys.E);
            keys |= Held(input, UiKey.Space, TrackedKeys.Space);
            keys |= Held(input, UiKey.Shift, TrackedKeys.Shift);
            keys |= Held(input, UiKey.Ctrl, TrackedKeys.Control);
        }

        Keys = keys;
    }

    private static TrackedKeys Held(InputState input, UiKey key, TrackedKeys tracked) => input.IsHeld(key) ? tracked : TrackedKeys.None;

    protected override void Snapshot()
    {
        RenderKeys = Keys;
        RenderMouseDelta = MouseDelta;
        RenderWheel = Wheel;
        MouseDelta = Vector2.Zero;
        Wheel = 0;
    }

    protected override void Load(RendererContext threadContext)
    {
        var start = Stopwatch.GetTimestamp();

        FileLoader = new GameFileLoader(Package, PackagePath);
        Context = new RendererContext(FileLoader, NullLogger.Instance)
        {
            FieldOfView = 75,
        };

        // A context of its own, so its render state tracking never mixes with another view's
        Graphics = Context.Device.CreateContext();
        Graphics.Begin();
        GLEnvironment.SetDefaultRenderState();

        Renderer = new Renderer(Context);
        Input = new UserInput(Renderer);
        Text = new TextRenderer(Context, Renderer.Camera);
        Text.Load();
        Renderer.Postprocess.Load(Samples);

        SceneFramebuffer = Framebuffer.Prepare("SceneFramebuffer", 4, 4, Samples, ImageFormat.RGBA16161616F, ImageFormat.D32FS8);
        SceneFramebuffer.Initialize();

        Renderer.Initialize();
        Renderer.MainFramebuffer = SceneFramebuffer;
        Renderer.LoadRendererResources();

        using (var stream = typeof(SceneView).Assembly.GetManifestResourceStream("default_cubemap.vtex_c")!)
        using (var cubemap = new Resource { FileName = "vrf_default_cubemap.vtex_c" })
        {
            cubemap.Read(stream);
            Renderer.LoadDefaultLighting(Scene, cubemap);
        }

        LoadScene(FileLoader);

        foreach (var scene in Renderer.Scenes)
        {
            scene.Initialize();
        }

        PlaceCamera(Input.Camera);
        Input.SetMoveSpeedRange(SceneBounds().Size.MaxComponent());
        Renderer.Camera.CopyFrom(Input.Camera);
        Context.ShaderLoader.LinkLoadedShaders();

        Thread.Log("scene loaded", start);
        LastFrame = Stopwatch.GetTimestamp();
    }

    /// <summary>Bounds of the scene's nodes, skipping nodes drawn wherever the camera looks.</summary>
    protected AABB SceneBounds()
    {
        var first = true;
        var bounds = new AABB(Vector3.Zero, Vector3.Zero);

        foreach (var node in Scene.AllNodes)
        {
            var size = node.BoundingBox.Size;

            if (!float.IsFinite(size.X + size.Y + size.Z))
            {
                continue;
            }

            bounds = first ? node.BoundingBox : bounds.Union(node.BoundingBox);
            first = false;
        }

        return bounds;
    }

    protected override void Render(RendererContext threadContext, Framebuffer target)
    {
        var now = Stopwatch.GetTimestamp();
        var frameTime = MathF.Min((float)Stopwatch.GetElapsedTime(LastFrame, now).TotalSeconds, 0.1f);
        LastFrame = now;

        var input = Input!;
        var camera = Renderer.Camera;

        if (camera.WindowSize != new Vector2(target.Width, target.Height))
        {
            camera.SetViewportSize(target.Width, target.Height);
            input.Camera.SetViewportSize(target.Width, target.Height);
            SceneFramebuffer!.Resize(target.Width, target.Height);
        }

        if (RenderWheel != 0)
        {
            input.OnMouseWheel(RenderWheel * 120);
        }

        input.Tick(frameTime, RenderKeys, RenderMouseDelta, camera);

        Renderer.Update(new Scene.UpdateContext
        {
            Camera = camera,
            TextRenderer = Text!,
            Timestep = frameTime,
        });

        input.LateUpdate(camera);

        GraphicsContext.RenderState.SetViewport(0, 0, target.Width, target.Height);
        Renderer.Render(SceneFramebuffer!);
        Renderer.PostprocessRender(SceneFramebuffer!, target);
        Text!.Render(camera);

        // The UI context composites the target next, with its own state
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
    }

    protected override void Unload()
    {
        Context?.Dispose();
        SceneFramebuffer?.Delete();
        Graphics?.End();
        FileLoader?.Dispose();
    }
}
