using System.Globalization;
using ValvePak;
using ValveResourceFormat;
using ValveResourceFormat.Blocks.ResourceEditInfoStructs;
using ValveResourceFormat.IO;
using ValveResourceFormat.Utils;

namespace FastUi;

/// <summary>
/// Source 2 Viewer's "Recover deleted files": finds file data in the gaps between the entries of the chunk files
/// of a package, naming resources after their input dependencies.
/// </summary>
internal static class DeletedFiles
{
    private static readonly byte[] Kv3Header = "<!-- kv3 "u8.ToArray();

    // Panorama compilers do not say the source file type, so these are tried in order
    private static readonly string[] PanoramaExtensions = [".vcss", ".vxml", ".vpdi", ".vjs", ".vts"];

    /// <summary>Returns entries for the files found, reporting progress to <paramref name="job"/> and messages to <paramref name="log"/>.</summary>
    public static List<PackageEntry> Find(Package package, PackageJob job, List<string> log)
    {
        var allEntries = (package.Entries?.Values.SelectMany(static entries => entries) ?? [])
            .OrderBy(static file => file.Offset)
            .GroupBy(static file => file.ArchiveIndex)
            .OrderBy(static group => group.Key)
            .ToDictionary(static group => group.Key, static group => group.ToList());

        // Every known entry has a gap in front of it to scan, so that is the unit of progress
        job.Max = allEntries.Values.Sum(static entries => entries.Count);
        var processed = 0;

        var scan = new Scan(package, job);
        var previousChunkIndex = -1;

        foreach (var (archiveIndex, entries) in allEntries)
        {
            if (archiveIndex != Package.DirectoryArchiveIndex)
            {
                for (var unusedChunkIndex = previousChunkIndex + 1; unusedChunkIndex < archiveIndex; unusedChunkIndex++)
                {
                    log.Add(string.Create(CultureInfo.InvariantCulture, $"There is probably an unused {unusedChunkIndex:D3}.vpk"));
                }

                previousChunkIndex = archiveIndex;
            }

            scan.NextOffset = 0;

            // Recover files in gaps between entries
            foreach (var entry in entries)
            {
                job.Value = ++processed;

                if (entry.Length == 0)
                {
                    continue;
                }

                scan.FindValidFiles(archiveIndex, entry.Offset, entry.Length);
            }

            // Recover files in archives after the last entry of that archive
            var archiveSize = scan.NextOffset;

            try
            {
                if (archiveIndex == Package.DirectoryArchiveIndex)
                {
                    using var archive = package.OpenArchiveStream(archiveIndex);
                    archiveSize = (uint)archive.Length;
                }
                else
                {
                    archiveSize = (uint)new FileInfo(package.GetChunkFilePath(archiveIndex)).Length;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                log.Add(string.Create(CultureInfo.InvariantCulture, $"Failed to get size of archive {archiveIndex}: {e.Message}"));
            }

            if (archiveSize > scan.NextOffset)
            {
                scan.FindValidFiles(archiveIndex, archiveSize, 0);
            }
        }

        log.Add($"Found {scan.HiddenIndex} deleted files totaling {PackageFolder.FormatSize(scan.TotalSlackSize)}");

        return scan.HiddenFiles;
    }

    private sealed class Scan(Package package, PackageJob job)
    {
        public uint NextOffset;
        public int HiddenIndex;
        public long TotalSlackSize;
        public List<PackageEntry> HiddenFiles { get; } = [];

        /// <summary>Scans the gap from the end of the previous entry up to an entry at <paramref name="entryOffset"/>.</summary>
        public void FindValidFiles(ushort archiveIndex, uint entryOffset, uint entryLength)
        {
            var offset = NextOffset;
            NextOffset = entryOffset + entryLength;
            TotalSlackSize += entryOffset - offset;

            while (offset != entryOffset)
            {
                // TODO: Validate this gap
                offset = (offset + 16 - 1) & ~(16u - 1);

                var length = entryOffset - offset;

                // TODO: Verify what this gap is, seems to be null bytes
                if (length <= 16)
                {
                    break;
                }

                HiddenIndex++;
                var newEntry = new PackageEntry
                {
                    FileName = string.Create(CultureInfo.InvariantCulture, $"Archive {archiveIndex:D3} File {HiddenIndex}"),
                    DirectoryName = "Undetected filenames",
                    TypeName = " ",
                    CRC32 = 0,
                    SmallData = [],
                    ArchiveIndex = archiveIndex,
                    Offset = offset,
                    Length = length,
                };

                var resourceLength = ReadEntry(newEntry, length);
                HiddenFiles.Add(newEntry);

                var suffix = HiddenFiles.Count == 1 ? "file" : "files";
                job.Status = string.Create(CultureInfo.InvariantCulture, $"Found {HiddenFiles.Count} {suffix} ({PackageFolder.FormatSize(TotalSlackSize)}) so far\u2026");

                // A resource shorter than the gap leaves more files to find after it
                if (resourceLength == 0)
                {
                    break;
                }

                offset += resourceLength;
            }
        }

        /// <summary>Names the entry after the resource in it; returns the resource length when it is shorter than the gap, otherwise 0.</summary>
        private uint ReadEntry(PackageEntry newEntry, uint length)
        {
            using var rented = new RentedBuffer<byte>((int)newEntry.TotalLength);
            var bytes = rented.ByteArray;

            try
            {
                package.ReadEntry(newEntry, bytes, validateCrc: false);
                using var stream = new MemoryStream(bytes, 0, (int)newEntry.TotalLength);
                using var resource = new Resource();
                resource.Read(stream, mode: ReadMode.Deferred);

                var fileSize = resource.FullFileSize;
                var shorterLength = 0u;

                if (fileSize != length)
                {
                    if (fileSize > length)
                    {
                        throw new InvalidDataException("Resource filesize is bigger than the gap length we found");
                    }

                    newEntry.Length = fileSize;
                    shorterLength = fileSize;
                }

                NameAfterResource(newEntry, resource);
                return shorterLength;
            }
            catch (Exception)
            {
                newEntry.FileName += string.Create(CultureInfo.InvariantCulture, $" ({length} bytes)");

                var span = bytes.AsSpan(0, (int)newEntry.TotalLength);

                if (span.StartsWith(Kv3Header))
                {
                    newEntry.TypeName = "kv3";
                }
                else if (!span.Contains((byte)0))
                {
                    newEntry.TypeName = "txt";
                }

                return 0;
            }
        }

        private static void NameAfterResource(PackageEntry newEntry, Resource resource)
        {
            string? extensionWithDot = null;

            if (resource.ResourceType != ResourceType.Unknown)
            {
                var extension = resource.ResourceType.GetExtension();
                extensionWithDot = string.Concat(".", extension);
                newEntry.TypeName = string.Concat(extension, GameFileLoader.CompiledFileSuffix);
            }

            string? filePath = null;

            // Use the input dependency as the file name if there is one
            if (resource.EditInfo != null)
            {
                filePath = GetPossiblePath(resource.EditInfo.InputDependencies, extensionWithDot);
                filePath ??= GetPossiblePath(resource.EditInfo.AdditionalInputDependencies, extensionWithDot);

                // Panorama files compile to vtxt, the source file has the real extension
                if (filePath != null && extensionWithDot == ".vtxt")
                {
                    newEntry.TypeName = string.Concat(Path.GetExtension(filePath)[1..], GameFileLoader.CompiledFileSuffix);
                }
            }

            if (filePath == null)
            {
                newEntry.DirectoryName += string.Concat(Package.DirectorySeparatorChar, resource.ResourceType);
                return;
            }

            var directoryName = Path.GetDirectoryName(filePath);

            if (directoryName != null)
            {
                newEntry.DirectoryName = directoryName.Length > 0 ? directoryName.Replace('\\', Package.DirectorySeparatorChar) : " ";
            }

            newEntry.FileName = Path.GetFileNameWithoutExtension(filePath);
        }

        private static string? GetPossiblePath(List<InputDependency> inputDependencies, string? extensionWithDot)
        {
            if (inputDependencies.Count == 0)
            {
                return null;
            }

            foreach (var inputDependency in inputDependencies)
            {
                if (Path.GetExtension(inputDependency.ContentRelativeFilename) == extensionWithDot)
                {
                    return inputDependency.ContentRelativeFilename;
                }
            }

            if (extensionWithDot == ".vtxt")
            {
                foreach (var inputDependency in inputDependencies)
                {
                    if (PanoramaExtensions.Contains(Path.GetExtension(inputDependency.ContentRelativeFilename)))
                    {
                        return inputDependency.ContentRelativeFilename;
                    }
                }
            }

            return inputDependencies[0].ContentRelativeFilename;
        }
    }
}
