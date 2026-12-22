using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using SDL;
using ValveResourceFormat;
using ValveResourceFormat.IO;
using ValveResourceFormat.Utils;
using static SDL.SDL3;

namespace FastUi;

/// <summary>A choice in the type list of a file dialog.</summary>
/// <param name="Extensions">Extensions without the dot, separated by semicolons, or * for all files.</param>
internal readonly record struct FileType(string Name, string Extensions);

/// <summary>
/// The system's open and save file dialogs and folder picker. Picked paths arrive in callbacks on the UI thread, so
/// nothing waits for them.
/// </summary>
internal static unsafe class FileDialog
{
    private static readonly FileType AllFiles = new("All files", "*");
    private static readonly FileType Package = new("Valve Pak", "vpk");
    private static readonly FileType ChunkedPackage = new("Valve Pak split into chunk files", "vpk");
    private static readonly FileType[] SearchPathTypes = [new("Valve Pak or gameinfo.gi", "vpk;gi"), AllFiles];

    private static FileType[] OpenTypes => field ??= [new("Valve files", "vpk;" + ListCompiledExtensions()), AllFiles];

    /// <summary>A shown dialog, which keeps the type list SDL reads until it closes.</summary>
    private sealed class Request(FileType[] types, Action<string[], int> picked, Action? cancelled)
    {
        public SDL_DialogFileFilter* Filters { get; } = CreateFilters(types);

        public int FilterCount => types.Length;

        private static SDL_DialogFileFilter* CreateFilters(FileType[] types)
        {
            var filters = (SDL_DialogFileFilter*)NativeMemory.AllocZeroed((nuint)types.Length, (nuint)sizeof(SDL_DialogFileFilter));

            for (var i = 0; i < types.Length; i++)
            {
                filters[i].name = Utf8StringMarshaller.ConvertToUnmanaged(types[i].Name);
                filters[i].pattern = Utf8StringMarshaller.ConvertToUnmanaged(types[i].Extensions);
            }

            return filters;
        }

        /// <summary>Frees the type list and hands the paths over on the UI thread; null paths are an error.</summary>
        public void Finish(string[]? paths, int type, string error)
        {
            for (var i = 0; i < types.Length; i++)
            {
                Utf8StringMarshaller.Free(Filters[i].name);
                Utf8StringMarshaller.Free(Filters[i].pattern);
            }

            NativeMemory.Free(Filters);

            AppHost.Post(() =>
            {
                if (paths is { Length: > 0 })
                {
                    picked(paths, type);
                    return;
                }

                if (paths == null)
                {
                    var hint = OperatingSystem.IsLinux() ? " It needs xdg-desktop-portal or zenity." : string.Empty;
                    MessageDialog.Error($"The system could not show a file dialog.{hint}\n\n{error}", "File dialog");
                }

                cancelled?.Invoke();
            });
        }
    }

    /// <summary>Extensions of every compiled resource type, separated by semicolons.</summary>
    private static string ListCompiledExtensions()
    {
        var extensions = new List<string>();

        foreach (var type in Enum.GetValues<ResourceType>())
        {
            if (type.GetExtension() is { } extension)
            {
                extensions.Add(extension + GameFileLoader.CompiledFileSuffix);
            }
        }

        return string.Join(';', extensions);
    }

    /// <summary>Asks for a file to open.</summary>
    public static void Open(nint owner, Action<string> picked) => Open(owner, OpenTypes, multiple: false, paths => picked(paths[0]));

    /// <summary>Asks for a package to open.</summary>
    public static void OpenPackage(nint owner, Action<string> picked) => Open(owner, [Package], multiple: false, paths => picked(paths[0]));

    /// <summary>Asks for a package or gameinfo.gi to search for referenced files.</summary>
    public static void OpenSearchPath(nint owner, Action<string> picked) => Open(owner, SearchPathTypes, multiple: false, paths => picked(paths[0]));

    /// <summary>Asks for any number of files to open.</summary>
    public static void OpenFiles(nint owner, Action<string[]> picked) => Open(owner, [AllFiles], multiple: true, picked);

    private static void Open(nint owner, FileType[] types, bool multiple, Action<string[]> picked)
    {
        var request = new Request(types, (paths, _) =>
        {
            AppSettings.OpenDirectory = Path.GetDirectoryName(paths[0]) ?? string.Empty;
            AppSettings.Save();
            picked(paths);
        }, cancelled: null);

        Show(SDL_FileDialogType.SDL_FILEDIALOG_OPENFILE, owner, title: null, CreateLocation(AppSettings.OpenDirectory, string.Empty), multiple, request);
    }

    /// <summary>Asks for folders, several when <paramref name="multiple"/> is set.</summary>
    public static void PickFolders(nint owner, string title, bool multiple, Action<string[]> picked, Action? cancelled = null)
    {
        var request = new Request([], (paths, _) => picked(paths), cancelled);
        Show(SDL_FileDialogType.SDL_FILEDIALOG_OPENFOLDER, owner, title, location: null, multiple, request);
    }

    /// <summary>Asks where to save a file, starting with <paramref name="fileName"/>.</summary>
    public static void Save(nint owner, string fileName, Action<string> picked) => Save(owner, fileName, [AllFiles], picked);

    /// <summary>Asks where to save a file of one of <paramref name="types"/>, whose extension is added when the user types none.</summary>
    public static void Save(nint owner, string fileName, FileType[] types, Action<string> picked)
        => Save(owner, fileName, types, (path, _) => picked(path), cancelled: null);

    /// <summary>Asks where to save a package, offering the chunk file type first when <paramref name="splitIntoChunks"/> is set; hands over the path and whether that type was picked.</summary>
    public static void SavePackage(nint owner, string fileName, bool splitIntoChunks, Action<string, bool> picked, Action? cancelled = null)
    {
        FileType[] types = splitIntoChunks ? [ChunkedPackage, Package] : [Package, ChunkedPackage];

        Save(owner, fileName, types, (path, type) =>
        {
            // Without the picked type the name tells, as only the directory of a split package ends like this
            var chunked = type >= 0 ? types[type] == ChunkedPackage : path.EndsWith("_dir.vpk", StringComparison.OrdinalIgnoreCase);
            picked(path, chunked);
        }, cancelled);
    }

    private static void Save(nint owner, string fileName, FileType[] types, Action<string, int> picked, Action? cancelled)
    {
        var request = new Request(types, (paths, type) =>
        {
            var path = ApplyExtension(paths[0], types, type);
            AppSettings.SaveDirectory = Path.GetDirectoryName(path) ?? string.Empty;
            AppSettings.Save();

            // The dialog asked to replace a file only under the name typed into it
            if (path != paths[0] && File.Exists(path))
            {
                MessageDialog.Confirm($"\"{Path.GetFileName(path)}\" already exists. Replace it?", "Save file", () => picked(path, type), cancelled);
                return;
            }

            picked(path, type);
        }, cancelled);

        Show(SDL_FileDialogType.SDL_FILEDIALOG_SAVEFILE, owner, title: null, CreateLocation(AppSettings.SaveDirectory, fileName), multiple: false, request);
    }

    /// <summary>
    /// Gives a path the extension of the picked type in place of none or another type's. <paramref name="type"/> is
    /// -1 on systems that do not tell it, where a typed extension stays and the first type is the default.
    /// </summary>
    private static string ApplyExtension(string path, FileType[] types, int type)
    {
        var wanted = types[Math.Max(type, 0)].Extensions;
        var current = Path.GetExtension(path).TrimStart('.');

        if (wanted == AllFiles.Extensions || string.Equals(current, wanted, StringComparison.OrdinalIgnoreCase))
        {
            return path;
        }

        if (current.Length == 0)
        {
            return $"{path.TrimEnd('.')}.{wanted}";
        }

        var isOtherType = Array.Exists(types, other => string.Equals(current, other.Extensions, StringComparison.OrdinalIgnoreCase));
        return type >= 0 && isOtherType ? Path.ChangeExtension(path, wanted) : path;
    }

    /// <summary>Folder and file name a dialog starts with, or null for the system's choice.</summary>
    private static string? CreateLocation(string directory, string fileName)
    {
        if (Directory.Exists(directory))
        {
            return Path.Join(directory, fileName.Length > 0 ? fileName : Path.DirectorySeparatorChar.ToString());
        }

        return fileName.Length > 0 ? fileName : null;
    }

    private static void Show(SDL_FileDialogType kind, nint owner, string? title, string? location, bool multiple, Request request)
    {
        var properties = SDL_CreateProperties();
        SDL_SetPointerProperty(properties, SDL_PROP_FILE_DIALOG_WINDOW_POINTER, owner);
        SDL_SetBooleanProperty(properties, SDL_PROP_FILE_DIALOG_MANY_BOOLEAN, multiple);

        if (request.FilterCount > 0)
        {
            SDL_SetPointerProperty(properties, SDL_PROP_FILE_DIALOG_FILTERS_POINTER, (nint)request.Filters);
            SDL_SetNumberProperty(properties, SDL_PROP_FILE_DIALOG_NFILTERS_NUMBER, request.FilterCount);
        }

        if (title != null)
        {
            SDL_SetStringProperty(properties, SDL_PROP_FILE_DIALOG_TITLE_STRING, title);
        }

        if (location != null)
        {
            SDL_SetStringProperty(properties, SDL_PROP_FILE_DIALOG_LOCATION_STRING, location);
        }

        SDL_ShowFileDialogWithProperties(kind, &Closed, GCHandle.ToIntPtr(GCHandle.Alloc(request)), properties);
        SDL_DestroyProperties(properties);
    }

    /// <summary>Called by SDL, on a thread of its own on some systems, with a null-terminated list of paths, or null for an error.</summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Closed(nint userdata, byte** files, int type)
    {
        var handle = GCHandle.FromIntPtr(userdata);
        var request = (Request)handle.Target!;
        handle.Free();

        if (files == null)
        {
            request.Finish(null, type, SDL_GetError() ?? string.Empty);
            return;
        }

        var paths = new List<string>();

        for (var file = files; *file != null; file++)
        {
            paths.Add(Utf8StringMarshaller.ConvertToManaged(*file)!);
        }

        request.Finish([.. paths], type, string.Empty);
    }
}
