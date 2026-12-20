using System.Runtime.InteropServices;

namespace FastUi;

/// <summary>Badges the taskbar button with the game of the selected tab, as Source 2 Viewer does.</summary>
internal static unsafe partial class TaskbarOverlay
{
    private const int IconSize = 16;

    // Vtable slots of ITaskbarList3, after the three IUnknown methods
    private const int HrInitSlot = 3;
    private const int SetOverlayIconSlot = 18;

    private static readonly Guid TaskbarListClass = new("56FDF344-FD6D-11d0-958A-006097C9A090");
    private static readonly Guid TaskbarList3Interface = new("EA1AFB91-9E28-4B86-90E9-9E9F8A5EEFAF");

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        public int IsIcon;
        public uint HotspotX;
        public uint HotspotY;
        public nint Mask;
        public nint Color;
    }

    [LibraryImport("ole32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int CoCreateInstance(in Guid classId, nint outer, uint context, in Guid interfaceId, out nint instance);

    [LibraryImport("gdi32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint CreateBitmap(int width, int height, uint planes, uint bitsPerPixel, void* bits);

    [LibraryImport("gdi32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(nint handle);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint CreateIconIndirect(IconInfo* info);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyIcon(nint icon);

    private static nint TaskbarList;
    private static int ShownAppId;

    /// <summary>Shows the icon of a Steam game on the taskbar button, or removes the badge for 0.</summary>
    public static void Show(nint window, int appId)
    {
        if (!OperatingSystem.IsWindows() || appId == ShownAppId)
        {
            return;
        }

        if (TaskbarList == 0)
        {
            // In-process server, called from the UI thread
            if (CoCreateInstance(TaskbarListClass, 0, 1, TaskbarList3Interface, out TaskbarList) < 0)
            {
                return;
            }

            Call(TaskbarList, HrInitSlot);
        }

        ShownAppId = appId;
        var pixels = appId != 0 ? GameIcons.Load(appId, IconSize) : null;
        var icon = pixels != null ? CreateIcon(pixels) : 0;

        // The taskbar keeps its own copy of the icon
        var vtable = *(nint**)TaskbarList;
        ((delegate* unmanaged[Stdcall]<nint, nint, nint, char*, int>)vtable[SetOverlayIconSlot])(TaskbarList, window, icon, null);

        if (icon != 0)
        {
            DestroyIcon(icon);
        }
    }

    private static void Call(nint instance, int slot)
    {
        var vtable = *(nint**)instance;
        ((delegate* unmanaged[Stdcall]<nint, int>)vtable[slot])(instance);
    }

    /// <summary>Creates an icon from premultiplied RGBA, which icons store as straight BGRA.</summary>
    private static nint CreateIcon(byte[] pixels)
    {
        var bgra = new byte[pixels.Length];

        for (var i = 0; i < pixels.Length; i += 4)
        {
            var alpha = pixels[i + 3];

            if (alpha == 0)
            {
                continue;
            }

            bgra[i] = (byte)(pixels[i + 2] * 255 / alpha);
            bgra[i + 1] = (byte)(pixels[i + 1] * 255 / alpha);
            bgra[i + 2] = (byte)(pixels[i] * 255 / alpha);
            bgra[i + 3] = alpha;
        }

        // An empty mask leaves transparency to the alpha channel
        var mask = new byte[IconSize * IconSize / 8];

        fixed (byte* colorBits = bgra)
        fixed (byte* maskBits = mask)
        {
            var info = new IconInfo
            {
                IsIcon = 1,
                Color = CreateBitmap(IconSize, IconSize, 1, 32, colorBits),
                Mask = CreateBitmap(IconSize, IconSize, 1, 1, maskBits),
            };

            var icon = CreateIconIndirect(&info);
            DeleteObject(info.Color);
            DeleteObject(info.Mask);
            return icon;
        }
    }
}
