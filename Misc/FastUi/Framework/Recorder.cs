using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;

namespace FastUi;

/// <summary>
/// Records the presented frames at a fixed rate into a video through ffmpeg, from process start, with the scripted
/// cursor drawn in; frames repeat while nothing is presented, so the video runs in real time.
/// </summary>
internal sealed unsafe class Recorder : IDisposable
{
    public const int FrameRate = 30;

    private readonly string OutputPath;
    private readonly DateTime ProcessStart = Process.GetCurrentProcess().StartTime;
    private readonly BlockingCollection<byte[]?> Frames = new(boundedCapacity: 64);
    private readonly Thread Writer;
    private byte[]? Presented;
    private int Width;
    private int Height;
    private long FramesWritten;
    private double FirstFrameTime;

    /// <summary>Cursor position in framebuffer pixels and the time of the last click, for the drawn cursor.</summary>
    public float CursorX = -1;
    public float CursorY = -1;
    public double LastClickTime = double.NegativeInfinity;

    public Recorder(string outputPath)
    {
        OutputPath = outputPath;
        Writer = new Thread(WriteFrames) { Name = "Recorder" };
    }

    /// <summary>Seconds since the process started, the video's clock.</summary>
    public double Now => (DateTime.Now - ProcessStart).TotalSeconds;

    /// <summary>Reads the back buffer of a frame about to be presented.</summary>
    public void CapturePresented(int width, int height)
    {
        if (Presented == null)
        {
            FirstFrameTime = Now;
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Recording: first frame {FirstFrameTime * 1000:0} ms after process start"));
            Width = width;
            Height = height;
            Presented = new byte[width * height * 3];
            Writer.Start();
        }

        if (width != Width || height != Height)
        {
            return;
        }

        Gl.PixelStorei(Gl.PACK_ALIGNMENT, 1);

        fixed (byte* data = Presented)
        {
            Gl.ReadPixels(0, 0, width, height, Gl.RGB, Gl.UNSIGNED_BYTE, data);
        }
    }

    /// <summary>Writes the latest presented frame as many times as the time since the last write needs.</summary>
    public void Tick()
    {
        if (Presented == null)
        {
            return;
        }

        // Time before the first frame shows as black, so the video starts when the process does
        if (FramesWritten == 0)
        {
            var black = new byte[Presented.Length];

            for (var i = 0; i < (int)(FirstFrameTime * FrameRate); i++)
            {
                Frames.Add(black);
                FramesWritten++;
            }
        }

        var due = (long)(Now * FrameRate);

        if (FramesWritten >= due)
        {
            return;
        }

        var frame = (byte[])Presented.Clone();
        DrawCursor(frame);

        while (FramesWritten < due)
        {
            Frames.Add(frame);
            FramesWritten++;
        }
    }

    public void Finish(double holdSeconds)
    {
        var end = Now + holdSeconds;

        while (Now < end)
        {
            Tick();
            Thread.Sleep(1000 / FrameRate);
        }

        Frames.Add(null);
        Writer.Join();
    }

    public void Dispose() => Frames.Dispose();

    private void WriteFrames()
    {
        var arguments = string.Create(CultureInfo.InvariantCulture,
            $"-y -loglevel error -f rawvideo -pix_fmt rgb24 -s {Width}x{Height} -r {FrameRate} -i - -vf vflip -c:v libx264 -preset veryfast -crf 18 -pix_fmt yuv420p \"{OutputPath}\"");
        using var ffmpeg = Process.Start(new ProcessStartInfo("ffmpeg", arguments) { RedirectStandardInput = true })!;
        using var input = ffmpeg.StandardInput.BaseStream;

        while (Frames.Take() is { } frame)
        {
            input.Write(frame);
        }

        input.Close();
        ffmpeg.WaitForExit();
    }

    // Arrow cursor, 1 = black outline, 2 = white fill
    private static readonly string[] Arrow =
    [
        "1",
        "11",
        "121",
        "1221",
        "12221",
        "122221",
        "1222221",
        "12222221",
        "122222221",
        "1222222221",
        "12222222221",
        "122222211111",
        "1222122 1",
        "122112 21",
        "11   1221",
        "1    1221",
        "      11",
    ];

    private void DrawCursor(byte[] frame)
    {
        if (CursorX < 0)
        {
            return;
        }

        var x0 = (int)CursorX;
        var y0 = (int)CursorY;

        // A ring that grows and fades for a moment after each click
        var sinceClick = Now - LastClickTime;
        if (sinceClick is >= 0 and < 0.35)
        {
            var radius = 8 + (sinceClick * 40);
            var alpha = 1 - (sinceClick / 0.35);

            for (var dy = -24; dy <= 24; dy++)
            {
                for (var dx = -24; dx <= 24; dx++)
                {
                    var distance = Math.Abs(Math.Sqrt((dx * dx) + (dy * dy)) - radius);
                    if (distance < 2)
                    {
                        Blend(frame, x0 + dx, y0 + dy, 90, 170, 255, alpha * (1 - (distance / 2)));
                    }
                }
            }
        }

        for (var row = 0; row < Arrow.Length; row++)
        {
            for (var column = 0; column < Arrow[row].Length; column++)
            {
                var c = Arrow[row][column];
                if (c == '1')
                {
                    Blend(frame, x0 + column, y0 + row, 0, 0, 0, 1);
                }
                else if (c == '2')
                {
                    Blend(frame, x0 + column, y0 + row, 255, 255, 255, 1);
                }
            }
        }
    }

    private void Blend(byte[] frame, int x, int y, byte r, byte g, byte b, double alpha)
    {
        if (x < 0 || y < 0 || x >= Width || y >= Height)
        {
            return;
        }

        // GL rows run bottom to top
        var i = (((Height - 1 - y) * Width) + x) * 3;
        frame[i] = (byte)((frame[i] * (1 - alpha)) + (r * alpha));
        frame[i + 1] = (byte)((frame[i + 1] * (1 - alpha)) + (g * alpha));
        frame[i + 2] = (byte)((frame[i + 2] * (1 - alpha)) + (b * alpha));
    }
}
