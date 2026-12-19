using ValvePak;
using ValveResourceFormat;
using ValveResourceFormat.IO;
using ValveResourceFormat.Utils;

namespace FastUi;

/// <summary>Writes a package file to disk as is, or decompiled with the files it extracts alongside, on a thread of its own.</summary>
internal static class Exporter
{
    /// <summary>Starts writing <paramref name="entry"/> to <paramref name="outPath"/>; <paramref name="log"/> is called from the export thread.</summary>
    public static void Start(Package package, string packagePath, PackageEntry entry, string outPath, bool decompile, Action<string> log)
    {
        var thread = new Thread(() => Run(package, packagePath, entry, outPath, decompile, log))
        {
            IsBackground = true,
            Name = "Export",
        };
        thread.Start();
    }

    /// <summary>File name to suggest when saving, with the decompiled extension when decompiling.</summary>
    public static string SuggestedName(PackageEntry entry, bool decompile)
    {
        var name = entry.GetFileName();

        if (!decompile || !name.EndsWith(GameFileLoader.CompiledFileSuffix, StringComparison.Ordinal))
        {
            return name;
        }

        return name[..^GameFileLoader.CompiledFileSuffix.Length];
    }

    private static void Run(Package package, string packagePath, PackageEntry entry, string outPath, bool decompile, Action<string> log)
    {
        try
        {
            package.ReadEntry(entry, out byte[] bytes);

            if (!decompile)
            {
                File.WriteAllBytes(outPath, bytes);
                log("Exported " + outPath);
                return;
            }

            using var resource = new Resource { FileName = entry.GetFullPath() };
            resource.Read(new MemoryStream(bytes));

            using var fileLoader = new GameFileLoader(package, packagePath, new ConsoleLogger(nameof(GameFileLoader)));
            using var content = FileExtract.Extract(resource, fileLoader);
            var folder = Path.GetDirectoryName(outPath)!;

            if (content.Data != null)
            {
                File.WriteAllBytes(outPath, content.Data);
            }

            WriteExtracted(folder, content, log);
            log("Decompiled " + outPath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException or UnexpectedMagicException)
        {
            log("Export of " + entry.GetFullPath() + " failed: " + e.Message);
        }
    }

    // Single file exports keep the extracted files flat next to the main file
    private static void WriteExtracted(string folder, ContentFile content, Action<string> log)
    {
        foreach (var additional in content.AdditionalFiles)
        {
            if (additional.Data != null)
            {
                WriteFile(Path.Join(folder, Path.GetFileName(additional.FileName)), additional.Data, log);
            }

            WriteExtracted(folder, additional, log);
        }

        foreach (var subFile in content.SubFiles)
        {
            var data = subFile.Extract?.Invoke();

            if (data is { Length: > 0 })
            {
                WriteFile(Path.Join(folder, FlattenParents(subFile.FileName)), data, log);
            }
        }
    }

    // Sub-file names may climb out of the output folder with leading parent segments
    private static string FlattenParents(string name)
    {
        name = name.Replace('\\', '/');

        while (name.StartsWith("../", StringComparison.Ordinal))
        {
            name = name[3..];
        }

        return name;
    }

    private static void WriteFile(string path, byte[] data, Action<string> log)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, data);
        log("+ " + path);
    }
}
