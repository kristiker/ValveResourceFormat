#if DEBUG
using ValveResourceFormat.Renderer.Shaders;

namespace FastUi;

/// <summary>
/// Source 2 Viewer's shader hot reload in Debug builds: edits to the shader sources reload the shaders of every open
/// scene, and the sidebar has a Reload shaders button.
/// </summary>
internal abstract partial class SceneView
{
    private static readonly TimeSpan ChangeCoolDown = TimeSpan.FromSeconds(1);

    // Bumped on each shader change, which scenes compare with the version they reloaded last
    private static int ShaderVersion;
    private static string? ChangedShader;
    private static DateTime LastShaderChange;
    private static List<FileSystemWatcher>? ShaderWatchers;

    private int ReloadedShaderVersion;
    private volatile string? ShaderReloadError;

    /// <summary>Watches the shader source folders once for the whole app.</summary>
    private static void WatchShaders()
    {
        if (ShaderWatchers != null)
        {
            return;
        }

        var paths = new List<string>(ShaderRegistry.Directories);

        // Only set when built from shader source files, not the embedded copies
        if (ShaderParser.ShaderSourceDirectory != null)
        {
            paths.Add(ShaderParser.ShaderSourceDirectory);
        }

        ShaderWatchers = [];

        foreach (var path in paths)
        {
            var watcher = new FileSystemWatcher
            {
                Path = path,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite,
                IncludeSubdirectories = true,
                Filters = { "*.slang" },
            };

            watcher.Changed += OnShaderChanged;
            watcher.Created += OnShaderChanged;
            watcher.Renamed += OnShaderChanged;
            watcher.EnableRaisingEvents = true;
            ShaderWatchers.Add(watcher);
        }
    }

    private static void OnShaderChanged(object sender, FileSystemEventArgs e)
    {
        // Editors save several times in a row, and Visual Studio writes a temporary file first
        var now = DateTime.Now;

        if (e.FullPath.EndsWith(".TMP", StringComparison.Ordinal) || now - LastShaderChange < ChangeCoolDown)
        {
            return;
        }

        LastShaderChange = now;
        ChangedShader = e.Name;
        Interlocked.Increment(ref ShaderVersion);
        RequestShaderReload();
    }

    private static event Action? ShaderReloadRequested;

    private static void RequestShaderReload() => ShaderReloadRequested?.Invoke();

    private void StartShaderHotReload()
    {
        ReloadedShaderVersion = Volatile.Read(ref ShaderVersion);
        ShaderReloadRequested += Invalidate;
        WatchShaders();
    }

    private void StopShaderHotReload() => ShaderReloadRequested -= Invalidate;

    /// <summary>Reloads the shaders on the render thread when they changed since this scene last reloaded them.</summary>
    private void ReloadChangedShaders()
    {
        var version = Volatile.Read(ref ShaderVersion);

        if (version == ReloadedShaderVersion)
        {
            return;
        }

        ReloadedShaderVersion = version;
        ReloadShaders(ChangedShader);
    }

    private void ReloadShaders(string? name)
    {
        try
        {
            Renderer.RendererContext.ShaderLoader.ReloadAllShaders(name);
            ShaderReloadError = null;
        }
        catch (Exception e) when (e is InvalidOperationException or InvalidDataException or IOException)
        {
            ShaderReloadError = e.Message;
        }

        // The shaders that did compile are replaced even when others fail
        foreach (var scene in Renderer.Scenes)
        {
            foreach (var node in scene.AllNodes)
            {
                node.UpdateVertexArrayObjects();
            }
        }

        AvailableRenderModes = CollectRenderModes();
        Thread.WakeUi();
    }

    private void BuildShaderReload(Ui ui)
    {
        if (ShaderReloadError is { } error)
        {
            ShaderReloadError = null;
            MessageDialog.Error(error, "Failed to reload shaders");
        }

        if (Sidebar.Button(ui, "Reload shaders"))
        {
            Post(() => ReloadShaders(null));
        }
    }
}
#endif
