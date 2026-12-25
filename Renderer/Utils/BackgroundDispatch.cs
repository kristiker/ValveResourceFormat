using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Threading;

namespace ValveResourceFormat.Renderer.Utils;

/// <summary>
/// Runs an <see cref="IParallelWork"/> across the thread pool in the background, for the caller to go on and
/// wait for it later, without allocating.
/// </summary>
public sealed class BackgroundDispatch : IThreadPoolWorkItem, IDisposable
{
    private readonly ParallelDispatch dispatch = new(chunkSize: 1);
    private readonly ManualResetEventSlim done = new(true);

    private IParallelWork? work;
    private int count;
    private Exception? exception;

    /// <summary>Gets whether work was started and not waited for yet.</summary>
    public bool IsRunning { get; private set; }

    /// <summary>Gets the milliseconds the last run took on the pool.</summary>
    public double ElapsedMilliseconds { get; private set; }

    /// <summary>Starts running <paramref name="work"/> over <c>[0, count)</c>, each index on any pool thread.</summary>
    /// <param name="work">Work to run, held until <see cref="Wait"/>.</param>
    /// <param name="count">Number of indices to run.</param>
    public void Start(IParallelWork work, int count)
    {
        Debug.Assert(!IsRunning, "The previous run was not waited for.");

        this.work = work;
        this.count = count;
        exception = null;
        IsRunning = true;
        done.Reset();

        ThreadPool.UnsafeQueueUserWorkItem(this, preferLocal: false);
    }

    /// <summary>Waits for the work <see cref="Start"/> started, rethrowing an exception it threw. Does nothing when none runs.</summary>
    public void Wait()
    {
        if (!IsRunning)
        {
            return;
        }

        done.Wait();

        IsRunning = false;
        work = null;

        if (exception is { } thrown)
        {
            exception = null;
            ExceptionDispatchInfo.Throw(thrown);
        }
    }

    void IThreadPoolWorkItem.Execute()
    {
        var start = Stopwatch.GetTimestamp();

        try
        {
            dispatch.Run(work!, count);
        }
        catch (Exception thrown)
        {
            // Rethrown by Wait; escaping a pool thread would take the process down
            exception = thrown;
        }
        finally
        {
            ElapsedMilliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            done.Set();
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        dispatch.Dispose();
        done.Dispose();
    }
}
