using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Logging.Abstractions;
using OpenTK.Graphics.OpenGL;
using OpenTK.Windowing.GraphicsLibraryFramework;
using ValveResourceFormat.IO;
using ValveResourceFormat.Renderer;

namespace FastUi;

/// <summary>
/// Owns a GL context shared with the UI and the VRF renderer on it, rendering its <see cref="RenderView"/>s on its own
/// thread whenever one changed. Each tab gets its own, so several views render at once; the thread ends once its views closed.
/// </summary>
internal sealed unsafe class RenderThread : IDisposable
{
    private readonly SharedGlContext GlContext;
    private readonly Action WakeUiAction;
    private readonly AutoResetEvent Work = new(false);
    private readonly List<RenderView> Views = [];
    private readonly List<RenderView> Pending = [];
    private volatile bool finished;

    private static readonly Lock BindingsLock = new();
    private static bool BindingsLoaded;

    /// <summary>Startup timings and errors for the console tab.</summary>
    public ConcurrentQueue<string> Messages { get; } = new();

    public RenderThread(IHostWindow window, Action wakeUi)
    {
        WakeUiAction = wakeUi;
        var start = Stopwatch.GetTimestamp();
        GlContext = window.CreateSharedContext();
        Log("shared GL context created", start);

        var thread = new Thread(Run)
        {
            IsBackground = true,
            Name = "Render",
        };
        thread.Start();
    }

    public void Add(RenderView view)
    {
        lock (Pending)
        {
            Pending.Add(view);
        }

        Signal();
    }

    /// <summary>Wakes the thread to render views that changed.</summary>
    public void Signal() => Work.Set();

    /// <summary>Wakes the UI thread to show a finished frame.</summary>
    public void WakeUi() => WakeUiAction();

    private void Run()
    {
        GlContext.MakeCurrent();

        // Entry points are the same for every context of the share group, so load them once per process
        lock (BindingsLock)
        {
            if (!BindingsLoaded)
            {
                var bindingsStart = Stopwatch.GetTimestamp();
                GL.LoadBindings(new GLFWBindingsContext());
                BindingsLoaded = true;
                Log("GL bindings loaded", bindingsStart);
            }
        }

        var start = Stopwatch.GetTimestamp();

        using (var loader = new GameFileLoader(null, null))
        using (var context = new RendererContext(loader, NullLogger.Instance))
        {
            context.Device.CreateContext().Begin();
            GLEnvironment.Initialize(NullLogger.Instance);
            GLEnvironment.SetDefaultRenderState();
            Log("renderer context ready", start);

            RenderUntilViewsClose(context);
        }

        GLFW.MakeContextCurrent(null);
        finished = true;
        WakeUiAction();
    }

    private void RenderUntilViewsClose(RendererContext context)
    {
        var hadViews = false;

        while (!hadViews || Views.Count > 0)
        {
            Work.WaitOne();

            lock (Pending)
            {
                Views.AddRange(Pending);
                Pending.Clear();
            }

            hadViews |= Views.Count > 0;

            for (var i = Views.Count - 1; i >= 0; i--)
            {
                var view = Views[i];

                if (view.Closed)
                {
                    view.Release();
                    Views.RemoveAt(i);
                    continue;
                }

                view.RenderIfChanged(context);
            }
        }
    }

    /// <summary>Destroys the GL context once the thread ended, from the main thread. Returns true when done.</summary>
    public bool TryDispose()
    {
        if (!finished)
        {
            return false;
        }

        Dispose();
        return true;
    }

    /// <summary>Destroys the GL context; only valid once the thread ended, see <see cref="TryDispose"/>.</summary>
    public void Dispose()
    {
        GlContext.Dispose();
        Work.Dispose();
    }

    public void Log(string what, long start)
    {
        var message = string.Create(CultureInfo.InvariantCulture, $"Renderer: {what} in {Stopwatch.GetElapsedTime(start).TotalMilliseconds:0.0} ms");
        Messages.Enqueue(message);
        Console.WriteLine(message);
        WakeUiAction();
    }
}
