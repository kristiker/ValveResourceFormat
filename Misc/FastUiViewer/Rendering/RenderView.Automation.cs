#if DEBUG
using System.Collections.Concurrent;

namespace FastUi;

/// <summary>Lets automation wait until the window shows a frame rendered after its request.</summary>
internal abstract partial class RenderView
{
    private readonly ConcurrentQueue<TaskCompletionSource> FrameWaiters = new();

    // Render size automation asked for, in pixels; zero follows the window
    private volatile int FixedWidth;
    private volatile int FixedHeight;

    /// <summary>Renders at an exact size, capped to the viewport, or follows the window again with zeros.</summary>
    public void AutomationSetViewport(int width, int height)
    {
        FixedWidth = width;
        FixedHeight = height;
    }

    /// <summary>The render size of the last layout, which a fixed size caps to the viewport.</summary>
    public (int Width, int Height) AutomationViewport => (RequestedWidth, RequestedHeight);

    /// <summary>Shrinks the viewport node to the fixed render size, at its top left.</summary>
    private RectI FixViewportSize(Ui ui, ref Node node, RectI rect)
    {
        if (FixedWidth == 0 || rect.Width == 0)
        {
            return rect;
        }

        var width = Math.Min(FixedWidth, rect.Width);
        var height = Math.Min(FixedHeight, rect.Height);

        using (node.Enter())
        {
            node = ui.Node().Absolute(left: 0, top: 0).Width(width).Height(height).Clip();
        }

        return node.Rect;
    }

    // Waiters of the frame the render thread draws now
    private readonly List<TaskCompletionSource> RenderingWaiters = [];

    // Waiters of a published frame, released when the UI displays it; guarded by Sync
    private readonly List<TaskCompletionSource> ShownWaiters = [];

    /// <summary>Completes once the window shows a frame rendered after this call.</summary>
    public Task AutomationNextFrame()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        FrameWaiters.Enqueue(done);
        Invalidate();
        return done.Task;
    }

    /// <summary>Takes the waiters the frame about to render answers; called on the render thread.</summary>
    private void TakeFrameWaiters()
    {
        while (FrameWaiters.TryDequeue(out var waiter))
        {
            RenderingWaiters.Add(waiter);
        }
    }

    /// <summary>Hands the waiters of the rendered frame to the UI; called on the render thread under Sync.</summary>
    private void PublishFrameWaiters()
    {
        ShownWaiters.AddRange(RenderingWaiters);
        RenderingWaiters.Clear();
    }

    /// <summary>Called on the UI thread, under Sync, when it displays a published frame.</summary>
    private void ReleaseShownWaiters()
    {
        foreach (var waiter in ShownWaiters)
        {
            waiter.SetResult();
        }

        ShownWaiters.Clear();
    }
}
#endif
