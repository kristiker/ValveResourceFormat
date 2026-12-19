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

    /// <summary>File name to suggest when saving, without the compiled suffix when decompiling.</summary>
    public static string SuggestedName(PackageEntry entry, bool decompile)
    {
        var name = entry.GetFileName();

        if (!decompile || !name.EndsWith(GameFileLoader.CompiledFileSuffix, StringComparison.Ordinal))
        {
            return name;
        }

        name = name[..^GameFileLoader.CompiledFileSuffix.Length];

        // Recompiling a decompiled map under its own name would conflict with the game's
        if (entry.TypeName == "vmap_c")
        {
            name = Path.GetFileNameWithoutExtension(name) + "_d.vmap";
        }

        return name;
    }

    /// <summary>Save dialog file types for decompiling a resource, or null when its type is not known.</summary>
    public static (string Filter, string Extension)? DecompileTypes(PackageEntry entry)
    {
        var resourceType = ResourceTypeExtensions.DetermineByFileExtension("." + entry.TypeName);

        if (resourceType == ResourceType.Unknown)
        {
            return null;
        }

        var extension = FileExtract.GetExtension(resourceType);
        var filter = $"{extension} file\0*.{extension}\0";

        if (resourceType is ResourceType.Mesh or ResourceType.Model or ResourceType.NmClip or ResourceType.NmSkeleton or ResourceType.EntityLump
            or ResourceType.PhysicsCollisionMesh or ResourceType.WorldNode or ResourceType.World or ResourceType.Map)
        {
            filter += "glTF\0*.gltf\0glTF Binary\0*.glb\0";
        }

        return (filter + "\0", extension);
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

            if (!entry.TypeName.EndsWith(GameFileLoader.CompiledFileSuffix, StringComparison.Ordinal))
            {
                SaveNonResource(entry, bytes, outPath, log);
                return;
            }

            using var resource = new Resource { FileName = entry.GetFullPath() };
            resource.Read(new MemoryStream(bytes));

            using var fileLoader = new GameFileLoader(package, packagePath, new ConsoleLogger(nameof(GameFileLoader)));
            AppSettings.ApplyGameSearchPaths(fileLoader);

            if (GltfModelExporter.CanExport(resource) && Path.GetExtension(outPath) is ".gltf" or ".glb")
            {
                new GltfModelExporter(fileLoader).Export(resource, outPath);
                log("Exported glTF " + outPath);
                return;
            }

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

    /// <summary>Writes the decoded form of a file that is not a resource, such as text of binary KeyValues, or the file as is.</summary>
    private static void SaveNonResource(PackageEntry entry, byte[] bytes, string outPath, Action<string> log)
    {
        if (!FileExtract.TryExtractNonResource(new MemoryStream(bytes), entry.GetFileName(), out var content))
        {
            File.WriteAllBytes(outPath, bytes);
            log("Exported " + outPath);
            return;
        }

        using (content)
        {
            if (content.Data == null)
            {
                log(entry.GetFullPath() + " has no extractable data");
                return;
            }

            File.WriteAllBytes(outPath, content.Data);
            log("Decompiled " + outPath);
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
