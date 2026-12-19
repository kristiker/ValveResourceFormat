using System.Runtime.InteropServices;
using OpenTK.Windowing.GraphicsLibraryFramework;

namespace FastUi;

/// <summary>
/// Minimal OpenGL 4.6 loader with only the entry points the UI renderer calls.
/// </summary>
internal static unsafe class Gl
{
    public const uint COLOR_BUFFER_BIT = 0x4000;
    public const uint BLEND = 0x0BE2;
    public const uint SCISSOR_TEST = 0x0C11;
    public const uint FRAMEBUFFER_SRGB = 0x8DB9;
    public const uint ONE = 1;
    public const uint ONE_MINUS_SRC_ALPHA = 0x0303;
    public const uint ONE_MINUS_SRC1_COLOR = 0x88FA;
    public const uint TRIANGLE_STRIP = 0x0005;
    public const uint FLOAT = 0x1406;
    public const uint UNSIGNED_INT = 0x1405;
    public const uint UNSIGNED_BYTE = 0x1401;
    public const uint VERTEX_SHADER = 0x8B31;
    public const uint FRAGMENT_SHADER = 0x8B30;
    public const uint COMPILE_STATUS = 0x8B81;
    public const uint LINK_STATUS = 0x8B82;
    public const uint TEXTURE_2D_ARRAY = 0x8C1A;
    public const uint R8 = 0x8229;
    public const uint RGBA8 = 0x8058;
    public const uint RED = 0x1903;
    public const uint RGBA = 0x1908;
    public const uint TEXTURE_MIN_FILTER = 0x2801;
    public const uint TEXTURE_MAG_FILTER = 0x2800;
    public const uint TEXTURE_WRAP_S = 0x2802;
    public const uint TEXTURE_WRAP_T = 0x2803;
    public const int NEAREST = 0x2600;
    public const int CLAMP_TO_EDGE = 0x812F;
    public const uint UNPACK_ALIGNMENT = 0x0CF5;
    public const uint PACK_ALIGNMENT = 0x0D05;
    public const uint RGB = 0x1907;
    public const uint MAP_WRITE_BIT = 0x0002;
    public const uint MAP_PERSISTENT_BIT = 0x0040;
    public const uint MAP_COHERENT_BIT = 0x0080;
    public const uint SYNC_GPU_COMMANDS_COMPLETE = 0x9117;
    public const uint SYNC_FLUSH_COMMANDS_BIT = 0x0001;
    public const ulong TIMEOUT_IGNORED = ulong.MaxValue;
    public const uint TIMEOUT_EXPIRED = 0x911B;
    public const uint WAIT_FAILED = 0x911D;
    public const uint RENDERER = 0x1F01;
    public const uint VERSION = 0x1F02;
    public const uint FRAMEBUFFER = 0x8D40;
    public const uint DEPTH_TEST = 0x0B71;
    public const uint STENCIL_TEST = 0x0B90;
    public const uint CULL_FACE = 0x0B44;
    public const uint DEPTH_CLAMP = 0x864F;
    public const uint POLYGON_OFFSET_FILL = 0x8037;
    public const uint SAMPLE_ALPHA_TO_COVERAGE = 0x809E;
    public const uint FRONT_AND_BACK = 0x0408;
    public const uint FILL = 0x1B02;
    public const uint FUNC_ADD = 0x8006;
    public const uint LOWER_LEFT = 0x8CA1;
    public const uint NEGATIVE_ONE_TO_ONE = 0x935E;

    public static delegate* unmanaged<float, float, float, float, void> ClearColor;
    public static delegate* unmanaged<uint, void> Clear;
    public static delegate* unmanaged<int, int, int, int, void> Viewport;
    public static delegate* unmanaged<int, int, int, int, void> Scissor;
    public static delegate* unmanaged<uint, void> Enable;
    public static delegate* unmanaged<uint, void> Disable;
    public static delegate* unmanaged<uint, uint, void> BlendFunc;
    public static delegate* unmanaged<uint, int, void> PixelStorei;
    public static delegate* unmanaged<uint, uint, void> BindFramebuffer;
    public static delegate* unmanaged<uint, uint, void> ClipControl;
    public static delegate* unmanaged<byte, void> DepthMask;
    public static delegate* unmanaged<byte, byte, byte, byte, void> ColorMask;
    public static delegate* unmanaged<uint, uint, void> PolygonMode;
    public static delegate* unmanaged<uint, void> BlendEquation;
    public static delegate* unmanaged<uint, uint, void> BindSampler;
    public static delegate* unmanaged<uint, byte*> GetString;
    public static delegate* unmanaged<int, int, int, int, uint, uint, void*, void> ReadPixels;

    public static delegate* unmanaged<uint, uint> CreateShader;
    public static delegate* unmanaged<uint, int, byte**, int*, void> ShaderSource;
    public static delegate* unmanaged<uint, void> CompileShader;
    public static delegate* unmanaged<uint, uint, int*, void> GetShaderiv;
    public static delegate* unmanaged<uint, int, int*, byte*, void> GetShaderInfoLog;
    public static delegate* unmanaged<uint, void> DeleteShader;
    public static delegate* unmanaged<uint> CreateProgram;
    public static delegate* unmanaged<uint, uint, void> AttachShader;
    public static delegate* unmanaged<uint, void> LinkProgram;
    public static delegate* unmanaged<uint, uint, int*, void> GetProgramiv;
    public static delegate* unmanaged<uint, int, int*, byte*, void> GetProgramInfoLog;
    public static delegate* unmanaged<uint, void> UseProgram;
    public static delegate* unmanaged<uint, int, float, float, void> ProgramUniform2f;

    public static delegate* unmanaged<int, uint*, void> CreateBuffers;
    public static delegate* unmanaged<int, uint*, void> DeleteBuffers;
    public static delegate* unmanaged<int, uint*, void> DeleteVertexArrays;
    public static delegate* unmanaged<uint, void> DeleteProgram;
    public static delegate* unmanaged<uint, nint, void*, uint, void> NamedBufferStorage;
    public static delegate* unmanaged<uint, nint, nint, uint, void*> MapNamedBufferRange;

    public static delegate* unmanaged<int, uint*, void> CreateVertexArrays;
    public static delegate* unmanaged<uint, void> BindVertexArray;
    public static delegate* unmanaged<uint, uint, uint, nint, int, void> VertexArrayVertexBuffer;
    public static delegate* unmanaged<uint, uint, int, uint, byte, uint, void> VertexArrayAttribFormat;
    public static delegate* unmanaged<uint, uint, int, uint, uint, void> VertexArrayAttribIFormat;
    public static delegate* unmanaged<uint, uint, uint, void> VertexArrayAttribBinding;
    public static delegate* unmanaged<uint, uint, void> EnableVertexArrayAttrib;
    public static delegate* unmanaged<uint, uint, uint, void> VertexArrayBindingDivisor;

    public static delegate* unmanaged<uint, int, uint*, void> CreateTextures;
    public static delegate* unmanaged<int, uint*, void> DeleteTextures;
    public static delegate* unmanaged<uint, int, uint, int, int, int, void> TextureStorage3D;
    public static delegate* unmanaged<uint, int, int, int, int, int, int, int, uint, uint, void*, void> TextureSubImage3D;
    public static delegate* unmanaged<uint, uint, int, void> TextureParameteri;
    public static delegate* unmanaged<uint, uint, void> BindTextureUnit;
    public static delegate* unmanaged<uint, uint, int, int, int, int, uint, uint, int, int, int, int, int, int, int, void> CopyImageSubData;

    public static delegate* unmanaged<uint, int, int, int, uint, void> DrawArraysInstancedBaseInstance;
    public static delegate* unmanaged<uint, uint, nint> FenceSync;
    public static delegate* unmanaged<nint, uint, ulong, uint> ClientWaitSync;
    public static delegate* unmanaged<nint, void> DeleteSync;
    public static delegate* unmanaged<nint, uint, ulong, void> WaitSync;
    public static delegate* unmanaged<void> Flush;

    public static void Load()
    {
        ClearColor = (delegate* unmanaged<float, float, float, float, void>)Get("glClearColor");
        Clear = (delegate* unmanaged<uint, void>)Get("glClear");
        Viewport = (delegate* unmanaged<int, int, int, int, void>)Get("glViewport");
        Scissor = (delegate* unmanaged<int, int, int, int, void>)Get("glScissor");
        Enable = (delegate* unmanaged<uint, void>)Get("glEnable");
        Disable = (delegate* unmanaged<uint, void>)Get("glDisable");
        BlendFunc = (delegate* unmanaged<uint, uint, void>)Get("glBlendFunc");
        PixelStorei = (delegate* unmanaged<uint, int, void>)Get("glPixelStorei");
        BindFramebuffer = (delegate* unmanaged<uint, uint, void>)Get("glBindFramebuffer");
        ClipControl = (delegate* unmanaged<uint, uint, void>)Get("glClipControl");
        DepthMask = (delegate* unmanaged<byte, void>)Get("glDepthMask");
        ColorMask = (delegate* unmanaged<byte, byte, byte, byte, void>)Get("glColorMask");
        PolygonMode = (delegate* unmanaged<uint, uint, void>)Get("glPolygonMode");
        BlendEquation = (delegate* unmanaged<uint, void>)Get("glBlendEquation");
        BindSampler = (delegate* unmanaged<uint, uint, void>)Get("glBindSampler");
        GetString = (delegate* unmanaged<uint, byte*>)Get("glGetString");
        ReadPixels = (delegate* unmanaged<int, int, int, int, uint, uint, void*, void>)Get("glReadPixels");

        CreateShader = (delegate* unmanaged<uint, uint>)Get("glCreateShader");
        ShaderSource = (delegate* unmanaged<uint, int, byte**, int*, void>)Get("glShaderSource");
        CompileShader = (delegate* unmanaged<uint, void>)Get("glCompileShader");
        GetShaderiv = (delegate* unmanaged<uint, uint, int*, void>)Get("glGetShaderiv");
        GetShaderInfoLog = (delegate* unmanaged<uint, int, int*, byte*, void>)Get("glGetShaderInfoLog");
        DeleteShader = (delegate* unmanaged<uint, void>)Get("glDeleteShader");
        CreateProgram = (delegate* unmanaged<uint>)Get("glCreateProgram");
        AttachShader = (delegate* unmanaged<uint, uint, void>)Get("glAttachShader");
        LinkProgram = (delegate* unmanaged<uint, void>)Get("glLinkProgram");
        GetProgramiv = (delegate* unmanaged<uint, uint, int*, void>)Get("glGetProgramiv");
        GetProgramInfoLog = (delegate* unmanaged<uint, int, int*, byte*, void>)Get("glGetProgramInfoLog");
        UseProgram = (delegate* unmanaged<uint, void>)Get("glUseProgram");
        ProgramUniform2f = (delegate* unmanaged<uint, int, float, float, void>)Get("glProgramUniform2f");

        CreateBuffers = (delegate* unmanaged<int, uint*, void>)Get("glCreateBuffers");
        DeleteBuffers = (delegate* unmanaged<int, uint*, void>)Get("glDeleteBuffers");
        DeleteVertexArrays = (delegate* unmanaged<int, uint*, void>)Get("glDeleteVertexArrays");
        DeleteProgram = (delegate* unmanaged<uint, void>)Get("glDeleteProgram");
        NamedBufferStorage = (delegate* unmanaged<uint, nint, void*, uint, void>)Get("glNamedBufferStorage");
        MapNamedBufferRange = (delegate* unmanaged<uint, nint, nint, uint, void*>)Get("glMapNamedBufferRange");

        CreateVertexArrays = (delegate* unmanaged<int, uint*, void>)Get("glCreateVertexArrays");
        BindVertexArray = (delegate* unmanaged<uint, void>)Get("glBindVertexArray");
        VertexArrayVertexBuffer = (delegate* unmanaged<uint, uint, uint, nint, int, void>)Get("glVertexArrayVertexBuffer");
        VertexArrayAttribFormat = (delegate* unmanaged<uint, uint, int, uint, byte, uint, void>)Get("glVertexArrayAttribFormat");
        VertexArrayAttribIFormat = (delegate* unmanaged<uint, uint, int, uint, uint, void>)Get("glVertexArrayAttribIFormat");
        VertexArrayAttribBinding = (delegate* unmanaged<uint, uint, uint, void>)Get("glVertexArrayAttribBinding");
        EnableVertexArrayAttrib = (delegate* unmanaged<uint, uint, void>)Get("glEnableVertexArrayAttrib");
        VertexArrayBindingDivisor = (delegate* unmanaged<uint, uint, uint, void>)Get("glVertexArrayBindingDivisor");

        CreateTextures = (delegate* unmanaged<uint, int, uint*, void>)Get("glCreateTextures");
        DeleteTextures = (delegate* unmanaged<int, uint*, void>)Get("glDeleteTextures");
        TextureStorage3D = (delegate* unmanaged<uint, int, uint, int, int, int, void>)Get("glTextureStorage3D");
        TextureSubImage3D = (delegate* unmanaged<uint, int, int, int, int, int, int, int, uint, uint, void*, void>)Get("glTextureSubImage3D");
        TextureParameteri = (delegate* unmanaged<uint, uint, int, void>)Get("glTextureParameteri");
        BindTextureUnit = (delegate* unmanaged<uint, uint, void>)Get("glBindTextureUnit");
        CopyImageSubData = (delegate* unmanaged<uint, uint, int, int, int, int, uint, uint, int, int, int, int, int, int, int, void>)Get("glCopyImageSubData");

        DrawArraysInstancedBaseInstance = (delegate* unmanaged<uint, int, int, int, uint, void>)Get("glDrawArraysInstancedBaseInstance");
        FenceSync = (delegate* unmanaged<uint, uint, nint>)Get("glFenceSync");
        ClientWaitSync = (delegate* unmanaged<nint, uint, ulong, uint>)Get("glClientWaitSync");
        DeleteSync = (delegate* unmanaged<nint, void>)Get("glDeleteSync");
        WaitSync = (delegate* unmanaged<nint, uint, ulong, void>)Get("glWaitSync");
        Flush = (delegate* unmanaged<void>)Get("glFlush");
    }

    public static string GetStringValue(uint name) => Marshal.PtrToStringUTF8((nint)GetString(name)) ?? string.Empty;

    private static void* Get(string name)
    {
        var address = GLFW.GetProcAddress(name);
        return address == 0 ? throw new EntryPointNotFoundException(name) : (void*)address;
    }
}
