using System.Diagnostics;
using OpenTK.Graphics.OpenGL;
using ValvePak;
using ValveResourceFormat;
using ValveResourceFormat.CompiledShader;
using ValveResourceFormat.Renderer;
using ValveResourceFormat.Renderer.Shaders;
using ValveResourceFormat.ResourceTypes;
using ValveResourceFormat.TextureDecoders;

namespace FastUi;

/// <summary>
/// Texture previews for package entries, rendered on a <see cref="RenderThread"/> with the GPU decode shader into
/// tiles of one shared atlas, so a whole grid of previews draws as a single texture. Only the newest requests are
/// rendered first, and tiles not shown for longest are reused when the atlas is full.
/// </summary>
internal sealed unsafe class Thumbnails : RenderClient, IDisposable
{
    private const int AtlasSize = 2048;
    private const int AtlasMipLevels = 4;
    private const int RendersPerWake = 4;

    private enum SlotState
    {
        Queued,
        Ready,
        Failed,
        Evicted,
    }

    private sealed class Slot(PackageEntry entry)
    {
        public PackageEntry Entry => entry;
        public SlotState State;
        public int Tile = -1;
        public long LastWanted;
    }

    private readonly Package Package;
    private readonly int TileSize;
    private readonly int Columns;
    private readonly Lock Sync = new();

    // Under Sync
    private readonly Dictionary<PackageEntry, Slot> Slots = [];
    private readonly Stack<Slot> Requests = [];
    private readonly List<(nint Fence, Slot[] Slots)> Completed = [];
    private long UiFrame;

    // Render thread only
    private readonly Slot?[] Tiles;
    private readonly Dictionary<TextureTarget, Shader> Shaders = [];
    private int AtlasTexture;
    private Framebuffer? Target;

    /// <summary>GL name of the atlas, or 0 until the render thread created it.</summary>
    public uint Atlas { get; private set; }

    public Thumbnails(RenderThread thread, Package package, int tileSize) : base(thread)
    {
        Package = package;
        TileSize = tileSize;
        Columns = AtlasSize / tileSize;
        Tiles = new Slot?[Columns * Columns];
    }

    /// <summary>True while a requested preview is not shown yet, which holds back startup screenshots.</summary>
    public bool Busy
    {
        get
        {
            lock (Sync)
            {
                return Atlas == 0 || Slots.Values.Any(static slot => slot.State == SlotState.Queued);
            }
        }
    }

    /// <summary>True for entries that can have a preview.</summary>
    public static bool Supports(PackageEntry entry) => entry.TypeName == "vtex_c";

    /// <summary>Starts a frame on the UI thread, marking tiles whose render the GPU finished as ready.</summary>
    public void BeginFrame(Ui ui)
    {
        lock (Sync)
        {
            UiFrame++;

            for (var i = Completed.Count - 1; i >= 0; i--)
            {
                var (fence, slots) = Completed[i];

                if (Gl.ClientWaitSync(fence, 0, 0) == Gl.TIMEOUT_EXPIRED)
                {
                    ui.RequestFrame();
                    continue;
                }

                Gl.DeleteSync(fence);
                Completed.RemoveAt(i);
                ui.ForcePresent = true;

                foreach (var slot in slots)
                {
                    if (slot.State == SlotState.Queued && slot.Tile >= 0)
                    {
                        slot.State = SlotState.Ready;
                    }
                }
            }
        }
    }

    /// <summary>
    /// Gets the atlas region of an entry's preview as (left, top, right, bottom), queueing it when not rendered yet.
    /// Call for entries shown this frame, on the UI thread.
    /// </summary>
    public bool TryGet(PackageEntry entry, out Vector4 uv)
    {
        uv = default;
        var queue = false;

        lock (Sync)
        {
            if (!Slots.TryGetValue(entry, out var slot))
            {
                slot = new Slot(entry);
                Slots.Add(entry, slot);
                queue = true;
            }
            else if (slot.State == SlotState.Evicted)
            {
                slot.State = SlotState.Queued;
                queue = true;
            }

            slot.LastWanted = UiFrame;

            if (queue)
            {
                Requests.Push(slot);
            }
            else if (slot.State == SlotState.Ready)
            {
                var size = (float)TileSize / AtlasSize;
                var x = (slot.Tile % Columns) * size;
                var y = (slot.Tile / Columns) * size;
                uv = new Vector4(x, y, x + size, y + size);
                return true;
            }
        }

        if (queue)
        {
            Thread.Signal();
        }

        return false;
    }

    internal override void Update(RendererContext context)
    {
        if (Target == null)
        {
            CreateAtlas(context);
        }

        var rendered = new List<Slot>(RendersPerWake);

        while (rendered.Count < RendersPerWake && TakeRequest() is { } slot)
        {
            if (Render(context, slot))
            {
                rendered.Add(slot);
            }
        }

        if (rendered.Count > 0)
        {
            GL.GenerateTextureMipmap(AtlasTexture);
            var fence = GL.FenceSync(SyncCondition.SyncGpuCommandsComplete, WaitSyncFlags.None);
            GL.Flush();

            lock (Sync)
            {
                Completed.Add((fence, [.. rendered]));
            }

            Thread.WakeUi();
        }

        lock (Sync)
        {
            if (Requests.Count > 0)
            {
                Thread.Signal();
            }
        }
    }

    private void CreateAtlas(RendererContext context)
    {
        // Upload only the mips a tile can show
        context.MaxTextureSize = TileSize;

        GL.CreateTextures(TextureTarget.Texture2D, 1, out AtlasTexture);
        GL.TextureStorage2D(AtlasTexture, AtlasMipLevels, SizedInternalFormat.Rgba8, AtlasSize, AtlasSize);
        GL.ClearTexImage(AtlasTexture, 0, PixelFormat.Rgba, PixelType.UnsignedByte, 0);
        GL.TextureParameter(AtlasTexture, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.LinearMipmapLinear);
        GL.TextureParameter(AtlasTexture, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);

        Target = Framebuffer.Prepare("Thumbnail", TileSize, TileSize, 0, ImageFormat.RGBA8888, null);
        Target.Initialize();
        Atlas = (uint)AtlasTexture;
    }

    /// <summary>Pops the newest request still on screen, dropping ones scrolled away.</summary>
    private Slot? TakeRequest()
    {
        lock (Sync)
        {
            while (Requests.TryPop(out var slot))
            {
                if (UiFrame - slot.LastWanted < 2)
                {
                    return slot;
                }

                slot.State = SlotState.Evicted;
            }

            return null;
        }
    }

    private bool Render(RendererContext context, Slot slot)
    {
        using var resource = ReadResource(slot.Entry);

        if (resource?.DataBlock is not Texture data)
        {
            lock (Sync)
            {
                slot.State = SlotState.Failed;
            }

            return false;
        }

        var texture = context.MaterialLoader.LoadTexture(resource);

        try
        {
            var shader = GetShader(context, texture.Target);
            var scale = MathF.Min((float)TileSize / data.ActualWidth, (float)TileSize / data.ActualHeight);
            var width = Math.Max(1, (int)MathF.Round(data.ActualWidth * scale));
            var height = Math.Max(1, (int)MathF.Round(data.ActualHeight * scale));

            GraphicsContext.RenderState.SetViewport(0, 0, width, height);
            Target!.Bind(FramebufferTarget.Framebuffer);
            GL.ClearColor(0, 0, 0, 0);
            GL.Clear(ClearBufferMask.ColorBufferBit);
            GL.DepthMask(false);
            GL.Disable(EnableCap.DepthTest);

            // Premultiply the decoded colour by its alpha, as the UI composites premultiplied colour
            GL.Enable(EnableCap.Blend);
            GL.BlendFuncSeparate(BlendingFactorSrc.SrcAlpha, BlendingFactorDest.Zero, BlendingFactorSrc.One, BlendingFactorDest.Zero);

            shader.Use();
            shader.SetUniform("g_bTextureViewer", false);
            shader.SetUniform("g_vViewportSize", new Vector2(width, height));
            shader.SetTexture("g_tInputTexture", texture);
            shader.SetUniform("g_vInputTextureSize", new Vector4(data.ActualWidth, data.ActualHeight, texture.Depth, texture.NumMipLevels));
            shader.SetUniform("g_nSelectedMip", 0);
            shader.SetUniform("g_nSelectedDepth", 0);
            shader.SetUniform("g_nSelectedCubeFace", 0);
            shader.SetUniform("g_nSelectedChannels", TextureView.GetDefaultChannels(resource, data, preview: true).PackedValue);
            shader.SetUniform("g_nDecodeFlags", (int)data.RetrieveCodecFromResourceEditInfo());

            GL.BindVertexArray(context.MeshBufferCache.EmptyVAO);
            GL.DrawArrays(PrimitiveType.Triangles, 0, 3);
            GL.Disable(EnableCap.Blend);

            var tile = AllocateTile(slot);
            var tileX = (tile % Columns) * TileSize;
            var tileY = (tile / Columns) * TileSize;

            GL.ClearTexSubImage(AtlasTexture, 0, tileX, tileY, 0, TileSize, TileSize, 1, PixelFormat.Rgba, PixelType.UnsignedByte, 0);
            GL.CopyImageSubData(Target.Color!.Handle, ImageTarget.Texture2D, 0, 0, 0, 0,
                AtlasTexture, ImageTarget.Texture2D, 0, tileX + ((TileSize - width) / 2), tileY + ((TileSize - height) / 2), 0,
                width, height, 1);
            return true;
        }
        catch (Exception e) when (e is NotSupportedException or InvalidDataException)
        {
            lock (Sync)
            {
                slot.State = SlotState.Failed;
            }

            return false;
        }
        finally
        {
            texture.Delete();
        }
    }

    private Resource? ReadResource(PackageEntry entry)
    {
        try
        {
            var resource = new Resource { FileName = entry.GetFullPath() };
            resource.Read(Package.GetMemoryMappedStreamIfPossible(entry));
            return resource;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or NotSupportedException)
        {
            return null;
        }
    }

    private Shader GetShader(RendererContext context, TextureTarget target)
    {
        if (!Shaders.TryGetValue(target, out var shader))
        {
            shader = context.ShaderLoader.LoadShader("texture_decode", (TextureView.GetTextureTypeDefine(target), 1));
            Shaders.Add(target, shader);
        }

        return shader;
    }

    /// <summary>Gives the slot a free tile, or the one shown longest ago.</summary>
    private int AllocateTile(Slot slot)
    {
        lock (Sync)
        {
            var best = -1;
            var oldest = long.MaxValue;

            for (var i = 0; i < Tiles.Length; i++)
            {
                var owner = Tiles[i];

                if (owner == null)
                {
                    best = i;
                    break;
                }

                // Tiles drawn in the last frames may still be read by the GPU
                if (owner.LastWanted < oldest && UiFrame - owner.LastWanted > 2)
                {
                    oldest = owner.LastWanted;
                    best = i;
                }
            }

            Debug.Assert(best >= 0, "The atlas holds more tiles than one screen shows.");

            if (Tiles[best] is { } evicted)
            {
                evicted.State = SlotState.Evicted;
                evicted.Tile = -1;
            }

            Tiles[best] = slot;
            slot.Tile = best;
            return best;
        }
    }

    internal override void Release()
    {
        Target?.Delete();

        if (AtlasTexture != 0)
        {
            GL.DeleteTexture(AtlasTexture);
        }

        foreach (var (fence, _) in Completed)
        {
            GL.DeleteSync(fence);
        }
    }

    public void Dispose() => Close();
}
