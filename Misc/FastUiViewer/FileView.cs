using System.Diagnostics;
using System.Globalization;
using ValvePak;
using ValveResourceFormat;
using ValveResourceFormat.Utils;

namespace FastUi;

/// <summary>
/// A package entry opened in a tab: read and parsed on a worker thread, then shown by the viewer for its resource type.
/// </summary>
internal sealed class FileView : IDisposable
{
    private volatile bool done;
    private string[] InfoLines = [];

    public PackageEntry Entry { get; }

    /// <summary>Full path of the entry in its package.</summary>
    public string Path { get; }

    private readonly long StartedAt = Stopwatch.GetTimestamp();
    private readonly string LoadingLabel;
    public Resource? Resource { get; private set; }
    public string? Error { get; private set; }
    public double LoadMilliseconds { get; private set; }
    public bool Done => done;

    /// <summary>Read, and showing its viewer's first frame if it has a viewer.</summary>
    public bool IsReady => Done && (Error != null || (TriedViewer && (Viewer == null || Viewer.IsReady)));

    /// <summary>Viewer for the resource type, created on the GL thread once the resource is read.</summary>
    public IResourceViewer? Viewer { get; set; }

    private readonly Func<Resource, IResourceViewer?> CreateViewer;
    private bool TriedViewer;

    public FileView(Package package, PackageEntry entry, Action wake, Func<Resource, IResourceViewer?> createViewer)
    {
        Entry = entry;
        Path = entry.GetFullPath();
        LoadingLabel = "Loading " + entry.GetFileName();
        CreateViewer = createViewer;
        var thread = new Thread(() => Load(package, wake))
        {
            IsBackground = true,
            Name = "FileLoad",
        };
        thread.Start();
    }

    private void Load(Package package, Action wake)
    {
        var start = Stopwatch.GetTimestamp();

        try
        {
            package.ReadEntry(Entry, out byte[] bytes);
            var resource = new Resource { FileName = Path };
            resource.Read(new MemoryStream(bytes));
            Resource = resource;
            InfoLines = CreateInfoLines(resource);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or NotSupportedException or UnexpectedMagicException)
        {
            Error = e.Message;
        }

        LoadMilliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        done = true;
        wake();
    }

    private static string[] CreateInfoLines(Resource resource)
    {
        var lines = new List<string>
        {
            string.Create(CultureInfo.InvariantCulture, $"{resource.ResourceType}, version {resource.Version}"),
        };

        foreach (var block in resource.Blocks)
        {
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"{block.Type}  {block.Size} bytes at {block.Offset}"));
        }

        return [.. lines];
    }

    public void Build(Ui ui)
    {
        if (!Done)
        {
            LoadingText.Build(ui, StartedAt, LoadingLabel);
            return;
        }

        if (Error != null)
        {
            ui.CurrentNode.AlignContent(0.5f);
            ui.Text(Error).TextColor(Theme.ContrastSoft);
            return;
        }

        if (!TriedViewer)
        {
            TriedViewer = true;
            Viewer = CreateViewer(Resource!);
        }

        if (Viewer != null)
        {
            Viewer.Build(ui);
            return;
        }

        using var scroll = ui.Node().Expand().FlowDir(Axis.Y).Padding(12).Gap(4).ScrollY().Enter();

        foreach (var line in InfoLines)
        {
            ui.Text(line);
        }
    }

    public void Dispose()
    {
        Viewer?.Dispose();
        Resource?.Dispose();
    }
}

/// <summary>A viewer drawn inside a file tab.</summary>
internal interface IResourceViewer : IDisposable
{
    /// <summary>False while the viewer still has nothing to show, which holds back startup screenshots.</summary>
    bool IsReady => true;

    void Build(Ui ui);
}
