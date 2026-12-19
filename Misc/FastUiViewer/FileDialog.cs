using System.Runtime.InteropServices;

namespace FastUi;

/// <summary>The Windows open and save file dialogs and the folder picker.</summary>
internal static partial class FileDialog
{
    private const int OFN_ALLOWMULTISELECT = 0x200;
    private const int OFN_FILEMUSTEXIST = 0x1000;
    private const int OFN_PATHMUSTEXIST = 0x800;
    private const int OFN_NOCHANGEDIR = 0x8;
    private const int OFN_EXPLORER = 0x80000;
    private const int OFN_OVERWRITEPROMPT = 0x2;
    private const int MaxPath = 32768;

    // Large enough for the folder and names of many files picked at once
    private const int MaxMultiSelect = 1 << 20;

    // Pairs of label and patterns, each ended by a null
    private const string OpenFilter = "Valve files (*.vpk, *_c)\0*.vpk;*_c\0All files (*.*)\0*.*\0\0";
    private const string SaveFilter = "All files (*.*)\0*.*\0\0";
    private const string PackageFilter = "Valve Pak (*.vpk)\0*.vpk\0\0";
    private const string SearchPathFilter = "Valve Pak (*.vpk) or gameinfo.gi\0*.vpk;gameinfo.gi\0All files (*.*)\0*.*\0\0";
    private const string SavePackageFilter = "Valve Pak\0*.vpk\0Valve Pak split into chunk files\0*_dir.vpk\0\0";

    private const int FOS_NOCHANGEDIR = 0x8;
    private const int FOS_PICKFOLDERS = 0x20;
    private const int FOS_FORCEFILESYSTEM = 0x40;
    private const int FOS_ALLOWMULTISELECT = 0x200;
    private const int FOS_PATHMUSTEXIST = 0x800;
    private const uint SIGDN_FILESYSPATH = 0x80058000;
    private const int CLSCTX_INPROC_SERVER = 1;

    private static readonly Guid FileOpenDialogClass = new("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7");
    private static readonly Guid FileOpenDialogInterface = new("D57C7288-D4AD-4768-BE02-9D969532D960");

    [StructLayout(LayoutKind.Sequential)]
    private struct OpenFileName
    {
        public int StructSize;
        public nint Owner;
        public nint Instance;
        public nint Filter;
        public nint CustomFilter;
        public int MaxCustomFilter;
        public int FilterIndex;
        public nint File;
        public int MaxFile;
        public nint FileTitle;
        public int MaxFileTitle;
        public nint InitialDir;
        public nint Title;
        public int Flags;
        public short FileOffset;
        public short FileExtension;
        public nint DefaultExtension;
        public nint CustomData;
        public nint Hook;
        public nint TemplateName;
        public nint Reserved;
        public int ReservedFlags;
        public int FlagsEx;
    }

    [LibraryImport("comdlg32.dll", EntryPoint = "GetOpenFileNameW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetOpenFileName(OpenFileName* info);

    [LibraryImport("comdlg32.dll", EntryPoint = "GetSaveFileNameW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetSaveFileName(OpenFileName* info);

    [LibraryImport("ole32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static unsafe partial int CoCreateInstance(Guid* classId, nint outer, int context, Guid* interfaceId, void** instance);

    [LibraryImport("ole32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial void CoTaskMemFree(nint memory);

    /// <summary>Asks for a file to open; returns null when cancelled or not on Windows.</summary>
    public static string? Open(nint owner) => Show(owner, string.Empty, OpenFilter, save: false);

    /// <summary>Asks for a package to open.</summary>
    public static string? OpenPackage(nint owner) => Show(owner, string.Empty, PackageFilter, save: false);

    /// <summary>Asks where to save a file, starting with <paramref name="fileName"/>; returns null when cancelled or not on Windows.</summary>
    public static string? Save(nint owner, string fileName) => Show(owner, fileName, SaveFilter, save: true);

    /// <summary>Asks where to save a file of one of the types in <paramref name="filter"/>, pairs of label and patterns each ended by a null.</summary>
    public static string? Save(nint owner, string fileName, string filter, string defaultExtension)
    {
        var filterIndex = 1;
        return Show(owner, fileName, filter, save: true, defaultExtension, ref filterIndex);
    }

    /// <summary>Asks where to save a package; <paramref name="splitIntoChunks"/> picks the file type and returns the picked one.</summary>
    /// <summary>Asks for a package or gameinfo.gi to search for referenced files; returns null when cancelled.</summary>
    public static string? OpenSearchPath(nint owner) => Show(owner, string.Empty, SearchPathFilter, save: false);

    public static string? SavePackage(nint owner, string fileName, ref bool splitIntoChunks)
    {
        var filterIndex = splitIntoChunks ? 2 : 1;
        var path = Show(owner, fileName, SavePackageFilter, save: true, "vpk", ref filterIndex);
        splitIntoChunks = filterIndex == 2;
        return path;
    }

    private static string? Show(nint owner, string fileName, string filter, bool save)
    {
        var filterIndex = 1;
        return Show(owner, fileName, filter, save, null, ref filterIndex);
    }

    private static unsafe string? Show(nint owner, string fileName, string filter, bool save, string? defaultExtension, ref int filterIndex)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        var buffer = new char[MaxPath];
        fileName.CopyTo(buffer);
        var initialDirectory = save ? AppSettings.SaveDirectory : AppSettings.OpenDirectory;

        fixed (char* file = buffer)
        fixed (char* filters = filter)
        fixed (char* extension = defaultExtension)
        fixed (char* directory = initialDirectory)
        {
            var info = new OpenFileName
            {
                StructSize = sizeof(OpenFileName),
                Owner = owner,
                Filter = (nint)filters,
                FilterIndex = filterIndex,
                File = (nint)file,
                MaxFile = MaxPath,
                DefaultExtension = (nint)extension,
                InitialDir = initialDirectory.Length > 0 ? (nint)directory : 0,
                Flags = OFN_PATHMUSTEXIST | OFN_NOCHANGEDIR | OFN_EXPLORER,
            };

            info.Flags |= save ? OFN_OVERWRITEPROMPT : OFN_FILEMUSTEXIST;

            var accepted = save ? GetSaveFileName(&info) : GetOpenFileName(&info);
            filterIndex = info.FilterIndex;

            if (!accepted)
            {
                return null;
            }

            var path = new string(file);
            RememberDirectory(path, save);
            return path;
        }
    }

    /// <summary>Keeps the folder of a picked file for the next dialog of the same kind to start in.</summary>
    private static void RememberDirectory(string path, bool save)
    {
        if (Path.GetDirectoryName(path) is not { Length: > 0 } directory)
        {
            return;
        }

        if (save)
        {
            AppSettings.SaveDirectory = directory;
        }
        else
        {
            AppSettings.OpenDirectory = directory;
        }

        AppSettings.Save();
    }

    /// <summary>Asks for any number of files to open; returns null when cancelled or not on Windows.</summary>
    public static unsafe string[]? OpenFiles(nint owner)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        var buffer = new char[MaxMultiSelect];
        var initialDirectory = AppSettings.OpenDirectory;

        fixed (char* file = buffer)
        fixed (char* filter = SaveFilter)
        fixed (char* directory = initialDirectory)
        {
            var info = new OpenFileName
            {
                StructSize = sizeof(OpenFileName),
                Owner = owner,
                Filter = (nint)filter,
                FilterIndex = 1,
                File = (nint)file,
                MaxFile = MaxMultiSelect,
                InitialDir = initialDirectory.Length > 0 ? (nint)directory : 0,
                Flags = OFN_PATHMUSTEXIST | OFN_NOCHANGEDIR | OFN_EXPLORER | OFN_FILEMUSTEXIST | OFN_ALLOWMULTISELECT,
            };

            if (!GetOpenFileName(&info))
            {
                return null;
            }
        }

        // One file is its full path; several are the folder followed by each name, separated and ended by nulls
        var parts = new string(buffer, 0, buffer.AsSpan().IndexOf("\0\0")).Split('\0');

        if (parts.Length == 1)
        {
            RememberDirectory(parts[0], save: false);
            return parts;
        }

        AppSettings.OpenDirectory = parts[0];
        AppSettings.Save();

        var files = new string[parts.Length - 1];

        for (var i = 1; i < parts.Length; i++)
        {
            files[i - 1] = Path.Combine(parts[0], parts[i]);
        }

        return files;
    }

    /// <summary>Asks for folders, several when <paramref name="multiple"/> is set; returns null when cancelled or not on Windows.</summary>
    public static unsafe string[]? PickFolders(nint owner, string title, bool multiple)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        // IFileOpenDialog is called through its vtable: QueryInterface, AddRef and Release come first
        void** dialog = null;
        var classId = FileOpenDialogClass;
        var interfaceId = FileOpenDialogInterface;

        if (CoCreateInstance(&classId, 0, CLSCTX_INPROC_SERVER, &interfaceId, (void**)&dialog) < 0)
        {
            return null;
        }

        void** results = null;

        try
        {
            var vtable = (void**)*dialog;
            var options = FOS_PICKFOLDERS | FOS_FORCEFILESYSTEM | FOS_PATHMUSTEXIST | FOS_NOCHANGEDIR;

            if (multiple)
            {
                options |= FOS_ALLOWMULTISELECT;
            }

            // SetOptions, SetTitle, Show (IModalWindow) and GetResults
            ((delegate* unmanaged[Stdcall]<void*, int, int>)vtable[9])(dialog, options);

            fixed (char* titleText = title)
            {
                ((delegate* unmanaged[Stdcall]<void*, char*, int>)vtable[17])(dialog, titleText);
            }

            // Show fails with ERROR_CANCELLED when the dialog is closed without picking
            if (((delegate* unmanaged[Stdcall]<void*, nint, int>)vtable[3])(dialog, owner) < 0
                || ((delegate* unmanaged[Stdcall]<void*, void***, int>)vtable[27])(dialog, &results) < 0)
            {
                return null;
            }

            return GetPaths(results);
        }
        finally
        {
            Release(results);
            Release(dialog);
        }
    }

    /// <summary>File system paths of the items of an IShellItemArray.</summary>
    private static unsafe string[] GetPaths(void** items)
    {
        var vtable = (void**)*items;
        uint count = 0;

        // IShellItemArray.GetCount and GetItemAt
        ((delegate* unmanaged[Stdcall]<void*, uint*, int>)vtable[7])(items, &count);
        var paths = new List<string>((int)count);

        for (uint i = 0; i < count; i++)
        {
            void** item = null;

            if (((delegate* unmanaged[Stdcall]<void*, uint, void***, int>)vtable[8])(items, i, &item) < 0)
            {
                continue;
            }

            nint name = 0;

            // IShellItem.GetDisplayName
            if (((delegate* unmanaged[Stdcall]<void*, uint, nint*, int>)((void**)*item)[5])(item, SIGDN_FILESYSPATH, &name) >= 0)
            {
                paths.Add(Marshal.PtrToStringUni(name)!);
                CoTaskMemFree(name);
            }

            Release(item);
        }

        return [.. paths];
    }

    private static unsafe void Release(void** instance)
    {
        if (instance != null)
        {
            ((delegate* unmanaged[Stdcall]<void*, uint>)((void**)*instance)[2])(instance);
        }
    }
}
