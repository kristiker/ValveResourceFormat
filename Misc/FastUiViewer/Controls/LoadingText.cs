using System.Diagnostics;

namespace FastUi;

/// <summary>
/// Source 2 Viewer's loading screen: the file type icon, the file name, what the load waits on and a moving bar,
/// shown only once a load runs long enough to notice, so quick loads never flash it.
/// </summary>
internal static class LoadingText
{
    private const double Delay = 0.2;
    private const float IconSize = 72;
    private const float BarWidth = 300;
    private const float BarHeight = 6;
    private const float BarSegment = 90;

    // Seconds for the moving segment to cross the bar
    private const double BarPeriod = 1.4;

    /// <param name="startTimestamp">When the load started, from <see cref="Stopwatch.GetTimestamp"/>.</param>
    /// <param name="text">The file name, or what is being done.</param>
    /// <param name="extension">Extension of the file for its type icon, without the dot.</param>
    /// <param name="status">What the load waits on, under the name.</param>
    public static void Build(Ui ui, long startTimestamp, string text, string? extension = null, string? status = null)
    {
        var elapsed = Stopwatch.GetElapsedTime(startTimestamp).TotalSeconds;

        if (elapsed < Delay)
        {
            ui.RequestFrameIn(Delay - elapsed);
            return;
        }

        ui.CurrentNode.AlignContent(0.5f);
        using var column = ui.Node().FlowDir(Axis.Y).Gap(10).AlignContentX(0.5f).Enter();

        if (extension != null)
        {
            ui.Node(IconSize, IconSize).MarginBottom(4).Image(Sidebar.Icons.ForExtension(extension, (int)ui.Px(IconSize)));
        }

        ui.Text(text).TextColor(Theme.Contrast);

        if (status != null)
        {
            ui.Text(status).TextColor(Theme.ContrastSoft);
        }

        // Moves the segment from off the left edge to off the right, cut to the track
        var phase = (float)(elapsed % BarPeriod / BarPeriod);
        var start = phase * (BarWidth + BarSegment) - BarSegment;
        var left = MathF.Max(start, 0);
        var right = MathF.Min(start + BarSegment, BarWidth);
        var bar = ui.Node(BarWidth, BarHeight).MarginTop(4).Background(Theme.Border, BarHeight / 2);

        if (right > left)
        {
            bar.FillRect(left, 0, right - left, BarHeight, Theme.Accent, BarHeight / 2);
        }

        ui.RequestFrame();
    }
}
