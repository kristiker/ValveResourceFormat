using System.Runtime.InteropServices;

namespace FastUi;

/// <summary>The Windows open file dialog, for File &gt; Open.</summary>
internal static partial class OpenFileDialog
{
    private const int OFN_FILEMUSTEXIST = 0x1000;
    private const int OFN_PATHMUSTEXIST = 0x800;
    private const int OFN_NOCHANGEDIR = 0x8;
    private const int OFN_EXPLORER = 0x80000;
    private const int MaxPath = 32768;

    // Pairs of label and patterns, each ended by a null
    private const string Filter = "Valve files (*.vpk, *_c)\0*.vpk;*_c\0All files (*.*)\0*.*\0\0";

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
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetOpenFileName(OpenFileName* info);

    /// <summary>Asks for a file to open; returns null when cancelled or not on Windows.</summary>
    public static unsafe string? Show(nint owner)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        var buffer = new char[MaxPath];

        fixed (char* file = buffer)
        fixed (char* filter = Filter)
        {
            var info = new OpenFileName
            {
                StructSize = sizeof(OpenFileName),
                Owner = owner,
                Filter = (nint)filter,
                File = (nint)file,
                MaxFile = MaxPath,
                Flags = OFN_FILEMUSTEXIST | OFN_PATHMUSTEXIST | OFN_NOCHANGEDIR | OFN_EXPLORER,
            };

            if (!GetOpenFileName(&info))
            {
                return null;
            }

            return new string(file);
        }
    }
}
