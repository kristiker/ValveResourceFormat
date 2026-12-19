using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using ValvePak;
using ValveResourceFormat;
using ValveResourceFormat.IO;
using ValveResourceFormat.Utils;

namespace FastUi;

/// <summary>
/// Writes package files to a folder as is, or decompiled to the output type chosen for each file type, on a thread of
/// its own; Source 2 Viewer's package exporter.
/// </summary>
internal sealed class FolderExport : IDisposable
{
    /// <summary>Output type for the files of one type; the first option skips them.</summary>
    public sealed class FileType(string typeName, int count, string[] options, int selected)
    {
        public string TypeName => typeName;
        public int Count => count;
        public string CountText { get; } = count.ToString(CultureInfo.InvariantCulture);
        public string[] Options => options;
        public int Selected = selected;
        public bool Open;

        /// <summary>Extension to write, or null to skip the type.</summary>
        public string? OutputFormat => Selected == 0 ? null : Options[Selected];
    }

    private const string DoNotExport = "* Do not export *";

    // When decompiling, parents go first so that anything they pull in (and export themselves) is skipped later
    private static readonly FrozenDictionary<string, int> ExtractOrder = new List<ResourceType>
    {
        ResourceType.Map,
        ResourceType.World,
        ResourceType.WorldNode,
        ResourceType.Model,
        ResourceType.Mesh,
        ResourceType.AnimationGroup,
        ResourceType.Animation,
        ResourceType.Sequence,
        ResourceType.Morph,
        ResourceType.Material,
        ResourceType.Texture,
    }.Select(static (type, index) => (Key: type.GetExtension() + GameFileLoader.CompiledFileSuffix, Index: index))
    .ToFrozenDictionary(static x => x.Key, static x => x.Index);

    private readonly Package Package;
    private readonly string PackagePath;
    private readonly List<PackageEntry> Entries;
    private readonly HashSet<string> ExtractedFiles = [];
    private readonly CancellationTokenSource Cancel = new();
    private readonly Action Wake;
    private string OutputPath = string.Empty;
    private string? LastCreatedDirectory;
    private TrackingFileLoader? TrackingLoader;
    private GltfModelExporter? GltfExporter;
    private int FailedCount;

    public bool Decompile { get; }
    public FileType[] Types { get; }
    public int Total => Entries.Count;

    /// <summary>Files handled so far, written by the export thread.</summary>
    public int Processed => Volatile.Read(ref ProcessedCount);
    private int ProcessedCount;

    /// <summary>File being exported, written by the export thread.</summary>
    public string Current => CurrentFile;
    private volatile string CurrentFile = string.Empty;

    public int Failed => Volatile.Read(ref FailedCount);
    public bool Started { get; private set; }
    public bool Finished => FinishedFlag;
    private volatile bool FinishedFlag;
    public TimeSpan Elapsed => Stopwatch.Elapsed;
    private readonly Stopwatch Stopwatch = new();

    /// <summary>Failure messages, drained by the UI.</summary>
    public ConcurrentQueue<string> Failures { get; } = new();

    public FolderExport(Package package, string packagePath, List<PackageEntry> entries, bool decompile, Action wake)
    {
        Package = package;
        PackagePath = packagePath;
        Entries = entries;
        Decompile = decompile;
        Wake = wake;
        Types = decompile ? ListTypes(entries) : [];
    }

    /// <summary>Output type options per file type, most common first, with the map alone exported when there is one.</summary>
    private static FileType[] ListTypes(List<PackageEntry> entries)
    {
        var counts = entries.CountBy(static entry => entry.TypeName).OrderByDescending(static pair => pair.Value).ToList();
        var hasVmap = counts.Exists(static pair => pair.Key == "vmap_c");
        var types = new FileType[counts.Count];

        for (var i = 0; i < types.Length; i++)
        {
            var (typeName, count) = counts[i];
            var resourceType = ResourceTypeExtensions.DetermineByFileExtension("." + typeName);
            string firstType;

            if (resourceType != ResourceType.Unknown)
            {
                firstType = FileExtract.GetExtension(resourceType);
            }
            else if (typeName.EndsWith(GameFileLoader.CompiledFileSuffix, StringComparison.OrdinalIgnoreCase))
            {
                firstType = typeName[..^GameFileLoader.CompiledFileSuffix.Length];
            }
            else
            {
                firstType = typeName;
            }

            List<string> options = [DoNotExport, firstType];

            if (firstType is "vmdl" or "vmesh" or "vmap" or "vwrld" or "vwnod" or "vnmclip" or "vnmskel")
            {
                options.Add("gltf");
                options.Add("glb");
            }
            else if (firstType == "vtex")
            {
                options.Insert(1, "image");
            }
            else if (firstType == "vsnd")
            {
                options.Insert(1, "sound");
            }

            var selected = 1;

            // A folder with a map exports only the map, which pulls in what it uses
            if (hasVmap && firstType != "vmap")
            {
                selected = 0;
            }

            types[i] = new FileType(typeName, count, [.. options], selected);
        }

        return types;
    }

    /// <summary>Starts writing the files under <paramref name="outputPath"/>.</summary>
    public void Start(string outputPath)
    {
        OutputPath = outputPath;
        Started = true;
        Stopwatch.Start();

        var thread = new Thread(Run)
        {
            IsBackground = true,
            Name = "Folder export",
        };
        thread.Start();
    }

    public void RequestCancel() => Cancel.Cancel();

    private void Run()
    {
        try
        {
            using var fileLoader = new GameFileLoader(Package, PackagePath, new ConsoleLogger(nameof(GameFileLoader)));
            AppSettings.ApplyGameSearchPaths(fileLoader);

            if (Decompile)
            {
                TrackingLoader = new TrackingFileLoader(fileLoader);
                GltfExporter = new GltfModelExporter(TrackingLoader);
            }

            ExtractFiles(fileLoader, Cancel.Token);
        }
        catch (OperationCanceledException)
        {
            Failures.Enqueue("Export cancelled");
        }
        finally
        {
            Stopwatch.Stop();
            FinishedFlag = true;
            Wake();
        }
    }

    private void ExtractFiles(GameFileLoader fileLoader, CancellationToken cancellationToken)
    {
        var outputFormats = Types.ToDictionary(static type => type.TypeName, static type => type.OutputFormat);

        // Within each type, read the package in storage order to avoid seeking back and forth between entries
        var files = Entries
            .OrderBy(file => Decompile ? ExtractOrder.GetValueOrDefault(file.TypeName, ExtractOrder.Count) : 0)
            .ThenBy(static file => file.ArchiveIndex)
            .ThenBy(static file => file.Offset);

        foreach (var entry in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Interlocked.Increment(ref ProcessedCount);
            Wake();

            string? outputFormat = null;

            if (Decompile)
            {
                outputFormat = outputFormats[entry.TypeName];

                if (outputFormat == null)
                {
                    continue;
                }
            }

            var fullName = entry.GetFullPath();

            if (ExtractedFiles.Contains(fullName))
            {
                continue;
            }

            CurrentFile = fullName;
            var outFilePath = Path.Join(OutputPath, fullName);

            if (outputFormat != null)
            {
                outFilePath = Path.ChangeExtension(outFilePath, outputFormat);
            }

            try
            {
                EnsureDirectoryExists(outFilePath);
                using var stream = Package.GetMemoryMappedStreamIfPossible(entry);

                if (!Decompile || !entry.TypeName.EndsWith(GameFileLoader.CompiledFileSuffix, StringComparison.Ordinal))
                {
                    using var output = File.Create(outFilePath);
                    stream.CopyTo(output);
                    continue;
                }

                using var resource = new Resource { FileName = fullName };
                resource.Read(stream);
                ExtractFile(resource, fileLoader, fullName, outFilePath, cancellationToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                ReportFailure(fullName, e);
            }
        }
    }

    private void ExtractFile(Resource resource, GameFileLoader fileLoader, string inFilePath, string outFilePath, CancellationToken cancellationToken)
    {
        var outExtension = Path.GetExtension(outFilePath);

        if (GltfModelExporter.CanExport(resource) && outExtension is ".glb" or ".gltf")
        {
            GltfExporter!.Export(resource, outFilePath, cancellationToken);

            lock (TrackingLoader!.LoadedFilePaths)
            {
                ExtractedFiles.UnionWith(TrackingLoader.LoadedFilePaths);
                TrackingLoader.LoadedFilePaths.Clear();
            }

            return;
        }

        if (outExtension == ".sound" || outExtension == ".image" || outExtension.EndsWith(GameFileLoader.CompiledFileSuffix, StringComparison.Ordinal))
        {
            outFilePath = Path.ChangeExtension(outFilePath, FileExtract.GetExtension(resource));
        }

        using var contentFile = outExtension == ".image" && resource.ResourceType == ResourceType.Texture
            ? new TextureExtract(resource) { IgnoreVtexFile = true }.ToContentFile()
            : FileExtract.Extract(resource, fileLoader);

        if (contentFile.Data != null)
        {
            WriteFile(outFilePath, contentFile.Data);
        }

        ExtractAdditionalFiles(contentFile, cancellationToken);
        ExtractedFiles.Add(inFilePath);

        var contentRelativeFolder = Path.GetDirectoryName(inFilePath) ?? string.Empty;
        ExtractSubfiles(contentRelativeFolder, contentFile, cancellationToken);
    }

    private void ExtractAdditionalFiles(ContentFile contentFile, CancellationToken cancellationToken)
    {
        foreach (var additionalFile in contentFile.AdditionalFiles)
        {
            ExtractedFiles.Add(additionalFile.FileName + GameFileLoader.CompiledFileSuffix);

            if (additionalFile.Data != null)
            {
                WriteAssetFile(additionalFile.FileName, additionalFile.Data);
            }

            ExtractSubfiles(Path.GetDirectoryName(additionalFile.FileName) ?? string.Empty, additionalFile, cancellationToken);
            ExtractAdditionalFiles(additionalFile, cancellationToken);
        }
    }

    private void ExtractSubfiles(string contentRelativeFolder, ContentFile contentFile, CancellationToken cancellationToken)
    {
        foreach (var subFile in contentFile.SubFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            subFile.FileName = ContentFile.JoinSubFileName(contentRelativeFolder, subFile.FileName);

            if (ExtractedFiles.Contains(subFile.FileName))
            {
                continue;
            }

            if (subFile.Extract == null)
            {
                ReportFailure(subFile.FileName, new InvalidOperationException("The subfile has no extract function"));
                continue;
            }

            byte[] data;

            try
            {
                data = subFile.Extract();
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                ReportFailure(subFile.FileName, e);
                continue;
            }

            if (data.Length > 0)
            {
                ExtractedFiles.Add(subFile.FileName);
                WriteAssetFile(subFile.FileName, data);
            }
        }
    }

    private void ReportFailure(string fileName, Exception exception)
    {
        Interlocked.Increment(ref FailedCount);
        Failures.Enqueue($"{fileName}: {exception.Message}");
        Wake();
    }

    private void WriteAssetFile(string assetName, byte[] data) => WriteFile(CombineAssetFolder(OutputPath, assetName), data);

    private void WriteFile(string outFilePath, byte[] data)
    {
        EnsureDirectoryExists(outFilePath);
        File.WriteAllBytes(outFilePath, data);
    }

    private void EnsureDirectoryExists(string outFilePath)
    {
        ContentFile.GetPathInsideRoot(OutputPath, Path.GetRelativePath(OutputPath, outFilePath));
        var directory = Path.GetDirectoryName(outFilePath);

        // Consecutive files usually share a folder, so avoid hitting the filesystem for each one
        if (directory == null || directory == LastCreatedDirectory)
        {
            return;
        }

        Directory.CreateDirectory(directory);
        LastCreatedDirectory = directory;
    }

    private static string CombineAssetFolder(string userFolder, string assetName)
    {
        var normalized = userFolder.Replace(Path.DirectorySeparatorChar, '/');

        // Chop the longest run of leading asset folders that the user folder already ends with
        for (var slash = assetName.LastIndexOf('/'); slash > 0; slash = assetName.LastIndexOf('/', slash - 1))
        {
            if (normalized.AsSpan().EndsWith(assetName.AsSpan(0, slash))
                && (normalized.Length == slash || normalized[normalized.Length - slash - 1] == '/'))
            {
                return Path.Join(userFolder, assetName[(slash + 1)..]);
            }
        }

        return Path.Join(userFolder, assetName);
    }

    public void Dispose()
    {
        Cancel.Cancel();
        Cancel.Dispose();
    }
}
