using System.Runtime.InteropServices;

namespace FastUi;

/// <summary>The Windows open and save file dialogs.</summary>
internal static partial class FileDialog
{
    private const int OFN_FILEMUSTEXIST = 0x1000;
    private const int OFN_PATHMUSTEXIST = 0x800;
    private const int OFN_NOCHANGEDIR = 0x8;
    private const int OFN_EXPLORER = 0x80000;
    private const int OFN_OVERWRITEPROMPT = 0x2;
    private const int MaxPath = 32768;

    // Pairs of label and patterns, each ended by a null
    private const string OpenFilter = "Valve files (*.vpk, *_c)\0*.vpk;*_c\0All files (*.*)\0*.*\0\0";
    private const string SaveFilter = "All files (*.*)\0*.*\0\0";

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

    /// <summary>Asks for a file to open; returns null when cancelled or not on Windows.</summary>
    public static string? Open(nint owner) => Show(owner, string.Empty, save: false);

    /// <summary>Asks where to save a file, starting with <paramref name="fileName"/>; returns null when cancelled or not on Windows.</summary>
    public static string? Save(nint owner, string fileName) => Show(owner, fileName, save: true);

    private static unsafe string? Show(nint owner, string fileName, bool save)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        var buffer = new char[MaxPath];
        fileName.CopyTo(buffer);

        fixed (char* file = buffer)
        fixed (char* filter = save ? SaveFilter : OpenFilter)
        {
            var info = new OpenFileName
            {
                StructSize = sizeof(OpenFileName),
                Owner = owner,
                Filter = (nint)filter,
                File = (nint)file,
                MaxFile = MaxPath,
                Flags = OFN_PATHMUSTEXIST | OFN_NOCHANGEDIR | OFN_EXPLORER,
            };

            info.Flags |= save ? OFN_OVERWRITEPROMPT : OFN_FILEMUSTEXIST;

            var accepted = save ? GetSaveFileName(&info) : GetOpenFileName(&info);
            return accepted ? new string(file) : null;
        }
    }
}
