using System.Diagnostics;
using OpenTK.Graphics.OpenGL;
using ValveResourceFormat.CompiledShader;
using ValveResourceFormat.Renderer;

#if DEBUG
using FastUi.Automation;
#endif

namespace FastUi;

/// <summary>
/// A tab view drawn by the VRF renderer on <see cref="RenderThread"/> into its own textures, which the UI composites.
/// It re-renders only after <see cref="Invalidate"/> or a size change, so an idle view costs nothing.
/// </summary>
/// <remarks>
/// Two output buffers alternate: the UI shows the last finished one while the next renders. A frame is published once
/// submitted, and the UI context waits for it on the GPU, so the next frame's CPU work overlaps this one's GPU work.
/// A frame that runs on the GPU for more than a refresh past that is published only once complete instead, so the
/// UI never presents late behind it. The UI hands back a fence for the buffer it stops showing, which the GPU waits on
/// before the render thread's next frame draws into it, so neither thread waits for the other. A frame shown in place
/// of the last one presents without building the UI, see <see cref="LiveTexture"/>.
/// </remarks>
internal abstract unsafe partial class RenderView : RenderClient, IResourceViewer
{
    private readonly Lock Sync = new();
    private readonly OutputBuffer[] Outputs = [new(), new()];

    // Written by the UI thread under Sync
    private int RequestedWidth;
    private int RequestedHeight;
    private int RequestedVersion = 1;

    // Written by the render thread under Sync; -1 when no finished frame is waiting
    private int PublishedIndex = -1;
    private int DisplayedIndex = -1;

    /// <summary>Fence the UI context waits on before showing the published frame, 0 when the frame completed.</summary>
    private nint PublishedFence;

    /// <summary>Whether frames run on the GPU for more than a refresh past publishing, so they are published once complete.</summary>
    private bool SlowFrames;

    private readonly ViewTexture ShownFrame;

    // Render thread only
    private int RenderedVersion;
    private bool Loaded;

    /// <summary>Whether a continuous view stopped while the window is unfocused, written by the UI thread.</summary>
    private volatile bool Paused;

    /// <summary>Copy of <see cref="Paused"/> for the frame being rendered.</summary>
    protected bool RenderPaused { get; private set; }

    // Open views, for releasing the memory of those not shown
    private static readonly List<RenderView> OpenViews = [];
    private static readonly Lock OpenViewsLock = new();

    private uint LastBuiltFrame;
    private volatile bool Hidden;

    // Render thread only
    private bool HiddenTrimmed;

    private readonly long CreatedAt = Stopwatch.GetTimestamp();

    /// <summary>File name shown on the loading screen until the first frame.</summary>
    public string LoadingName { get; set; } = "Loading\u2026";

    /// <summary>Extension of the file for the loading screen's type icon, without the dot.</summary>
    public string? LoadingExtension { get; set; }

    /// <summary>What the load on the render thread waits on, shown under the file name.</summary>
    private volatile string? LoadStatus;

    /// <summary>Reports load phases to the loading screen, from the render thread.</summary>
    protected IProgress<string> LoadProgress => new StatusReport(this);

    private sealed class StatusReport(RenderView view) : IProgress<string>
    {
        public void Report(string value)
        {
            view.LoadStatus = value;
            view.Thread.WakeUi();
        }
    }

    /// <summary>One of the two buffers frames alternate between, with the GPU state of the last frame drawn into it.</summary>
    private sealed class OutputBuffer
    {
        public Framebuffer? Target;

        /// <summary>Fence the UI context set after its last draw sampling the buffer, written under Sync; 0 when none.</summary>
        public nint ReleaseFence;

        // Render thread only: a GPU timestamp query at the end of the last frame, and the GPU time in nanoseconds
        // when that frame was published
        public int FrameEndQuery;
        public long PublishTime;
        public bool FrameEndPending;

        public void Delete()
        {
            Target?.Delete();

            if (ReleaseFence != 0)
            {
                GL.DeleteSync(ReleaseFence);
            }

            if (FrameEndQuery != 0)
            {
                GL.DeleteQuery(FrameEndQuery);
            }
        }
    }

    /// <summary>The frame the UI shows, switched to each newly finished one between builds.</summary>
    private sealed class ViewTexture(RenderView view) : LiveTexture
    {
        public override bool TakeImage() => view.TakePublishedFrame();

        public void Show(uint texture) => Handle = texture;
    }

    protected RenderView(RenderThread thread) : base(thread)
    {
        ShownFrame = new ViewTexture(this);

        lock (OpenViewsLock)
        {
            OpenViews.Add(this);
        }
    }

    /// <summary>
    /// Has views not built this frame, such as those of hidden tabs, or every view with <paramref name="all"/> for a
    /// minimized window, give back their streamed texture mips.
    /// </summary>
    public static void HideUnbuilt(Ui ui, bool all = false)
    {
        lock (OpenViewsLock)
        {
            foreach (var view in OpenViews)
            {
                if ((all || view.LastBuiltFrame != ui.FrameNumber) && !view.Hidden)
                {
                    view.Hidden = true;
                    view.Thread.Signal();
                }
            }
        }
    }

    /// <summary>Frees what a view not shown can load again, on the render thread.</summary>
    protected virtual void OnHidden(RendererContext context)
    {
        var streaming = context.TextureStreaming;
        streaming.Suspend();
        streaming.TrimStorage();
    }

    public bool IsReady => (ShownFrame.Handle != 0 || Error != null) && !IsBusy;

    /// <summary>Corner radius of the viewport in logical pixels.</summary>
    private const float ViewportRadius = 6;

    /// <summary>View shown alone over the whole screen, toggled with F11.</summary>
    public static RenderView? FullscreenView { get; set; }

    private volatile bool CopyRequested;

    /// <summary>Work still running that a screenshot waits for, such as writing a file.</summary>
    protected virtual bool IsBusy => false;

    /// <summary>Error from loading on the render thread, shown in place of the view.</summary>
    public string? Error { get; private set; }

    public void Build(Ui ui)
    {
        LastBuiltFrame = ui.FrameNumber;
        Hidden = false;

        if (Error != null)
        {
            ui.CurrentNode.AlignContent(0.5f);
            ui.Text(Error).TextColor(Theme.ContrastSoft);
            return;
        }

        var rowNode = ui.Node().Expand();
        using var row = rowNode.Enter();
        var fullscreen = FullscreenView == this;

        UpdatePaused(ui);

        // The host takes frames only for views on screen, so take the first one and those finished while hidden
        TakePublishedFrame();

        // The loading screen takes the whole tab, without the controls of a scene not there yet
        var loading = ShownFrame.Handle == 0;
        var chrome = !fullscreen && !loading;
        var sidebar = chrome && HasRoomForSidebar(ui, rowNode.Rect.Width);

        // Keep the sidebar's room while loading, so the first frame renders at the size it is shown at
        var sidebarRoom = loading && !fullscreen && HasRoomForSidebar(ui, rowNode.Rect.Width);

        if (SidebarOnLeft && sidebarRoom)
        {
            ui.Node().Width(CurrentSidebarWidth + DividerWidth).ExpandHeight();
        }

        if (SidebarOnLeft && sidebar)
        {
            BuildSidebarColumn(ui);
        }

        var viewRow = ui.Node().Expand().Enter();
        var node = ui.Node().Expand().Clip();
        var rect = node.Rect;
#if DEBUG
        rect = FixViewportSize(ui, ref node, rect);
#endif
        HandleInput(ui, node);
        HandleViewKeys(ui, node, fullscreen);

        // The toolbar floats over the top of the viewport, which takes the cursor everywhere but on its controls
        if (HasToolbar && chrome)
        {
            using var viewport = node.Enter();
            using var toolbar = ui.Node().Absolute(left: 8, top: 8, right: 8).Height(28).Gap(6).AlignContentY(0.5f).Enter();
#if DEBUG
            ControlProbe.EnterSection("Toolbar");
#endif
            BuildToolbar(ui);
        }

        if (chrome)
        {
            BuildBesideViewport(ui);
        }

        viewRow.Dispose();

        if (!SidebarOnLeft && sidebar)
        {
            BuildSidebarColumn(ui);
        }

        if (!SidebarOnLeft && sidebarRoom)
        {
            ui.Node().Width(CurrentSidebarWidth + DividerWidth).ExpandHeight();
        }

        if (sidebar)
        {
            BuildDividerGrip(ui, rowNode.Rect);
        }

        if (rect.Width > 0 && rect.Height > 0 && (rect.Width != RequestedWidth || rect.Height != RequestedHeight))
        {
            lock (Sync)
            {
                RequestedWidth = rect.Width;
                RequestedHeight = rect.Height;
                RequestedVersion++;
            }

            Thread.Signal();
        }

        if (rect.Width == 0)
        {
            // Not laid out yet, so build again once the node has a size to render at
            ui.RequestFrame();
        }

        if (loading)
        {
            // Centered on the whole tab, over the sidebar's room
            using var loadingScope = ui.Node().Absolute(0, 0, 0, 0).Enter();
            LoadingText.Build(ui, CreatedAt, LoadingName, LoadingExtension, LoadStatus);
        }
        else
        {
            // Rounded like the group boxes beside it, square when it fills the screen
            var radius = fullscreen ? 0 : ViewportRadius;
            node.Texture(ShownFrame, new Vector4(0, 0, 1, 1), opaque: true, radius: radius);
        }
    }

    /// <summary>Switches to a newly finished frame, on the UI thread. Returns whether there was one.</summary>
    private bool TakePublishedFrame()
    {
        lock (Sync)
        {
            if (PublishedIndex < 0)
            {
                return false;
            }

            if (DisplayedIndex >= 0)
            {
                // Earlier frames sampled the old buffer; this fence follows them
                Outputs[DisplayedIndex].ReleaseFence = Gl.FenceSync(Gl.SYNC_GPU_COMMANDS_COMPLETE, 0);
                Gl.Flush();
            }
            else
            {
                RenderThread.Log("view opened to first frame shown", CreatedAt);
            }

            if (PublishedFence != 0)
            {
                Gl.WaitSync(PublishedFence, 0, Gl.TIMEOUT_IGNORED);
                Gl.DeleteSync(PublishedFence);
                PublishedFence = 0;
            }

            DisplayedIndex = PublishedIndex;
            ShownFrame.Show((uint)Outputs[PublishedIndex].Target!.Color!.Handle);
            PublishedIndex = -1;
#if DEBUG
            ReleaseShownWaiters();
#endif
        }

        if (Continuous && !Paused)
        {
            Invalidate();
        }
        else
        {
            // Render changes that arrived while this frame waited to be taken
            Thread.Signal();
        }

        return true;
    }

    /// <summary>Renders a new frame each time the UI takes the last one, for scenes that move on their own.</summary>
    protected virtual bool Continuous => false;

    /// <summary>Stops a continuous view while the window is unfocused, rendering one frame that shows it paused.</summary>
    private void UpdatePaused(Ui ui)
    {
        var paused = Continuous && !ui.WindowFocused;
#if DEBUG
        // Automation drives an unfocused window
        paused &= !AutomationClock.IsEnabled;
#endif

        if (paused != Paused)
        {
            Paused = paused;
            Invalidate();
        }
    }

    /// <summary>Ctrl+C copies the rendered image, F11 shows the view alone over the screen and Escape leaves that.</summary>
    private void HandleViewKeys(Ui ui, Node node, bool fullscreen)
    {
        var input = ui.Input;

        // A focused list or field may copy with Ctrl+C itself
        if (ui.KeysTaken || !node.OnHover())
        {
            return;
        }

        if (input.CtrlPressed(UiKey.C) && OperatingSystem.IsWindows())
        {
            CopyRequested = true;
            Invalidate();
        }

        if (input.Keys.Contains(UiKey.F11) || (fullscreen && input.Keys.Contains(UiKey.Escape)))
        {
            FullscreenView = fullscreen ? null : this;
            ui.Window.SetFullscreen(!fullscreen);
        }
    }

    /// <summary>Puts the frame just rendered on the clipboard. Call on the render thread.</summary>
    private static void CopyToClipboard(Framebuffer buffer)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var pixels = new byte[buffer.Width * buffer.Height * 4];
        GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, buffer.FboHandle);
        GL.ReadPixels(0, 0, buffer.Width, buffer.Height, PixelFormat.Bgra, PixelType.UnsignedByte, pixels);
        GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, 0);

        // Some apps read the alpha of a 32 bit bitmap, so make it opaque
        for (var i = 3; i < pixels.Length; i += 4)
        {
            pixels[i] = 255;
        }

        ClipboardImage.Set(pixels, buffer.Width, buffer.Height);
    }

    /// <summary>Marks the view as needing a new frame, after the state <see cref="Render"/> reads changed.</summary>
    protected void Invalidate()
    {
        lock (Sync)
        {
            RequestedVersion++;
        }

        Thread.Signal();
    }

    /// <summary>Puts the sidebar left of the view, as in a tab of its own, instead of right as in a package preview.</summary>
    public bool SidebarOnLeft { get; set; }

    /// <summary>File name for the sidebar header, shown in previews where no tab names the file.</summary>
    public string? HeaderName { get; set; }

    public AtlasImage HeaderIcon { get; set; }

    /// <summary>Narrowest the view beside the sidebar may get, and narrowest the sidebar may be dragged to, in logical pixels.</summary>
    private const float MinViewWidth = 320;
    private const float MinSidebarWidth = 220;

    /// <summary>Sidebar width the divider was dragged to, in logical pixels, or null for <see cref="SidebarWidth"/>.</summary>
    private float? DraggedSidebarWidth;
    private float? DragStartSidebarWidth;

    private float CurrentSidebarWidth => DraggedSidebarWidth ?? SidebarWidth;

    /// <summary>Whether a row of the given width in pixels fits the sidebar beside a usable view; a row not laid out yet fits.</summary>
    private bool HasRoomForSidebar(Ui ui, float rowWidth) => rowWidth == 0 || (rowWidth / ui.Scale) - CurrentSidebarWidth >= MinViewWidth;

    private void BuildSidebarColumn(Ui ui)
    {
#if DEBUG
        ControlProbe.EnterSection("Sidebar");
#endif
        if (!SidebarOnLeft)
        {
            BuildSidebarDivider(ui);
        }

        using (Sidebar.Begin(ui, CurrentSidebarWidth))
        {
            if (HeaderName != null)
            {
                Sidebar.FileHeader(ui, HeaderIcon, HeaderName);
            }

            using (Sidebar.BeginControls(ui))
            {
                BuildSidebar(ui);
            }

            if (GetSidebarFooter() is { } footer)
            {
                using (ui.Node().ExpandWidth().Padding(10, 8).Enter())
                {
                    Sidebar.Label(ui, footer);
                }
            }
        }

        if (SidebarOnLeft)
        {
            BuildSidebarDivider(ui);
        }
    }

    /// <summary>Width of the gap between the sidebar and the view, in logical pixels.</summary>
    private const float DividerWidth = 5;

    /// <summary>Logical pixels of the view's edge beside the divider that also grab it.</summary>
    private const float DividerViewReach = 16;

    /// <summary>Logical pixels of the sidebar's edge that also grab the divider under a finger, which leaves the scrollbar to the mouse.</summary>
    private const float DividerTouchSidebarReach = 12;

    /// <summary>Divider as laid out last frame, in framebuffer pixels, since a narrow row shrinks the sidebar below its width.</summary>
    private RectI DividerRect;

    private void BuildSidebarDivider(Ui ui)
    {
        var divider = ui.Node().Width(DividerWidth).ExpandHeight().Background(Theme.AppMiddle);
        DividerRect = divider.Rect;
    }

    /// <summary>
    /// Grab strip over the divider and the edges beside it, built after the sidebar and the view so it takes the cursor
    /// there. Dragging it resizes the sidebar, and it shows a line at the view's edge only then or on hover.
    /// </summary>
    private void BuildDividerGrip(Ui ui, RectI rowRect)
    {
        var rowWidth = rowRect.Width / ui.Scale;
        var sidebarReach = ui.Input.Touch ? DividerTouchSidebarReach : 0;
        var gripWidth = (int)ui.Px(sidebarReach + DividerViewReach) + DividerRect.Width;
        int gripLeft;
        int lineLeft;
        int shownSidebarWidth;

        if (SidebarOnLeft)
        {
            gripLeft = DividerRect.X - (int)ui.Px(sidebarReach);
            lineLeft = DividerRect.Right - 1 - gripLeft;
            shownSidebarWidth = DividerRect.X - rowRect.X;
        }
        else
        {
            gripLeft = DividerRect.X - (int)ui.Px(DividerViewReach);
            lineLeft = DividerRect.X - gripLeft;
            shownSidebarWidth = rowRect.Right - DividerRect.Right;
        }

        gripLeft -= rowRect.X;

        var divider = ui.Node().Absolute(left: gripLeft / ui.Scale, top: 0, bottom: 0).Width(Size.Pixels(gripWidth)).Cursor(UiCursor.ResizeHorizontal);
        var active = divider.OnHover();

        if (divider.OnDrag(out var delta))
        {
            DragStartSidebarWidth ??= shownSidebarWidth / ui.Scale;

            // A sidebar on the right grows as the divider moves left
            var change = SidebarOnLeft ? delta.X : -delta.X;
            var maxWidth = MathF.Max(MinSidebarWidth, rowWidth - MinViewWidth);
            DraggedSidebarWidth = Math.Clamp(DragStartSidebarWidth.Value + change, MinSidebarWidth, maxWidth);
            active = true;
        }
        else
        {
            DragStartSidebarWidth = null;
        }

        if (active)
        {
            using var scope = divider.Enter();
            ui.Node().Absolute(left: lineLeft / ui.Scale, top: 0, bottom: 0).Width(Size.Pixels(1)).Background(Theme.Accent);
        }
    }

    public abstract string TabName { get; }

    /// <inheritdoc cref="IResourceViewer.TakeLateTabs"/>
    public virtual List<ContentTab>? TakeLateTabs() => null;

    /// <inheritdoc cref="IResourceViewer.TakeTabRequest"/>
    public virtual IResourceViewer? TakeTabRequest() => null;

    /// <summary>Width of the sidebar in logical pixels; views with long parameter rows widen it.</summary>
    protected virtual float SidebarWidth => Sidebar.Width;

    /// <summary>Whether the view has toolbar controls over the top of it.</summary>
    protected virtual bool HasToolbar => false;

    /// <summary>Adds a pane to the right of the viewport.</summary>
    protected virtual void BuildBesideViewport(Ui ui)
    {
    }

    /// <summary>Builds the toolbar controls over the view, on the UI thread.</summary>
    protected virtual void BuildToolbar(Ui ui)
    {
    }

    /// <summary>Builds the controls in the sidebar, on the UI thread.</summary>
    protected abstract void BuildSidebar(Ui ui);

    /// <summary>Line pinned under the sidebar controls, such as the zoom or the move speed, or null for none.</summary>
    protected virtual string? GetSidebarFooter() => null;

    /// <summary>Reads input on the UI thread, calling <see cref="Invalidate"/> when the view changed.</summary>
    protected abstract void HandleInput(Ui ui, Node node);

    /// <summary>Creates the view's GL resources, on the render thread.</summary>
    protected abstract void Load(RendererContext context);

    /// <summary>Copies the UI state that <see cref="Render"/> reads, with the view locked against the UI thread.</summary>
    protected abstract void Snapshot();

    /// <summary>Draws a frame into <paramref name="target"/>, on the render thread.</summary>
    protected abstract void Render(RendererContext context, Framebuffer target);

    /// <summary>Releases the view's GL resources, on the render thread.</summary>
    protected abstract void Unload();

    /// <summary>Called by the render thread; renders when the view changed since its last frame.</summary>
    internal override void Update(RendererContext context)
    {
        if (!Loaded)
        {
            Loaded = true;

            try
            {
                Load(context);
            }
            catch (Exception e) when (e is InvalidDataException or NotSupportedException or InvalidOperationException)
            {
                Error = e.Message;
                Thread.WakeUi();
                return;
            }
            catch (Exception e)
            {
                // A file the parser does not expect fails its own view rather than the render thread
                Error = e.ToString();
                Thread.WakeUi();
                return;
            }
        }

        if (Error != null)
        {
            return;
        }

        if (Hidden && !HiddenTrimmed)
        {
            HiddenTrimmed = true;
            OnHidden(context);
        }

        int version, width, height, target;
        OutputBuffer output;
        nint releaseFence;

        lock (Sync)
        {
            // Keep a published frame until the UI takes it, which wakes this thread, so steady changes cannot starve the screen
            if (RequestedVersion == RenderedVersion || RequestedWidth == 0 || PublishedIndex >= 0)
            {
                return;
            }

            version = RequestedVersion;
            width = RequestedWidth;
            height = RequestedHeight;
            target = 1 - Math.Max(DisplayedIndex, 0);
            output = Outputs[target];
            releaseFence = output.ReleaseFence;
            output.ReleaseFence = 0;
            RenderPaused = Paused;
            Snapshot();
        }

        if (releaseFence != 0)
        {
            // On the GPU, which a wait on the CPU would leave idle while this frame is recorded
            GL.WaitSync(releaseFence, WaitSyncFlags.None, unchecked((long)ulong.MaxValue));
            GL.DeleteSync(releaseFence);
        }

        ReadFrameEnd(output);

        var buffer = output.Target;

        if (buffer == null)
        {
            buffer = Framebuffer.Prepare("RenderView", width, height, 0, ImageFormat.RGBA8888, null);
            buffer.Initialize();
            output.Target = buffer;
        }
        else if (buffer.Width != width || buffer.Height != height)
        {
            buffer.Resize(width, height, 0);
        }

#if DEBUG
        TakeFrameWaiters();
#endif
        HiddenTrimmed = false;
        Render(context, buffer);

        if (CopyRequested)
        {
            CopyRequested = false;
            CopyToClipboard(buffer);
        }

        if (output.FrameEndQuery == 0)
        {
            output.FrameEndQuery = GraphicsDevice.CreateQuery(QueryTarget.Timestamp, "RenderView Frame End");
        }

        GL.QueryCounter(output.FrameEndQuery, QueryCounterTarget.Timestamp);
        output.FrameEndPending = true;

        var fence = GL.FenceSync(SyncCondition.SyncGpuCommandsComplete, WaitSyncFlags.None);
        GL.Flush();
        GL.GetInteger64(GetPName.Timestamp, out output.PublishTime);

        if (SlowFrames)
        {
            GL.ClientWaitSync(fence, ClientWaitSyncFlags.None, long.MaxValue);
            GL.DeleteSync(fence);
            fence = 0;
        }

        bool shown;

        lock (Sync)
        {
            PublishedIndex = target;
            PublishedFence = fence;
            shown = DisplayedIndex >= 0;
#if DEBUG
            PublishFrameWaiters();
#endif
        }

        RenderedVersion = version;

        // The first frame replaces the loading screen, which takes a build
        if (shown)
        {
            AppHost.WakeToPresent();
        }
        else
        {
            Thread.WakeUi();
        }
    }

    /// <summary>
    /// Updates <see cref="SlowFrames"/> from how long the frame last drawn into the buffer ran on the GPU past its
    /// publishing, or has run so far when it has not completed yet.
    /// </summary>
    private void ReadFrameEnd(OutputBuffer output)
    {
        if (!output.FrameEndPending)
        {
            return;
        }

        output.FrameEndPending = false;
        GL.GetQueryObject(output.FrameEndQuery, GetQueryObjectParam.QueryResultAvailable, out int available);

        long end;

        if (available == 0)
        {
            GL.GetInteger64(GetPName.Timestamp, out end);
        }
        else
        {
            GL.GetQueryObject(output.FrameEndQuery, GetQueryObjectParam.QueryResult, out end);
        }

        SlowFrames = end - output.PublishTime > AppHost.RefreshInterval * 1e9;
    }

    /// <summary>Called by the render thread after the view closed.</summary>
    internal override void Release()
    {
        lock (OpenViewsLock)
        {
            OpenViews.Remove(this);
        }

        if (Loaded && Error == null)
        {
            Unload();
        }

        foreach (var output in Outputs)
        {
            output.Delete();
        }

        if (PublishedFence != 0)
        {
            GL.DeleteSync(PublishedFence);
        }
    }

    public void Dispose() => Close();
}
