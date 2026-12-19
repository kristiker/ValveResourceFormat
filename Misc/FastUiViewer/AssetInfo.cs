using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using ValveKeyValue;
using ValveResourceFormat.IO;
using ValvePak;
using ToolsInfo = ValveResourceFormat.ToolsAssetInfo.ToolsAssetInfo;

namespace FastUi;

/// <summary>Text of Source 2 Viewer's asset info and package metadata tabs.</summary>
internal static class AssetInfo
{
    // Tools asset info per package path, null when the game ships none
    private static readonly ConcurrentDictionary<string, Lazy<ToolsInfo?>> ToolsInfos = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Where a file is stored, what the tools asset info says about it and which files reference it.</summary>
    [DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(ToolsInfo.File))]
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The serialized file type and its nested types are kept by DynamicDependency")]
    public static string Describe(string packagePath, PackageEntry entry)
    {
        var toolsInfo = ToolsInfos.GetOrAdd(packagePath, static path => new Lazy<ToolsInfo?>(() => LoadToolsInfo(path))).Value;
        var filePath = entry.GetFullPath();
        var file = FindFile(toolsInfo, Path.GetFileName(Path.GetDirectoryName(packagePath)), ref filePath);

        var info = new StringBuilder();
        info.AppendLine(CultureInfo.InvariantCulture, $"Name: {filePath}");
        info.AppendLine(CultureInfo.InvariantCulture, $"CRC: {entry.CRC32:X2}");
        info.AppendLine(CultureInfo.InvariantCulture, $"Archive: {entry.ArchiveIndex}");
        info.AppendLine(CultureInfo.InvariantCulture, $"Offset: {entry.Offset}");
        info.AppendLine(CultureInfo.InvariantCulture, $"Size: {entry.Length} ({FormatSize(entry.Length)})");
        info.AppendLine(CultureInfo.InvariantCulture, $"Preloaded bytes: {entry.SmallData.Length}");

        if (toolsInfo == null || file == null)
        {
            return info.ToString();
        }

        info.AppendLine();
        info.AppendLine("Referenced by:");

        foreach (var (otherPath, other) in toolsInfo.Files)
        {
            var kind = ReferenceKind(other, filePath);

            if (kind != null)
            {
                info.AppendLine(CultureInfo.InvariantCulture, $"    {otherPath} ({kind})");
            }
        }

        info.AppendLine();

        using var stream = new MemoryStream();
        KVSerializer.Create(KVSerializationFormat.KeyValues1Text).Serialize(stream, file, "Asset Info");
        info.Append(Encoding.UTF8.GetString(stream.GetBuffer().AsSpan(0, (int)stream.Length)));
        return info.ToString();
    }

    /// <summary>Sizes, checksums and chunk files of a package.</summary>
    public static string DescribePackage(Package package, string path)
    {
        var entries = package.Entries?.Values.SelectMany(static entries => entries).ToList() ?? [];
        var info = new StringBuilder();

        void AppendSize(string name, long size)
            => info.AppendLine(CultureInfo.InvariantCulture, $"{name}: {size} bytes ({FormatSize(size)})");

        void AppendChecksum(string name, byte[]? checksum)
        {
            if (checksum != null)
            {
                info.AppendLine(CultureInfo.InvariantCulture, $"{name}: {Convert.ToHexStringLower(checksum)}");
            }
        }

        var directoryFileSize = new FileInfo(path).Length;

        info.AppendLine(CultureInfo.InvariantCulture, $"Path: {path}");
        info.AppendLine(CultureInfo.InvariantCulture, $"Version: {package.Version}");
        info.AppendLine(package.IsSigned ? string.Create(CultureInfo.InvariantCulture, $"Signed: Yes ({package.SignatureType})") : "Signed: No");
        AppendSize("File size", directoryFileSize);
        AppendSize("Header size", package.HeaderSize);
        AppendSize("Directory tree size", package.TreeSize);
        AppendSize("File data section size", package.FileDataSectionSize);
        AppendSize("Archive MD5 section size", package.ArchiveMD5SectionSize);
        AppendSize("Other MD5 section size", package.OtherMD5SectionSize);
        AppendSize("Signature section size", package.SignatureSectionSize);

        if (package is { PublicKey: { } publicKey, Signature: { } signature })
        {
            AppendSize("Public key size", publicKey.Length);
            AppendSize("Signature size", signature.Length);
        }

        info.AppendLine();
        info.AppendLine(CultureInfo.InvariantCulture, $"Files: {entries.Count}");
        info.AppendLine(CultureInfo.InvariantCulture, $"File types: {package.Entries?.Count ?? 0}");
        info.AppendLine(CultureInfo.InvariantCulture, $"Folders: {entries.Select(static entry => entry.DirectoryName).Distinct().Count()}");
        info.AppendLine(CultureInfo.InvariantCulture, $"Files in the directory file: {entries.Count(static entry => entry.ArchiveIndex == Package.DirectoryArchiveIndex)}");
        AppendSize("Total size of files", entries.Sum(static entry => entry.TotalLength));
        AppendSize("Preloaded bytes", entries.Sum(static entry => (long)entry.SmallData.Length));
        info.AppendLine();

        AppendChecksum("Tree MD5", package.TreeChecksum);
        AppendChecksum("Archive MD5 section MD5", package.ArchiveMD5EntriesChecksum);
        AppendChecksum("Whole file MD5", package.WholeFileChecksum);
        info.AppendLine(CultureInfo.InvariantCulture, $"Chunk hash fractions: {package.AccessPackFileHashes.Count}");

        var chunks = entries
            .Where(static entry => entry.ArchiveIndex != Package.DirectoryArchiveIndex)
            .GroupBy(static entry => entry.ArchiveIndex)
            .OrderBy(static chunk => chunk.Key)
            .Select(chunk => (Files: chunk.Count(), File: new FileInfo(package.GetChunkFilePath(chunk.Key))))
            .ToList();

        if (chunks.Count == 0)
        {
            return info.ToString();
        }

        var existingChunks = chunks.Where(static chunk => chunk.File.Exists).ToList();
        var chunkFilesSize = existingChunks.Sum(static chunk => chunk.File.Length);

        info.AppendLine();
        info.AppendLine(CultureInfo.InvariantCulture, $"Chunk files: {chunks.Count}");

        if (existingChunks.Count < chunks.Count)
        {
            info.AppendLine(CultureInfo.InvariantCulture, $"Missing chunk files: {chunks.Count - existingChunks.Count}");
        }

        info.AppendLine(CultureInfo.InvariantCulture, $"Files per chunk: {(double)chunks.Sum(static chunk => chunk.Files) / chunks.Count:0.##}");

        if (existingChunks.Count > 0)
        {
            var smallest = existingChunks.MinBy(static chunk => chunk.File.Length);
            var largest = existingChunks.MaxBy(static chunk => chunk.File.Length);

            AppendSize("Total size of chunk files", chunkFilesSize);
            AppendSize("Average chunk size", chunkFilesSize / existingChunks.Count);
            AppendSize(string.Create(CultureInfo.InvariantCulture, $"Smallest chunk ({smallest.File.Name}, {smallest.Files} files)"), smallest.File.Length);
            AppendSize(string.Create(CultureInfo.InvariantCulture, $"Largest chunk ({largest.File.Name}, {largest.Files} files)"), largest.File.Length);
            AppendSize("Total package size", directoryFileSize + chunkFilesSize);
        }

        return info.ToString();
    }

    /// <summary>Checks the package's checksums and signature, listing each step.</summary>
    public static string VerifyPackage(Package package)
    {
        var info = new StringBuilder();
        var progress = new StepLog(info);

        try
        {
            package.Verify(progress, CancellationToken.None);
        }
        catch (Exception e) when (e is InvalidDataException or IOException)
        {
            info.AppendLine();
            info.AppendLine("Verification failed: " + e.Message);
            return info.ToString();
        }

        info.AppendLine(CultureInfo.InvariantCulture, $"Verified in {progress.Steps} steps.");
        info.AppendLine();
        info.AppendLine(package.IsSigned ? "Successfully verified package contents." : "Successfully verified package contents. This package is not signed.");
        return info.ToString();
    }

    /// <summary>Appends the checks that completed and counts the steps, on the verifying thread.</summary>
    private sealed class StepLog(StringBuilder info) : IProgress<(int Step, int StepCount, string Message)>
    {
        public int Steps { get; private set; }

        public void Report((int Step, int StepCount, string Message) value)
        {
            Steps = value.StepCount;

            // Steps in progress are one per hashed chunk, too many to list
            if (!value.Message.StartsWith("Verifying ", StringComparison.Ordinal))
            {
                info.AppendLine(value.Message);
            }
        }
    }

    /// <summary>
    /// The searchable user data of the tools asset info: values by key per file path, and the filter keys with up to
    /// 100 of their values each.
    /// </summary>
    public sealed record SearchData(Dictionary<string, Dictionary<string, string>> Files, string[] Keys, Dictionary<string, string[]> Values)
    {
        /// <summary>Whether <paramref name="entry"/> has <paramref name="key"/>, equal to <paramref name="value"/> unless null.</summary>
        public bool Matches(PackageEntry entry, string key, string? value)
        {
            var filePath = entry.GetFullPath();

            // The tools asset info lists source paths, without the compiled suffix
            if (!Files.TryGetValue(filePath, out var data)
                && (!filePath.EndsWith(GameFileLoader.CompiledFileSuffix, StringComparison.Ordinal)
                    || !Files.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(filePath.AsSpan(0, filePath.Length - GameFileLoader.CompiledFileSuffix.Length), out data)))
            {
                return false;
            }

            return data.TryGetValue(key, out var found) && (value == null || found == value);
        }
    }

    /// <summary>Builds the search data of the tools asset info next to the package, or returns null when there is none.</summary>
    [DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(ToolsInfo.File))]
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The serialized file type and its nested types are kept by DynamicDependency")]
    public static SearchData? LoadSearchData(string packagePath)
    {
        var toolsInfo = ToolsInfos.GetOrAdd(packagePath, static path => new Lazy<ToolsInfo?>(() => LoadToolsInfo(path))).Value;

        if (toolsInfo == null)
        {
            return null;
        }

        var files = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        var values = new Dictionary<string, SortedSet<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var (filePath, file) in toolsInfo.Files)
        {
            if (file.SearchableUserData.Count == 0)
            {
                continue;
            }

            var data = new Dictionary<string, string>(file.SearchableUserData.Count, StringComparer.OrdinalIgnoreCase);

            foreach (var (key, value) in file.SearchableUserData)
            {
                var text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
                data[key] = text;

                if (!values.TryGetValue(key, out var seen))
                {
                    seen = new SortedSet<string>(NumericComparer);
                    values[key] = seen;
                }

                if (seen.Count < 100)
                {
                    seen.Add(text);
                }
            }

            files[filePath] = data;
        }

        if (values.Count == 0)
        {
            return null;
        }

        var keys = values.Keys.Order(NumericComparer).ToArray();
        return new SearchData(files, keys, values.ToDictionary(static pair => pair.Key, static pair => pair.Value.ToArray(), StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Orders text with numbers by their value, ignoring case.</summary>
    public static readonly StringComparer NumericComparer = StringComparer.Create(CultureInfo.InvariantCulture, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);

    private static ToolsInfo? LoadToolsInfo(string packagePath)
    {
        var folder = Path.GetDirectoryName(packagePath);

        if (folder == null)
        {
            return null;
        }

        var path = Path.Join(folder, "readonly_tools_asset_info.bin");

        if (!File.Exists(path))
        {
            path = Path.Join(Path.GetDirectoryName(folder), "readonly_tools_asset_info.bin");
        }

        if (!File.Exists(path))
        {
            return null;
        }

        var toolsInfo = new ToolsInfo();
        toolsInfo.Read(path);
        return toolsInfo;
    }

    /// <summary>Finds a file by its path, its game root path, or either without the compiled suffix.</summary>
    private static ToolsInfo.File? FindFile(ToolsInfo? toolsInfo, string? gameFolder, ref string filePath)
    {
        if (toolsInfo == null)
        {
            return null;
        }

        var file = FindExact(toolsInfo, gameFolder, ref filePath);

        if (file != null || !filePath.EndsWith(GameFileLoader.CompiledFileSuffix, StringComparison.Ordinal))
        {
            return file;
        }

        var uncompiled = filePath[..^GameFileLoader.CompiledFileSuffix.Length];
        file = FindExact(toolsInfo, gameFolder, ref uncompiled);

        if (file != null)
        {
            filePath = uncompiled;
        }

        return file;
    }

    private static ToolsInfo.File? FindExact(ToolsInfo toolsInfo, string? gameFolder, ref string filePath)
    {
        if (toolsInfo.Files.TryGetValue(filePath, out var file))
        {
            return file;
        }

        var gameRootPath = string.Concat(gameFolder, "/", filePath);

        foreach (var (path, other) in toolsInfo.Files)
        {
            if (other.SearchPathsGameRoot.Exists(searchPath => searchPath.Filename == gameRootPath))
            {
                filePath = path;
                return other;
            }
        }

        return null;
    }

    private static string? ReferenceKind(ToolsInfo.File other, string filePath)
    {
        if (other.ChildResources.Contains(filePath))
        {
            return "child resource";
        }

        if (other.ExternalReferences.Contains(filePath))
        {
            return "external reference";
        }

        if (other.WeakReferences.Contains(filePath))
        {
            return "weak reference";
        }

        if (other.AdditionalRelatedFiles.Contains(filePath))
        {
            return "additional related file";
        }

        if (other.InputDependencies.Exists(dependency => dependency.Filename == filePath))
        {
            return "input dependency";
        }

        if (other.AdditionalInputDependencies.Exists(dependency => dependency.Filename == filePath))
        {
            return "additional input dependency";
        }

        return null;
    }

    private static string FormatSize(long bytes)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB"];
        var size = (double)bytes;
        var unit = 0;

        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }

        return string.Create(CultureInfo.InvariantCulture, $"{size:0.##} {units[unit]}");
    }
}
