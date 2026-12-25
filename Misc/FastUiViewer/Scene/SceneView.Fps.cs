using System.Diagnostics;
using OpenTK.Graphics.OpenGL;
using ValveResourceFormat.Renderer;
using ValveResourceFormat.Utils;

namespace FastUi;

internal abstract partial class SceneView
{
    private static readonly TimeSpan FpsUpdateTime = TimeSpan.FromSeconds(0.1);

    // Render thread state
    private readonly float[] FrameTimes = new float[30];
    private int FrameTimeNext;
    private int FrameTimeCount;
    private long LastFpsUpdate;
    private readonly TextRenderer.TextBuffer FpsText = new("FPS: 10000  CPU: 10000.0ms  GPU: 10000.0ms");

    /// <summary>Time elapsed queries of this frame and the last, swapped each frame.</summary>
    private int FrameQuery;
    private int LastFrameQuery;
    private bool FrameQueryActive;
    private bool LastFrameQueryEnded;
    private float GpuTime;

    /// <summary>Draws text in the lower left corner of the viewport, on the given line counted from the bottom.</summary>
    protected void DrawLowerCornerText(Camera camera, TextRenderer.TextMemory text, Color32 color, int lineFromBottom = 0)
    {
        Text!.AddText(new TextRenderer.TextRenderRequest
        {
            X = 2f,
            Y = camera.WindowSize.Y - 4f - (lineFromBottom * 14.5f),
            Scale = 12.5f,
            Color = color,
            Text = text,
        });
    }

    private void BeginFrameQuery()
    {
        if (!AppSettings.DisplayFps)
        {
            return;
        }

        if (FrameQuery == 0)
        {
            FrameQuery = GraphicsDevice.CreateQuery(QueryTarget.TimeElapsed, "Frame Time Query");
            LastFrameQuery = GraphicsDevice.CreateQuery(QueryTarget.TimeElapsed, "Frame Time Query");
            LastFrameQueryEnded = false;
        }
        else
        {
            LastFrameQueryEnded = true;
        }

        (FrameQuery, LastFrameQuery) = (LastFrameQuery, FrameQuery);
        GL.BeginQuery(QueryTarget.TimeElapsed, FrameQuery);
        FrameQueryActive = true;
    }

    private void EndFrameQuery()
    {
        if (FrameQueryActive)
        {
            GL.EndQuery(QueryTarget.TimeElapsed);
            FrameQueryActive = false;
        }
    }

    /// <summary>Frames per second and the CPU and GPU time of a frame, averaged over the last frames.</summary>
    private void AddFpsText(Camera camera, float frameTime, long frameStart)
    {
        if (!FrameQueryActive)
        {
            return;
        }

        // Zero length frames, the first after resuming, would inflate the average
        if (frameTime > 0f)
        {
            FrameTimes[FrameTimeNext++] = frameTime;
            FrameTimeNext %= FrameTimes.Length;
            FrameTimeCount = Math.Min(FrameTimeCount + 1, FrameTimes.Length);
        }

        var now = Stopwatch.GetTimestamp();

        if (FrameTimeCount > 0 && Stopwatch.GetElapsedTime(LastFpsUpdate, now) >= FpsUpdateTime)
        {
            ReadGpuTime();
            var frameTimeSum = 0f;

            for (var i = 0; i < FrameTimeCount; i++)
            {
                frameTimeSum += FrameTimes[i];
            }

            var fps = FrameTimeCount / frameTimeSum;
            var cpuTime = Stopwatch.GetElapsedTime(frameStart, now).TotalMilliseconds;
            LastFpsUpdate = now;
            FpsText.Format($"FPS: {fps,-3:0}  CPU: {cpuTime,-4:0.0}ms  GPU: {GpuTime,-4:0.0}ms");
        }

        DrawLowerCornerText(camera, FpsText, Color32.White);
    }

    /// <summary>Updates <see cref="GpuTime"/> in milliseconds from the last frame's query, once its result is in.</summary>
    private void ReadGpuTime()
    {
        if (!LastFrameQueryEnded)
        {
            return;
        }

        GL.GetQueryObject(LastFrameQuery, GetQueryObjectParam.QueryResultAvailable, out int available);

        if (available == 0)
        {
            return;
        }

        GL.GetQueryObject(LastFrameQuery, GetQueryObjectParam.QueryResult, out long nanoseconds);
        GpuTime = nanoseconds / 1_000_000f;
    }

    private void DeleteFrameQueries()
    {
        if (FrameQuery != 0)
        {
            GL.DeleteQuery(FrameQuery);
            GL.DeleteQuery(LastFrameQuery);
            FrameQuery = 0;
            LastFrameQuery = 0;
        }
    }
}
