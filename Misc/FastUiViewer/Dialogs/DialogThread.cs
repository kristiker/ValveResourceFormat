using System.Collections.Concurrent;
using System.Runtime.Versioning;

namespace FastUi;

/// <summary>
/// Shows native modal dialogs one at a time on a thread of their own, so every window keeps drawing while one is open.
/// The owner window is disabled while a dialog shows, as for a dialog opened on the UI thread.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class DialogThread
{
    private static readonly BlockingCollection<Action> Queue = new();
    private static Thread? Worker;

    /// <summary>Runs <paramref name="show"/> on the dialog thread, then <paramref name="done"/> with its result on the UI thread.</summary>
    public static void Run<T>(Func<T> show, Action<T> done)
    {
        if (Worker == null)
        {
            Worker = new Thread(static () =>
            {
                foreach (var work in Queue.GetConsumingEnumerable())
                {
                    work();
                }
            })
            {
                IsBackground = true,
                Name = "Dialogs",
            };

            // The shell file and folder dialogs are COM objects that need a single threaded apartment
            Worker.SetApartmentState(ApartmentState.STA);
            Worker.Start();
        }

        Queue.Add(() =>
        {
            var result = show();
            AppHost.Post(() => done(result));
        });
    }
}
