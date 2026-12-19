using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using ValvePak;
using ValveResourceFormat;
using ValveResourceFormat.IO;

namespace FastUi;

/// <summary>
/// A file loader that keeps every resource it loads, as Source 2 Viewer's does, so a map's parallel preload is
/// read again by the load after it instead of being decoded twice.
/// </summary>
internal sealed class CachingFileLoader(Package? package, string? packagePath, ILogger? logger = null)
    : GameFileLoader(package, packagePath, logger)
{
    private readonly ConcurrentDictionary<string, Resource> CachedResources = [];

    public override Resource? LoadFile(string file)
    {
        file = file.Replace('\\', '/');

        if (CachedResources.TryGetValue(file, out var resource) && resource.Reader != null)
        {
            return resource;
        }

        resource = base.LoadFile(file);

        if (resource != null)
        {
            CachedResources[file] = resource;
        }

        return resource;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var resource in CachedResources.Values)
            {
                resource.Dispose();
            }

            CachedResources.Clear();
        }

        base.Dispose(disposing);
    }
}
