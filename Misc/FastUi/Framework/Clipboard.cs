using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SDL;
using static SDL.SDL3;

namespace FastUi;

/// <summary>The system clipboard. Call from the main thread.</summary>
internal static unsafe class Clipboard
{
    /// <summary>Text on the clipboard, empty when there is none.</summary>
    public static string GetText() => SDL_GetClipboardText() ?? string.Empty;

    public static void SetText(string text) => SDL_SetClipboardText(text);

    /// <summary>An image offered to other apps, encoded when one asks for it.</summary>
    private sealed class OfferedImage(byte[] rgb, int width, int height)
    {
        /// <summary>The image as encoded for each format asked for so far, which SDL reads until the clipboard changes.</summary>
        private nint Bitmap;
        private nuint BitmapSize;
        private nint Png;
        private nuint PngSize;

        public nint Encode(bool png, nuint* size)
        {
            if (png)
            {
                if (Png == 0)
                {
                    Png = Encode(png, out PngSize);
                }

                *size = PngSize;
                return Png;
            }

            if (Bitmap == 0)
            {
                Bitmap = Encode(png, out BitmapSize);
            }

            *size = BitmapSize;
            return Bitmap;
        }

        private nint Encode(bool png, out nuint size)
        {
            size = 0;

            fixed (byte* pixels = rgb)
            {
                var surface = SDL_CreateSurfaceFrom(width, height, SDL_PixelFormat.SDL_PIXELFORMAT_RGB24, (nint)pixels, width * 3);
                var stream = SDL_IOFromDynamicMem();
                var written = png ? SDL_SavePNG_IO(surface, stream, false) : SDL_SaveBMP_IO(surface, stream, false);
                SDL_DestroySurface(surface);

                if (!written)
                {
                    SDL_CloseIO(stream);
                    return 0;
                }

                // Take the memory from the stream, which would free it
                var properties = SDL_GetIOProperties(stream);
                var memory = SDL_GetPointerProperty(properties, SDL_PROP_IOSTREAM_DYNAMIC_MEMORY_POINTER, 0);
                size = (nuint)SDL_GetIOSize(stream);
                SDL_SetPointerProperty(properties, SDL_PROP_IOSTREAM_DYNAMIC_MEMORY_POINTER, 0);
                SDL_CloseIO(stream);
                return memory;
            }
        }

        public void Free()
        {
            SDL_free(Bitmap);
            SDL_free(Png);
        }
    }

    /// <summary>Copies an image of tightly packed RGB pixels, rows top to bottom; returns false when the clipboard is busy.</summary>
    public static bool SetImage(byte[] rgb, int width, int height)
    {
        var image = GCHandle.ToIntPtr(GCHandle.Alloc(new OfferedImage(rgb, width, height)));

        fixed (byte* bitmap = "image/bmp"u8)
        fixed (byte* png = "image/png"u8)
        {
            // Windows takes only the first, and more of its apps paste bitmaps
            var types = stackalloc byte*[] { bitmap, png };
            return SDL_SetClipboardData(&GetData, &FreeData, image, types, 2);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint GetData(nint userdata, byte* mimeType, nuint* size)
    {
        *size = 0;

        // SDL asks for no type when it replaces the data
        if (mimeType == null)
        {
            return 0;
        }

        var image = (OfferedImage)GCHandle.FromIntPtr(userdata).Target!;
        return image.Encode(MemoryMarshal.CreateReadOnlySpanFromNullTerminated(mimeType).SequenceEqual("image/png"u8), size);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void FreeData(nint userdata)
    {
        var handle = GCHandle.FromIntPtr(userdata);
        ((OfferedImage)handle.Target!).Free();
        handle.Free();
    }
}
