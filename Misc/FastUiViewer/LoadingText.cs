using System.Diagnostics;

namespace FastUi;

/// <summary>Loading message shown only once a load runs long enough to notice, so quick loads never flash it.</summary>
internal static class LoadingText
{
    private const double Delay = 0.2;

    /// <param name="startTimestamp">When the load started, from <see cref="Stopwatch.GetTimestamp"/>.</param>
    public static void Build(Ui ui, long startTimestamp, string text)
    {
        var elapsed = Stopwatch.GetElapsedTime(startTimestamp).TotalSeconds;

        if (elapsed < Delay)
        {
            ui.RequestFrameIn(Delay - elapsed);
            return;
        }

        ui.CurrentNode.AlignContent(0.5f);
        ui.Text(text).TextColor(Theme.ContrastSoft);
    }
}
