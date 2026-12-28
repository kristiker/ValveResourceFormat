using OpenTK.Graphics.OpenGL;
using ValveResourceFormat.CompiledShader;
using ValveResourceFormat.Renderer.Buffers;
using ValveResourceFormat.Utils;
using Buffer = ValveResourceFormat.Renderer.Buffers.Buffer;

namespace ValveResourceFormat.Renderer;

/// <summary>
/// Copy of what lit a drawn frame, for <see cref="Renderer.RenderViewmodel"/> to light a viewmodel with after the renderer
/// moved on to its next frame. The two can draw on threads and contexts of their own that share their objects.
/// </summary>
public sealed class FrameLighting : IDisposable
{
    // Around the eye, for the viewmodel and what the eye moves until the next frame
    private const float ReachRadius = 128f;

    // The masks of the lights, the environment maps and the light probe volumes, one after the other
    private const int EnvMapWord = BarnLightConstants.MAX_BARN_LIGHT_FACES / TiledCullFeeder.ItemsPerMask;
    private const int LightProbeWord = EnvMapWord + (TiledCullFeeder.MaxItemsPerBatch / TiledCullFeeder.ItemsPerMask);
    private const int MaskWords = LightProbeWord + (TiledCullFeeder.MaxItemsPerBatch / TiledCullFeeder.ItemsPerMask);

    private StorageBuffer? lighting;
    private StorageBuffer? envMaps;
    private StorageBuffer? lightProbes;
    private StorageBuffer? barnLights;
    private readonly StorageBuffer cullBits = StorageBuffer.Allocate<uint>(ReservedBufferSlots.CullBits, "FrameCullBits", MaskWords, BufferUsage.Dynamic);
    private readonly uint[] masks = new uint[MaskWords];
    private Framebuffer? sunShadows;
    private Framebuffer? barnLightShadows;

    private Matrix4x4 worldToShadow;
    private Matrix4x4 worldToShadowCascade1;
    private Matrix4x4 worldToShadowCascade2;
    private float sunLightShadowBias;
    private Vector4 envWetness;
    private Vector4 envWetnessRipple;
    private LightCullConstants lightCull;

    internal Scene? Scene { get; private set; }
    internal RenderTexture? SceneDepth { get; private set; }
    internal RenderTexture SunShadows => sunShadows!.Depth!;
    internal RenderTexture BarnLightShadows => barnLightShadows!.Depth!;
    internal PostProcess.PostProcessRenderer.OutputSettings Output { get; private set; }

    internal void CopyFrom(Renderer renderer, LightBinner binner, RenderTexture sceneDepth)
    {
        using var _ = new GLDebugGroup("Keep Lighting");

        Scene = renderer.Scene;
        SceneDepth = sceneDepth;
        Output = renderer.Postprocess.Output;

        var (sceneLighting, sceneEnvMaps, sceneLightProbes) = Scene.LightingBuffers;
        Copy(sceneLighting, ref lighting);
        Copy(sceneEnvMaps, ref envMaps);
        Copy(sceneLightProbes, ref lightProbes);
        Copy(Scene.LightingInfo.BarnLightBuffer!, ref barnLights);

        var view = renderer.ViewBuffer!.Data;
        worldToShadow = view.WorldToShadow;
        worldToShadowCascade1 = view.WorldToShadowCascade1;
        worldToShadowCascade2 = view.WorldToShadowCascade2;
        sunLightShadowBias = view.SunLightShadowBias;
        envWetness = view.EnvWetness;
        envWetnessRipple = view.EnvWetnessRipple;

        BinLights(binner.CullConstants, renderer.Camera.Location);
    }

    /// <summary>Keeps the shadow maps of the frame, and gives the renderer the ones that were kept before to draw into.</summary>
    internal (Framebuffer Sun, Framebuffer BarnLights) SwapShadows(Framebuffer sun, Framebuffer barnLight)
        => (Swap(sun, ref sunShadows, nameof(Renderer.ShadowDepthBuffer), lEqualCompare: false),
            Swap(barnLight, ref barnLightShadows, nameof(Renderer.BarnLightShadowBuffer), lEqualCompare: true));

    // The masks of the frame are for its view. The viewmodel is all in one place, so it gets a single tile and slice
    private void BinLights(in LightCullConstants frame, Vector3 eye)
    {
        lightCull = frame;
        lightCull.LightCullPixelRemap = ViewConstants.PixelRemapIdentity;
        lightCull.LightTileShift = 31;
        lightCull.LightTileCols = 1;
        lightCull.LightTileRows = 1;
        lightCull.LightDepthSliceParams = Vector4.Zero;
        lightCull.LightTileBase = lightCull.LightSliceBase = 0;
        lightCull.EnvMapTileBase = lightCull.EnvMapBinBase = EnvMapWord;
        lightCull.LightProbeTileBase = lightCull.LightProbeBinBase = LightProbeWord;

        Array.Clear(masks);

        var lightVolumes = Scene!.LightingInfo.BinnedBarnLightVolumes;

        for (var i = 0; i < lightVolumes.Length; i++)
        {
            if (Reaches(lightVolumes[i], eye))
            {
                Mark(0, i);
            }
        }

        foreach (var envMap in Scene.LightingInfo.EnvMaps)
        {
            if (envMap.ShaderIndex is >= 0 and < TiledCullFeeder.MaxItemsPerBatch && IsNear(envMap.BoundingBox, eye))
            {
                Mark(EnvMapWord, envMap.ShaderIndex);
            }
        }

        var probes = Scene.ProbeAtlasVolumes;

        for (var i = 0; i < Math.Min(probes.Count, TiledCullFeeder.MaxItemsPerBatch); i++)
        {
            if (IsNear(probes[i].BoundingBox, eye))
            {
                Mark(LightProbeWord, i);
            }
        }

        cullBits.Update<uint>(masks, 0);
    }

    private void Mark(int firstWord, int item)
        => masks[firstWord + (item / TiledCullFeeder.ItemsPerMask)] |= 1u << (item % TiledCullFeeder.ItemsPerMask);

    private static bool IsNear(in AABB bounds, Vector3 eye) => bounds.DistanceSquared(eye) <= ReachRadius * ReachRadius;

    private static bool Reaches(in BarnLightCullVolume volume, Vector3 eye)
    {
        var range = volume.RangeSphere;

        if (range.W > 0f && Vector3.Distance(range.AsVector3(), eye) > range.W + ReachRadius)
        {
            return false;
        }

        var bounds = new AABB(new Vector3(float.MaxValue), new Vector3(float.MinValue));

        for (var corner = 0; corner < 8; corner++)
        {
            var clip = new Vector4((corner & 1) * 2 - 1, (corner & 2) - 1, corner >> 2, 1f);
            var world = Vector4.Transform(clip, volume.FrustumToWorld);
            bounds = bounds.Encapsulate(world.AsVector3() / world.W);
        }

        return IsNear(bounds, eye);
    }

    internal void SetViewConstants(ViewConstants view)
    {
        view.WorldToShadow = worldToShadow;
        view.WorldToShadowCascade1 = worldToShadowCascade1;
        view.WorldToShadowCascade2 = worldToShadowCascade2;
        view.SunLightShadowBias = sunLightShadowBias;
        view.SunShadowsEnabled = true;
        view.EnvWetness = envWetness;
        view.EnvWetnessRipple = envWetnessRipple;
        view.LightCull = lightCull;
    }

    internal void BindBuffers()
    {
        BindUniforms(lighting!, ReservedBufferSlots.Lighting);
        BindUniforms(envMaps!, ReservedBufferSlots.EnvironmentMap);
        BindUniforms(lightProbes!, ReservedBufferSlots.LightProbe);
        barnLights!.BindBufferBase(ReservedBufferSlots.BarnLights);
        cullBits.BindBufferBase();
    }

    private static void BindUniforms(StorageBuffer buffer, ReservedBufferSlots slot)
        => GL.BindBufferBase(BufferRangeTarget.UniformBuffer, (int)slot, buffer.Handle);

    private static void Copy(Buffer source, ref StorageBuffer? target)
    {
        target ??= StorageBuffer.Allocate<byte>(ReservedBufferSlots.BarnLights, "Frame" + source.Name, source.Size, BufferUsage.GpuOnly);
        GL.CopyNamedBufferSubData(source.Handle, target.Handle, 0, 0, source.Size);
    }

    // Both are drawn anew each frame, so swapping them saves a copy
    private static Framebuffer Swap(Framebuffer drawn, ref Framebuffer? kept, string name, bool lEqualCompare)
    {
        var free = kept;
        kept = drawn;

        if (free == null)
        {
            free = Framebuffer.Prepare(name, drawn.Width, drawn.Height, 0, null, drawn.DepthFormat);
            free.DepthLayers = drawn.DepthLayers;
            free.Initialize();
            free.ClearMask = drawn.ClearMask;
            free.SetShadowDepthSamplerState(lEqualCompare);
        }

        return free;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        lighting?.Delete();
        envMaps?.Delete();
        lightProbes?.Delete();
        barnLights?.Delete();
        cullBits.Delete();
        sunShadows?.Delete();
        barnLightShadows?.Delete();
    }
}
