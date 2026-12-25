#if DEBUG
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Reflection.Metadata;
using System.Runtime;
using System.Runtime.Loader;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using FastUi.Automation;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Emit;
using ValveResourceFormat.Renderer;

namespace FastUi;

// Scripts run in Debug builds only, which keep the JIT, reflection and the compiler
#pragma warning disable IL2026, IL2075, IL3050

/// <summary>The eval automation tool: compiles C# statements against the loaded assemblies and runs them in the viewer.</summary>
internal sealed partial class ViewerApp
{
    private const int EvalResultLimit = 50_000;
    private const int EvalErrorLimit = 5;

    private static readonly TimeSpan EvalAbortGrace = TimeSpan.FromSeconds(3);

    /// <summary>The binder flag that makes the compiler skip all accessibility checks.</summary>
    private const uint IgnoreAccessibility = 1u << 22;

    private static readonly PropertyInfo TopLevelBinderFlags = typeof(CSharpCompilationOptions).GetProperty("TopLevelBinderFlags", BindingFlags.Instance | BindingFlags.NonPublic)!;

    /// <summary>Values that scripts keep between calls.</summary>
    private readonly Dictionary<string, object> EvalState = [];

    private const string EvalDescription = "Compile and run C# statements in the viewer process, with access to private members. The script is a method body, with type declarations allowed after the statements: `return` a value to get it back as JSON with snake_case names, and `await` does not work. "
        + "Parameters of the script: App (the ViewerApp), Tab (the tab), File (its FileView, null for other tabs), Viewer (the tab's viewer, typed, may be null), Renderer and Scene (null unless a 3D view), TabById(int) (another tab), and State, a Dictionary<string, object> that lasts between calls. "
        + "Runs on the render thread of a 3D view with its GL context, or on the UI thread when there is none or 'ui' is true. Prefer the other tools for what they cover.";

    private McpTool CreateEvalTool() => new("eval", EvalDescription,
        Schema([
            ("code", "string", "C# statements, optionally led by using directives.", false),
            ("path", "string", "Absolute path of a file with the statements, instead of 'code'.", false),
            TabArgument,
            ("ui", "boolean", "Run on the UI thread instead of the render thread.", false),
            ("timeout", "integer", "Seconds before the script is aborted, 10 by default, at most 300.", false),
        ]), Eval);

    /// <summary>Reply options for a returned object. Cached options would keep the script assembly loaded.</summary>
    private static JsonSerializerOptions CreateEvalJson() => new()
    {
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        IncludeFields = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };

    private async Task<JsonObject> Eval(JsonObject arguments, CancellationToken cancellation)
    {
        var code = (string?)arguments["code"];
        var path = (string?)arguments["path"];
        var ui = (bool?)arguments["ui"] ?? false;
        var timeout = Math.Clamp((int?)arguments["timeout"] ?? 10, 1, 300);

        if ((code == null) == (path == null))
        {
            throw new ToolException("Pass exactly one of 'code' and 'path'.");
        }

        var fileName = "eval.cs";

        if (path != null)
        {
            code = await File.ReadAllTextAsync(path, cancellation).ConfigureAwait(false);
            fileName = Path.GetFileName(path);
        }

        var (tab, viewer) = await ResolveEvalTab(arguments, cancellation).ConfigureAwait(false);
        var scene = viewer as SceneView;
        Func<int, Tab> tabById = id => FindTab(new JsonObject { ["tab"] = id });
        object?[] scriptArguments = [this, tab, tab.File, viewer, scene?.AutomationRenderer, scene?.AutomationScene, tabById, EvalState];

        var context = new AssemblyLoadContext("eval", isCollectible: true);

        try
        {
            var method = Compile(context, code!, fileName, viewer, cancellation);
            var result = await RunScript(method, scriptArguments, scene, ui, timeout, cancellation).ConfigureAwait(false);

            return new JsonObject
            {
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = result.GetRawText() }),
            };
        }
        finally
        {
            context.Unload();
        }
    }

    /// <summary>The tab a script sees and its viewer, once the tab has loaded.</summary>
    private async Task<(Tab Tab, IResourceViewer? Viewer)> ResolveEvalTab(JsonObject arguments, CancellationToken cancellation)
    {
        var deadline = DateTime.UtcNow + LoadTimeout;

        while (DateTime.UtcNow < deadline)
        {
            var (tab, loaded) = await OnUi(() =>
            {
                var tab = FindTab(arguments);
                return (tab, IsLoaded(tab));
            }).ConfigureAwait(false);

            if (loaded)
            {
                return (tab, ViewerOf(tab));
            }

            await Task.Delay(100, cancellation).ConfigureAwait(false);
        }

        throw new TimeoutException("The tab did not finish loading in time.");
    }

    private async Task<JsonElement> RunScript(MethodInfo method, object?[] arguments, SceneView? scene, bool ui, int timeout, CancellationToken cancellation)
    {
        var wait = TimeSpan.FromSeconds(timeout) + EvalAbortGrace;
        Task<JsonElement> run;

        // A cancellation aborts the script, and the call must not end before the script does
        if (scene == null || ui)
        {
            run = OnUi(() => ExecuteScript(method, arguments, timeout, cancellation));
        }
        else
        {
            run = scene.AutomationOnRender(() => ExecuteScript(method, arguments, timeout, cancellation));
        }

        try
        {
            return await run.WaitAsync(wait, CancellationToken.None).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            throw new ToolException("The script could not be aborted, probably a loop in a catch or finally block. Kill the viewer process and start it again, because quit cannot close it.");
        }
    }

    /// <summary>Runs a script and serializes its result on the calling thread, so the timeout covers both.</summary>
    private static JsonElement ExecuteScript(MethodInfo method, object?[] arguments, int timeout, CancellationToken cancellation)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(TimeSpan.FromSeconds(timeout));

        var result = default(JsonElement);

        try
        {
#pragma warning disable SYSLIB0046 // ControlledExecution is the only way to stop a script that never returns
            ControlledExecution.Run(() => result = InvokeScript(method, arguments, limit.Token), limit.Token);
#pragma warning restore SYSLIB0046
        }
#pragma warning disable CA1031 // An aborted script can throw anything from a catch or finally block
        catch (Exception) when (limit.IsCancellationRequested)
#pragma warning restore CA1031
        {
            cancellation.ThrowIfCancellationRequested();
            throw new ToolException(string.Create(CultureInfo.InvariantCulture, $"The script was aborted after {timeout}s, so viewer state may be inconsistent. Do less work per call or raise 'timeout'."));
        }

        return result;
    }

    private static JsonElement InvokeScript(MethodInfo method, object?[] arguments, CancellationToken abort)
    {
        object? returned;

#pragma warning disable CA1031 // A script can throw anything
        try
        {
            returned = method.Invoke(null, BindingFlags.DoNotWrapExceptions, null, arguments, null);
        }
        catch (Exception e) when (!abort.IsCancellationRequested)
        {
            throw new ToolException(DescribeScriptFailure(e));
        }

        JsonElement element;

        try
        {
            element = JsonSerializer.SerializeToElement(returned, CreateEvalJson());
        }
        catch (Exception e) when (!abort.IsCancellationRequested)
        {
            // A cycle's message spells out the whole path into the object
            var reason = e.GetType().Name + ": " + e.Message;
            var shortReason = reason[..Math.Min(reason.Length, 1000)];
            throw new ToolException($"The result cannot be serialized: {shortReason} Return an anonymous object with the fields you need.");
        }
#pragma warning restore CA1031

        var length = element.GetRawText().Length;

        if (length > EvalResultLimit)
        {
            throw new ToolException(string.Create(CultureInfo.InvariantCulture, $"The result is {length} characters, over the limit of {EvalResultLimit}. Return an anonymous object with the fields you need."));
        }

        return element;
    }

    /// <summary>The exception with its stack trace cut below the script, where the frames of this tool begin.</summary>
    private static string DescribeScriptFailure(Exception exception)
    {
        var text = exception.ToString();
        var scriptEntry = text.LastIndexOf("EvalScript.Run(", StringComparison.Ordinal);

        if (scriptEntry >= 0)
        {
            var lineLength = text.AsSpan(scriptEntry).IndexOf('\n');

            if (lineLength >= 0)
            {
                text = text[..(scriptEntry + lineLength)];
            }
        }

        var shortText = text[..Math.Min(text.Length, EvalResultLimit)];

        return $"The script threw {shortText}";
    }

    /// <summary>Compiles a script against every loaded assembly and loads it into <paramref name="context"/>.</summary>
    private static unsafe MethodInfo Compile(AssemblyLoadContext context, string code, string fileName, IResourceViewer? viewer, CancellationToken cancellation)
    {
        var references = new List<MetadataReference>();
        var names = new List<string>();

        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            var name = assembly.GetName().Name!;

            // Scripts of earlier calls that have not unloaded yet are named "eval-"
            if (assembly.IsDynamic || name.StartsWith("eval-", StringComparison.Ordinal) || !assembly.TryGetRawMetadata(out var pointer, out var length))
            {
                continue;
            }

            references.Add(AssemblyMetadata.Create(ModuleMetadata.CreateFromMetadata((nint)pointer, length)).GetReference());
            names.Add(name);
        }

        var source = CreateScriptSource(code, fileName, viewer, names);
        var tree = CSharpSyntaxTree.ParseText(source, encoding: Encoding.UTF8, cancellationToken: cancellation);

        var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Debug, allowUnsafe: true)
            .WithMetadataImportOptions(MetadataImportOptions.All);
        TopLevelBinderFlags.SetValue(options, Enum.ToObject(TopLevelBinderFlags.PropertyType, IgnoreAccessibility));

        var compilation = CSharpCompilation.Create($"eval-{Guid.NewGuid():N}", [tree], references, options);

        using var assemblyStream = new MemoryStream();
        using var symbolStream = new MemoryStream();
        var result = compilation.Emit(assemblyStream, symbolStream, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb), cancellationToken: cancellation);

        if (!result.Success)
        {
            var errors = result.Diagnostics.Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToList();

            // Only the first few, because one mistake often fails every line after it
            var shown = string.Join('\n', errors.Take(EvalErrorLimit));

            throw new ToolException(string.Create(CultureInfo.InvariantCulture, $"The script does not compile, with {errors.Count} errors:\n{shown}"));
        }

        assemblyStream.Position = 0;
        symbolStream.Position = 0;

        return context.LoadFromStream(assemblyStream, symbolStream).GetType("EvalScript")!.GetMethod("Run", BindingFlags.Static | BindingFlags.NonPublic)!;
    }

    /// <summary>
    /// The script as a static method. Its leading using directives go above the class, and the type
    /// declarations after its statements go below it.
    /// </summary>
    private static string CreateScriptSource(string code, string fileName, IResourceViewer? viewer, List<string> assemblyNames)
    {
        var root = CSharpSyntaxTree.ParseText(code).GetCompilationUnitRoot();
        var usingsEnd = root.Usings.FullSpan.End;
        var firstType = root.Members.FirstOrDefault(static member => member is not GlobalStatementSyntax);
        var typesStart = firstType?.FullSpan.Start ?? code.Length;

        var usings = code[..usingsEnd];
        var body = code[usingsEnd..typesStart];
        var types = code[typesStart..];
        var bodyLine = usings.AsSpan().Count('\n') + 1;
        var typesLine = code.AsSpan(0, typesStart).Count('\n') + 1;

        // The runtime type of the viewer, so that a script needs no cast
        var viewerType = (viewer?.GetType() ?? typeof(IResourceViewer)).FullName!.Replace('+', '.');
        var accessChecks = string.Join('\n', assemblyNames.Select(static name => $"[assembly: System.Runtime.CompilerServices.IgnoresAccessChecksTo(\"{name}\")]"));

        // Each # is interpolated, because a line that starts with # is read as a directive when DEBUG is off
        return string.Create(CultureInfo.InvariantCulture, $$"""
            using System;
            using System.Collections.Generic;
            using System.IO;
            using System.Linq;
            using System.Numerics;
            using System.Text;
            using FastUi;
            using OpenTK.Graphics.OpenGL;
            using ValveResourceFormat;
            using ValveResourceFormat.Renderer;
            using ValveResourceFormat.Renderer.SceneNodes;
            {{"#line"}} 1 "{{fileName}}"
            {{usings}}
            {{"#line default"}}
            {{accessChecks}}

            namespace System.Runtime.CompilerServices
            {
                [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
                internal sealed class IgnoresAccessChecksToAttribute(string assemblyName) : Attribute
                {
                    public string AssemblyName { get; } = assemblyName;
                }
            }

            internal static class EvalScript
            {
                private static object Run(FastUi.ViewerApp App, FastUi.ViewerApp.Tab Tab, FastUi.FileView File, {{viewerType}} Viewer, global::ValveResourceFormat.Renderer.Renderer Renderer, global::ValveResourceFormat.Renderer.Scene Scene, Func<int, FastUi.ViewerApp.Tab> TabById, Dictionary<string, object> State)
                {
            {{"#line"}} {{bodyLine}} "{{fileName}}"
            {{body}}
            {{"#line default"}}
                    return null;
                }
            }
            {{"#line"}} {{typesLine}} "{{fileName}}"
            {{types}}
            """);
    }
}
#endif
