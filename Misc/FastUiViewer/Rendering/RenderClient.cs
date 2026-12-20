using ValveResourceFormat.Renderer;

namespace FastUi;

/// <summary>Work that a <see cref="RenderThread"/> runs with its renderer each time the thread is signalled.</summary>
internal abstract class RenderClient
{
    protected RenderClient(RenderThread thread)
    {
        Thread = thread;
        thread.Add(this);
    }

    protected RenderThread Thread { get; }

    /// <summary>Set once closed; the render thread then releases the client's GL objects.</summary>
    public bool Closed { get; private set; }

    /// <summary>Does any pending work, on the render thread.</summary>
    internal abstract void Update(RendererContext context);

    /// <summary>Releases GL objects after the client closed, on the render thread.</summary>
    internal abstract void Release();

    /// <summary>Closes the client from the UI thread.</summary>
    protected void Close()
    {
        Closed = true;
        Thread.Signal();
    }
}
