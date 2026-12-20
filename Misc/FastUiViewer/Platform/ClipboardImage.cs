using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace FastUi;

/// <summary>Puts an image on the Windows clipboard as a device independent bitmap.</summary>
[SupportedOSPlatform("windows")]
internal static partial class ClipboardImage
{
    private const uint CF_DIB = 8;
    private const uint GMEM_MOVEABLE = 2;
    private const int BitmapInfoHeaderSize = 40;

    /// <summary>Copies BGRA pixels with rows top to bottom; returns false when the clipboard is busy.</summary>
    public static unsafe bool Set(ReadOnlySpan<byte> bgra, int width, int height)
    {
        var size = BitmapInfoHeaderSize + bgra.Length;
        var memory = GlobalAlloc(GMEM_MOVEABLE, (nuint)size);

        if (memory == 0)
        {
            return false;
        }

        var data = new Span<byte>((void*)GlobalLock(memory), size);
        data.Clear();
        MemoryMarshal.Write(data, BitmapInfoHeaderSize);
        MemoryMarshal.Write(data[4..], width);
        MemoryMarshal.Write(data[8..], height);
        MemoryMarshal.Write(data[12..], (short)1); // planes
        MemoryMarshal.Write(data[14..], (short)32); // bits per pixel
        MemoryMarshal.Write(data[20..], bgra.Length);

        // Bitmaps run bottom to top, and many readers do not accept the top to bottom form
        var stride = width * 4;
        var rows = data[BitmapInfoHeaderSize..];

        for (var y = 0; y < height; y++)
        {
            bgra.Slice(y * stride, stride).CopyTo(rows[((height - 1 - y) * stride)..]);
        }

        GlobalUnlock(memory);

        if (!OpenClipboard(0))
        {
            GlobalFree(memory);
            return false;
        }

        EmptyClipboard();
        var placed = SetClipboardData(CF_DIB, memory) != 0;
        CloseClipboard();

        if (!placed)
        {
            GlobalFree(memory);
        }

        return placed;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")]
    private static partial nint GlobalAlloc(uint flags, nuint bytes);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")]
    private static partial nint GlobalLock(nint memory);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalUnlock(nint memory);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")]
    private static partial nint GlobalFree(nint memory);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenClipboard(nint owner);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EmptyClipboard();

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    private static partial nint SetClipboardData(uint format, nint memory);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseClipboard();
}
