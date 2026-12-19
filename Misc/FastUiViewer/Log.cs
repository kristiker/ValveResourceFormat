using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Text;

namespace FastUi;

/// <summary>Messages for the console tab, written from any thread in the format of Source 2 Viewer.</summary>
internal static class Log
{
    public enum Category
    {
        Debug,
        Info,
        Warn,
        Error,
    }

    /// <summary>A line of a logged message; <see cref="Prefix"/> is its time and component on the first line, empty on the rest.</summary>
    public sealed record Line(Category Category, string Prefix, string Text);

    private static readonly ConcurrentQueue<Line> Pending = new();

    /// <summary>Requests a frame so the console shows new messages, called from the thread that logs.</summary>
    public static Action? Wake { get; set; }

    public static void Debug(string component, string message) => Write(Category.Debug, component, message);

    public static void Info(string component, string message) => Write(Category.Info, component, message);

    public static void Warn(string component, string message) => Write(Category.Warn, component, message);

    public static void Error(string component, string message) => Write(Category.Error, component, message);

    public static void Write(Category category, string component, string message)
    {
        var prefix = string.Create(CultureInfo.InvariantCulture, $"[{DateTime.Now:HH:mm:ss.fff}] [{component}] ");

        foreach (var range in message.AsSpan().Split('\n'))
        {
            Pending.Enqueue(new Line(category, prefix, message[range].TrimEnd('\r')));
            prefix = string.Empty;
        }

        Wake?.Invoke();
    }

    /// <summary>Takes the oldest message not yet shown.</summary>
    public static bool TryTake([NotNullWhen(true)] out Line? line) => Pending.TryDequeue(out line);

    /// <summary>Logs what is written to standard output and error, still passing it on to the original streams.</summary>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The writers serve the console for the whole process")]
    public static void CaptureConsole()
    {
        Console.SetOut(new ConsoleWriter(Category.Info, Console.Out));
        Console.SetError(new ConsoleWriter(Category.Error, Console.Error));
    }

    private sealed class ConsoleWriter(Category category, TextWriter original) : TextWriter
    {
        public override Encoding Encoding => Encoding.UTF8;

        public override void WriteLine(string? value)
        {
            original.WriteLine(value);

            if (value != null)
            {
                Log.Write(category, "Console", value);
            }
        }
    }
}
