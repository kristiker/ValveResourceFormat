using System.Diagnostics;
using System.Globalization;
using System.Text;
using ValvePak;
using ValveResourceFormat;
using ValveResourceFormat.Blocks;
using ValveResourceFormat.IO;
using ValveResourceFormat.ResourceTypes;
using ValveResourceFormat.Utils;

namespace FastUi;

/// <summary>
/// A package entry opened in a tab: read and parsed on a worker thread, then shown as sub-tabs like Source 2 Viewer's:
/// the viewer for its resource type, each block as text, and reconstructed source files. Files that are not resources
/// show with the tabs of their format, see FileView.Formats.cs, or as text and hex. A package preview with a viewer
/// shows only the viewer.
/// </summary>
internal sealed partial class FileView : IDisposable
{
    private volatile bool Finished;

    /// <summary>Package entry the file was read from, or null for a file on disk.</summary>
    public PackageEntry? Entry { get; }

    /// <summary>Full path of the entry in its package, or of the file on disk.</summary>
    public string Path { get; }

    private readonly long StartedAt = Stopwatch.GetTimestamp();
    private readonly string FileName;
    private readonly string Extension;
    private readonly Action Wake;
    private readonly bool IsPreview;
    private readonly List<ContentTab> Tabs = [];
    private int SelectedTab;

    public Resource? Resource { get; private set; }
    public string? Error { get; private set; }
    public double LoadMilliseconds { get; private set; }
    public bool Done => Finished;

#if DEBUG
    /// <summary>Names of the inner tabs, for automation.</summary>
    public string[] SubTabNames => [.. Tabs.Select(static tab => tab.Name)];

    public string? SelectedSubTabName => SelectedTab < Tabs.Count ? Tabs[SelectedTab].Name : null;

    /// <summary>Selects the inner tab named <paramref name="name"/>; returns false when there is none.</summary>
    public bool SelectSubTab(string name)
    {
        var index = Tabs.FindIndex(tab => tab.Name == name);

        if (index < 0)
        {
            return false;
        }

        SelectedTab = index;
        return true;
    }

#endif
    /// <summary>Whether the file is read and a viewer, when there is one, shows a first frame.</summary>
    public bool IsReady => Done && (Error != null || (TriedViewer && (Viewer == null || Viewer.IsReady)));

    /// <summary>Opens a file the resource refers to by its path, from the References tab.</summary>
    public Action<string>? OpenReference { get; init; }

    /// <summary>Viewer for the resource type, created on the GL thread once the resource is read.</summary>
    public IResourceViewer? Viewer { get; set; }

    private readonly Func<Resource, IResourceViewer?> CreateViewer;
    private bool TriedViewer;

    public FileView(Package package, PackageEntry entry, Action wake, Func<Resource, IResourceViewer?> createViewer, bool isPreview = false)
        : this(entry.GetFullPath(), entry.GetFileName(), package, entry, () => ReadEntry(package, entry), wake, createViewer, isPreview)
    {
    }

    /// <summary>Opens a file on disk.</summary>
    public FileView(string path, Action wake, Func<Resource, IResourceViewer?> createViewer)
        : this(path, System.IO.Path.GetFileName(path), null, null, () => File.ReadAllBytes(path), wake, createViewer, isPreview: false)
    {
    }

    private FileView(string path, string fileName, Package? package, PackageEntry? entry, Func<byte[]> read, Action wake, Func<Resource, IResourceViewer?> createViewer, bool isPreview)
    {
        SourcePackage = package;
        Entry = entry;
        Path = path;
        FileName = fileName;
        Extension = System.IO.Path.GetExtension(fileName).TrimStart('.');
        CreateViewer = createViewer;
        Wake = wake;
        IsPreview = isPreview;
        var thread = new Thread(() => Load(read))
        {
            IsBackground = true,
            Name = "FileLoad",
        };
        thread.Start();
    }

    private static bool IsMeshBuffer(BlockType type) => type is BlockType.MVTX or BlockType.MIDX or BlockType.MADJ or BlockType.MSLT;

    private static byte[] ReadEntry(Package package, PackageEntry entry)
    {
        package.ReadEntry(entry, out byte[] bytes);
        return bytes;
    }

    private void Load(Func<byte[]> read)
    {
        var start = Stopwatch.GetTimestamp();

        try
        {
            var bytes = read();
            var format = DetectFormat(bytes);

            if (format == FileFormat.Resource)
            {
                var resource = new Resource { FileName = Path };
                resource.Read(new MemoryStream(bytes));
                Resource = resource;
                AddResourceTabs(resource, file: bytes);
            }
            else if (format == FileFormat.Unknown)
            {
                AddFileTabs(bytes);
            }
            else
            {
                AddFormatTabs(format, bytes);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException or UnexpectedMagicException)
        {
            Error = e.Message;
        }

        LoadMilliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        Finished = true;
        Wake();
    }

    private void AddFileTabs(byte[] bytes)
    {
        var text = TextDecoding.GetTextFromBytes(bytes);

        if (text != null)
        {
            Tabs.Add(new ContentTab("Text", () => new TextLines(text)));
        }

        Tabs.Add(new ContentTab("Hex", () => new HexLines(bytes)));
    }

    private void AddResourceTabs(Resource resource, byte[] file)
    {
        var counts = new Dictionary<BlockType, int>();

        foreach (var block in resource.Blocks)
        {
            counts[block.Type] = counts.GetValueOrDefault(block.Type) + 1;
        }

        var added = new HashSet<BlockType>();

        foreach (var block in resource.Blocks)
        {
            var count = counts[block.Type];

            // Models repeat their per mesh blocks, so these share one tab
            if (count > 1)
            {
                if (added.Add(block.Type))
                {
                    var type = block.Type;
                    var name = string.Create(CultureInfo.InvariantCulture, $"{type} ({count})");
                    Tabs.Add(new ContentTab(name, () => RepeatedBlockLines(resource, type)));
                }

                continue;
            }

            if (block is ResourceExtRefList references)
            {
                Tabs.Add(new ContentTab("References", null) { Viewer = new ReferenceTree(references) { OpenFile = OpenReference } });
                continue;
            }

            if (block is ResourceIntrospectionManifest manifest)
            {
                AddIntrospectionTabs(manifest);
            }

            var shown = block;
            Tabs.Add(new ContentTab(block.Type.ToString(), () => BlockLines(file, shown)));

            if (block.Type == BlockType.DATA)
            {
                SelectedTab = Tabs.Count - 1;
            }
        }

        AddReconstructedTabs(resource);
    }

    private void AddReconstructedTabs(Resource resource)
    {
        switch (resource.ResourceType)
        {
            case ResourceType.Sound when resource.DataBlock is Sound { Sentence: { } sentence }:
                Tabs.Add(new ContentTab("Reconstructed phonemes", () => new TextLines(sentence.ToValveSentence())));
                break;
            case ResourceType.Material:
                Tabs.Add(new ContentTab("Reconstructed vmat", () => new TextLines(new MaterialExtract(resource).ToValveMaterial())));
                break;
            case ResourceType.EntityLump when resource.DataBlock is EntityLump entityLump:
                Tabs.Insert(0, new ContentTab("Entities-Text", () => new TextLines(entityLump.ToEntityDumpString())));
                Tabs.Add(new ContentTab("FGD", () => new TextLines(entityLump.ToForgeGameData())));
                SelectedTab = 0;
                break;
            case ResourceType.PostProcessing when resource.DataBlock is PostProcessing postProcessing:
                Tabs.Add(new ContentTab("Reconstructed vpost", () => new TextLines(postProcessing.ToValvePostProcessing())));
                break;
            case ResourceType.Texture:
            {
                var textureExtract = new TextureExtract(resource);
                Tabs.Add(new ContentTab("Reconstructed vtex", () => new TextLines(textureExtract.ToValveTexture())));

                // Sprite sheets also reconstruct the mks that lists their frames
                if (textureExtract.TryGetMksData(out _, out var mks))
                {
                    Tabs.Add(new ContentTab("Reconstructed mks", () => new TextLines(mks)));
                }

                break;
            }
            case ResourceType.Panorama when resource.DataBlock is Panorama { Images.Count: > 0 } panorama:
                Tabs.Insert(0, PanoramaImagesTab(panorama));
                SelectedTab++;
                break;
            case ResourceType.ParticleSnapshot when !FileExtract.IsChildResource(resource):
                Tabs.Add(new ContentTab("Reconstructed vsnap", () => new TextLines(new SnapshotExtract(resource).ToValveSnap())));
                break;
        }
    }

    private static ILineSource BlockLines(byte[] file, Block block)
    {
        // Mesh buffers are compressed binary blobs whose layout is described in CTRL
        if (IsMeshBuffer(block.Type))
        {
            return BlockBytes(file, block);
        }

        try
        {
            return new TextLines(block.ToString() ?? string.Empty);
        }
        catch (Exception e) when (e is InvalidDataException or NotImplementedException or NotSupportedException or InvalidOperationException)
        {
            return BlockBytes(file, block);
        }
    }

    private static ILineSource BlockBytes(byte[] file, Block block)
    {
        var bytes = file.AsSpan((int)block.Offset, (int)block.Size).ToArray();
        var text = TextDecoding.GetTextFromBytes(bytes);
        return text != null ? new TextLines(text) : new HexLines(bytes);
    }

    private static TextLines RepeatedBlockLines(Resource resource, BlockType type)
    {
        var builder = new StringBuilder();
        var index = 0;

        foreach (var block in resource.Blocks)
        {
            if (block.Type != type)
            {
                continue;
            }

            builder.Append(CultureInfo.InvariantCulture, $"// {type} {index++}, {block.Size} bytes at {block.Offset}").AppendLine();

            if (IsMeshBuffer(type))
            {
                builder.AppendLine();
                continue;
            }

            builder.AppendLine(block.ToString()).AppendLine();
        }

        return new TextLines(builder.ToString());
    }

    private static readonly string[] StructColumns = ["Name", "Id", "Version", "DiskCrc", "UserVersion", "DiskSize", "Alignment", "BaseStructId", "Flags", "Fields"];
    private static readonly string[] EnumColumns = ["Name", "Id", "Version", "DiskCrc", "UserVersion", "Values"];

    /// <summary>Tables of the structs and enums an introspection manifest describes, as Source 2 Viewer shows them.</summary>
    private void AddIntrospectionTabs(ResourceIntrospectionManifest manifest)
    {
        if (manifest.ReferencedStructs.Count > 0)
        {
            Tabs.Add(new ContentTab("Introspection Manifest: Structs", () => new TextLines(IntrospectionStructsText(manifest))));
        }

        if (manifest.ReferencedEnums.Count > 0)
        {
            Tabs.Add(new ContentTab("Introspection Manifest: Enums", () => new TextLines(IntrospectionEnumsText(manifest))));
        }
    }

    private static string IntrospectionStructsText(ResourceIntrospectionManifest manifest)
    {
        var rows = new List<string[]> { StructColumns };

        foreach (var item in manifest.ReferencedStructs)
        {
            rows.Add([
                item.Name,
                Number(item.Id),
                Number(item.IntrospectionVersion),
                Number(item.DiskCrc),
                Number(item.UserVersion),
                Number(item.DiskSize),
                Number(item.Alignment),
                Number(item.BaseStructId),
                Number(item.StructFlags),
                Number(item.FieldIntrospection.Count),
            ]);
        }

        return FormatTable(rows);
    }

    private static string IntrospectionEnumsText(ResourceIntrospectionManifest manifest)
    {
        var rows = new List<string[]> { EnumColumns };

        foreach (var item in manifest.ReferencedEnums)
        {
            rows.Add([
                item.Name,
                Number(item.Id),
                Number(item.IntrospectionVersion),
                Number(item.DiskCrc),
                Number(item.UserVersion),
                Number(item.EnumValueIntrospection.Count),
            ]);
        }

        return FormatTable(rows);
    }

    private static string Number<T>(T value) where T : IFormattable => value.ToString(null, CultureInfo.InvariantCulture);

    /// <summary>Lays rows out in columns padded to their widest cell, the first row being the header.</summary>
    private static string FormatTable(List<string[]> rows)
    {
        var widths = new int[rows[0].Length];

        foreach (var row in rows)
        {
            for (var i = 0; i < row.Length; i++)
            {
                widths[i] = Math.Max(widths[i], row[i].Length);
            }
        }

        var builder = new StringBuilder();

        foreach (var row in rows)
        {
            for (var i = 0; i < row.Length; i++)
            {
                builder.Append(row[i].PadRight(widths[i] + 2));
            }

            builder.AppendLine();
        }

        return builder.ToString();
    }

    public void Build(Ui ui)
    {
        if (!Done)
        {
            LoadingText.Build(ui, StartedAt, FileName, Extension);
            return;
        }

        if (Error != null)
        {
            ui.CurrentNode.AlignContent(0.5f);
            ui.Text(Error).TextColor(Theme.ContrastSoft);
            return;
        }

        if (!TriedViewer && Resource != null)
        {
            TriedViewer = true;
            Viewer = CreateViewer(Resource);

            if (Viewer is RenderView renderView)
            {
                renderView.LoadingName = FileName;
                renderView.LoadingExtension = Extension;
            }

            if (Viewer != null)
            {
                Tabs.Insert(0, new ContentTab(Viewer.TabName, null));
                SelectedTab = 0;

                if (Viewer.CompanionViewer is { } companion)
                {
                    Tabs.Insert(1, new ContentTab(companion.TabName, null) { Viewer = companion });
                }
            }
        }

        AddLateTabs();

        if (Viewer?.TakeTabRequest() is { } requested && IndexOfViewer(requested) is >= 0 and var requestedIndex)
        {
            SelectedTab = requestedIndex;
        }
        CreateBitmapViewer();
        CreateAudioViewer();
        CreateNavSceneViewer();
        TriedViewer = true;

        if (IsPreview && Viewer != null)
        {
            Viewer.Build(ui);
            return;
        }

        using var column = ui.Node().Expand().FlowDir(Axis.Y).Enter();
        BuildTabStrip(ui);

        var tab = Tabs[SelectedTab];

        using var content = ui.Node().Expand().Enter();

        if (tab.Produce == null)
        {
            (tab.Viewer ?? Viewer)!.Build(ui);
            return;
        }

        tab.Build(ui, Wake);
    }

    private int IndexOfViewer(IResourceViewer viewer)
    {
        for (var i = 0; i < Tabs.Count; i++)
        {
            if (Tabs[i].Viewer == viewer)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>Inserts the tabs a viewer finished loading after its own tab and companion.</summary>
    private void AddLateTabs()
    {
        if (Viewer?.TakeLateTabs() is not { } late)
        {
            return;
        }

        var at = Viewer.CompanionViewer == null ? 1 : 2;

        if (SelectedTab >= at)
        {
            SelectedTab += late.Count;
        }

        Tabs.InsertRange(at, late);
    }

    private void BuildTabStrip(Ui ui)
    {
        using (ui.Node().ExpandWidth().Height(30).PaddingX(4).Background(Theme.AppMiddle).Enter())
        {
            for (var i = 0; i < Tabs.Count; i++)
            {
                using var id = ui.PushId(i);
                var selected = i == SelectedTab;
                var tab = ui.Node().ExpandHeight().PaddingX(12).AlignContentY(0.5f);

                if (tab.OnPress())
                {
                    SelectedTab = i;
                }

                if (!selected && tab.OnHover())
                {
                    tab.Background(Theme.AppSoft);
                }

                if (selected)
                {
                    tab.FillRect(0, 28, tab.Rect.Width / ui.Scale, 2, Theme.Accent);
                }

                using var scope = tab.Enter();
                ui.Text(Tabs[i].Name).TextColor(selected ? Theme.Contrast : Theme.ContrastSoft);
            }
        }

        ui.Node(Size.Expand(), 1).Background(Theme.Border);
    }

    public void Dispose()
    {
        foreach (var tab in Tabs)
        {
            tab.Viewer?.Dispose();
        }

        Viewer?.Dispose();
        Bitmap?.Dispose();
        Resource?.Dispose();
    }
}

/// <summary>
/// A sub-tab of a file: text built on first show, or when <see cref="Produce"/> is null its <see cref="Viewer"/>, or the
/// file's viewer when that is null too.
/// </summary>
internal sealed class ContentTab(string name, Func<ILineSource>? produce)
{
    private volatile CodeView? View;
    private volatile string? Error;
    private bool Started;
    private readonly long StartedAt = Stopwatch.GetTimestamp();

    public string Name { get; } = name;
    public Func<ILineSource>? Produce { get; } = produce;

    /// <summary>Viewer shown instead of the file's own, such as a companion viewer or a grid.</summary>
    public IResourceViewer? Viewer { get; init; }

    public void Build(Ui ui, Action wake)
    {
        if (!Started)
        {
            Started = true;
            StartProducing(wake);
        }

        var view = View;

        if (view == null)
        {
            LoadingText.Build(ui, StartedAt, "Loading\u2026");
            return;
        }

        view.Build(ui);
    }

    /// <summary>Produces the text on the thread pool, then asks for a frame to show it.</summary>
    private void StartProducing(Action wake)
    {
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                View = new CodeView(Produce!());
            }
            catch (Exception e)
            {
                Error = e.ToString();
                View = new CodeView(Error);
            }

            wake();
        });
    }
}

/// <summary>A viewer drawn inside a file tab.</summary>
internal interface IResourceViewer : IDisposable
{
    /// <summary>False while the viewer still has nothing to show, which holds back startup screenshots.</summary>
    bool IsReady => true;

    /// <summary>Name of the viewer's sub-tab, as in Source 2 Viewer.</summary>
    string TabName { get; }

    /// <summary>A second viewer of the resource shown in the tab after this one, such as an entity lump's I/O graph.</summary>
    IResourceViewer? CompanionViewer => null;

    /// <summary>Tabs of data the viewer loaded, such as a map's world and entities, handed over once after loading.</summary>
    List<ContentTab>? TakeLateTabs() => null;

    /// <summary>A viewer of another tab of this file that the viewer asked to show, taken once.</summary>
    IResourceViewer? TakeTabRequest() => null;

    void Build(Ui ui);
}
