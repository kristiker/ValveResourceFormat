using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Logging.Abstractions;
using OpenTK;
using OpenTK.Graphics.OpenGL;
using SDL;
using ValveResourceFormat.IO;
using ValveResourceFormat.Renderer;

namespace FastUi;

/// <summary>
/// Owns a GL context shared with the UI and runs the VRF renderer on a dedicated thread, updating each
/// <see cref="RenderClient"/> that changed. Each tab gets one, so views render concurrently; the thread ends once all
/// clients close.
/// </summary>
internal sealed unsafe class RenderThread : IDisposable
{
    private readonly GlWindow GlContext;
    private readonly Action WakeUiAction;
    private readonly AutoResetEvent Work = new(false);
    private readonly List<RenderClient> Views = [];
    private readonly List<RenderClient> Pending = [];
    private volatile bool Finished;
    private volatile bool KeptAlive;
    private volatile bool Stopping;

    private static readonly Lock BindingsLock = new();
    private static bool BindingsLoaded;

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

    public void Add(RenderClient view)
    {
        lock (Pending)
        {
            Pending.Add(view);
        }

        Signal();
    }

    /// <summary>Keeps the thread running while it has no clients, for a pane that swaps one view for the next.</summary>
    public void KeepAlive() => KeptAlive = true;

    /// <summary>Ends the thread once its clients closed, also when kept alive.</summary>
    public void Stop()
    {
        Stopping = true;
        Signal();
    }

    /// <summary>Wakes the thread to render views that changed.</summary>
    public void Signal() => Work.Set();

    /// <summary>Builds the UI again, for state a view published.</summary>
    public void WakeUi() => WakeUiAction();

    private sealed class BindingsContext : IBindingsContext
    {
        public nint GetProcAddress(string procName) => SDL3.SDL_GL_GetProcAddress(procName);
    }

    private void Run()
    {
        GlContext.MakeCurrent();

        // Entry points are the same for every context of the share group, so load them once per process
        lock (BindingsLock)
        {
            if (!BindingsLoaded)
            {
                var bindingsStart = Stopwatch.GetTimestamp();
                GL.LoadBindings(new BindingsContext());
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

        GlWindow.Release();
        Finished = true;
        WakeUiAction();
    }

    private void RenderUntilViewsClose(RendererContext context)
    {
        var hadViews = false;

        while (Views.Count > 0 || !(Stopping || (hadViews && !KeptAlive)))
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

                view.Update(context);
            }
        }
    }

    /// <summary>Destroys the GL context once the thread ended, from the main thread. Returns true when done.</summary>
    public bool TryDispose()
    {
        if (!Finished)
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

    public static void Log(string what, long start)
    {
        FastUi.Log.Debug("Renderer", string.Create(CultureInfo.InvariantCulture, $"{what} in {Stopwatch.GetElapsedTime(start).TotalMilliseconds:0.0} ms"));
    }
}
