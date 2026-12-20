#if DEBUG
using ValveResourceFormat.Renderer;
using ValveResourceFormat.Renderer.Shaders;

namespace FastUi;

/// <summary>Source 2 Viewer's Validate shaders: compiles every renderer shader combination on a render thread, logging progress.</summary>
internal sealed class ShaderValidation(RenderThread thread, Action<string> log) : RenderClient(thread)
{
    private bool Done;

    /// <summary>Called on the render thread once every combination was compiled or validation failed.</summary>
    public Action? Finished { get; init; }

    /// <summary>Starts the validation once the render thread picks it up.</summary>
    public void Start() => Thread.Signal();

    internal override void Update(RendererContext context)
    {
        if (Done)
        {
            return;
        }

        Done = true;

        try
        {
            ShaderLoader.ValidateShaders(new Progress<string>(log), new ConsoleLogger(nameof(ShaderLoader)));
            log("Shader validation finished");
        }
        catch (Exception e) when (e is DirectoryNotFoundException or InvalidOperationException)
        {
            log("Shader validation failed: " + e.Message);
        }

        Close();
        Finished?.Invoke();
    }

    internal override void Release()
    {
    }
}
#endif
