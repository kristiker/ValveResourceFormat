#if DEBUG
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using FastUi.Automation;
using ValveResourceFormat.IO;

namespace FastUi;

/// <summary>The automation tools of <c>--mcp</c>, which drive the tabs from another process as Source 2 Viewer's do.</summary>
internal sealed partial class ViewerApp
{
    private static readonly TimeSpan LoadTimeout = TimeSpan.FromMinutes(3);

    private McpServer? Automation;
    private int AutomationPort;
    private readonly Dictionary<Tab, int> TabIds = [];
    private int LastTabId;

    /// <summary>Reads <c>--mcp</c> or <c>--mcp=port</c>; returns whether the argument was one.</summary>
    private bool ParseAutomationArgument(string argument)
    {
        if (argument == "--mcp")
        {
            AutomationPort = McpServer.DefaultPort;
            return true;
        }

        if (argument.StartsWith("--mcp=", StringComparison.Ordinal) && int.TryParse(argument.AsSpan(6), CultureInfo.InvariantCulture, out var port))
        {
            AutomationPort = port;
            return true;
        }

        return false;
    }

    private void StartAutomation()
    {
        if (AutomationPort != 0)
        {
            Automation = new McpServer(AutomationPort, CreateTools());
        }
    }

    private McpTool[] CreateTools() =>
    [
        new("get_status", "Return the open tabs, with their ids, files and viewers, and which is active.", Schema([]), (_, _) => OnUi(GetStatus)),
        new("open_file", "Open a file and wait for its tab to load. 'path' is an absolute path, or vpk:<package path>:<inner path> for a file in a package.",
            Schema([("path", "string", "The file to open.", true)]), OpenFile),
        new("close_tab", "Close a tab.", Schema([TabArgument]), (arguments, _) => OnUi(() => CloseTab(arguments))),
        new("select_tab", "Make a tab the active one.", Schema([TabArgument]), (arguments, _) => OnUi(() => SelectTab(arguments))),
        new("screenshot", "Capture the window as it shows now. 'path' also keeps the PNG.", Schema([("path", "string", "Absolute path of a .png file to write.", false)]), Screenshot),
        new("camera", "Read the camera of a 3D tab, or move it at once to 'position' and 'angles'.",
            Schema([TabArgument, ("position", "array", "[x, y, z] in world units.", false), ("angles", "array", "[pitch, yaw, roll] in degrees, pitch positive downwards.", false)]), Camera),
        new("get_log", "Read the console log, oldest first. 'since' skips the lines an earlier call returned.",
            Schema([("since", "integer", "Index of the first line to return.", false)]), (arguments, _) => OnUi(() => GetLog(arguments))),
        new("quit", "Close the viewer.", Schema([]), (_, _) => OnUi(Quit)),
    ];

    private static readonly (string Name, string Type, string Description, bool Required) TabArgument = ("tab", "integer", "Tab id. Defaults to the active tab.", false);

    private static JsonObject Schema((string Name, string Type, string Description, bool Required)[] arguments)
    {
        var properties = new JsonObject();
        var required = new JsonArray();

        foreach (var (name, type, description, isRequired) in arguments)
        {
            var property = new JsonObject { ["type"] = type, ["description"] = description };

            if (type == "array")
            {
                property["items"] = new JsonObject { ["type"] = "number" };
                property["minItems"] = 3;
                property["maxItems"] = 3;
            }

            properties[name] = property;

            if (isRequired)
            {
                required.Add((JsonNode)name);
            }
        }

        var schema = new JsonObject { ["type"] = "object", ["properties"] = properties };

        if (required.Count > 0)
        {
            schema["required"] = required;
        }

        return schema;
    }

    /// <summary>Runs <paramref name="work"/> on the UI thread before its next frame.</summary>
    private Task<T> OnUi<T>(Func<T> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);

        PendingActions.Enqueue(() =>
        {
            try
            {
                done.SetResult(work());
            }
#pragma warning disable CA1031 // The failure is handed to the caller
            catch (Exception e)
#pragma warning restore CA1031
            {
                done.SetException(e);
            }
        });

        Wake();
        return done.Task;
    }

    // Text only a model reads, so nothing is escaped beyond what JSON needs
    private static readonly JsonSerializerOptions ReplyJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static JsonObject Reply(JsonNode result) => new()
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = result.ToJsonString(ReplyJson) }),
    };

    private int IdOf(Tab tab)
    {
        if (!TabIds.TryGetValue(tab, out var id))
        {
            id = ++LastTabId;
            TabIds.Add(tab, id);
        }

        return id;
    }

    /// <summary>The tab the 'tab' argument names, or the active one.</summary>
    private Tab FindTab(JsonObject arguments)
    {
        if (arguments["tab"] is not { } tabId)
        {
            return Tabs[SelectedTab];
        }

        var id = (int)tabId;

        foreach (var tab in Tabs)
        {
            if (TabIds.TryGetValue(tab, out var other) && other == id)
            {
                return tab;
            }
        }

        throw new ToolException(string.Create(CultureInfo.InvariantCulture, $"There is no tab {id}. get_status lists the open tabs."));
    }

    private static IResourceViewer? ViewerOf(Tab tab) => tab.File?.Viewer;

    private static bool IsLoaded(Tab tab) => tab.File?.IsReady ?? tab.Package?.Done ?? true;

    private JsonObject DescribeTab(Tab tab)
    {
        var description = new JsonObject
        {
            ["tab"] = IdOf(tab),
            ["title"] = tab.Title,
            ["path"] = TabPath(tab),
        };

        if (ViewerOf(tab) is { } viewer)
        {
            description["viewer"] = viewer.GetType().Name;
        }

        if (!IsLoaded(tab))
        {
            description["loading"] = true;
        }

        if (Tabs.IndexOf(tab) == SelectedTab)
        {
            description["active"] = true;
        }

        return description;
    }

    private JsonObject GetStatus()
    {
        var tabs = new JsonArray();

        foreach (var tab in Tabs)
        {
            tabs.Add((JsonNode)DescribeTab(tab));
        }

        return Reply(new JsonObject { ["tabs"] = tabs });
    }

    private async Task<JsonObject> OpenFile(JsonObject arguments, CancellationToken cancellation)
    {
        var path = (string?)arguments["path"] ?? throw new ToolException("open_file needs 'path'.");
        string? innerPath = null;

        if (VpkLink.IsVpkLink(path))
        {
            var (packages, inner) = VpkLink.Parse(path);
            innerPath = packages.Count > 0 ? inner : null;
        }
        else if (!File.Exists(path))
        {
            throw new ToolException($"File '{path}' does not exist.");
        }

        await OnUi(() =>
        {
            OpenFromDisk(path);
            return true;
        }).ConfigureAwait(false);

        var fullPath = innerPath == null ? Path.GetFullPath(path) : null;
        var deadline = DateTime.UtcNow + LoadTimeout;

        while (DateTime.UtcNow < deadline)
        {
            var found = await OnUi(() =>
            {
                var tab = Tabs.Find(tab => innerPath != null
                    ? string.Equals(tab.File?.Path, innerPath, StringComparison.OrdinalIgnoreCase)
                    : string.Equals(TabPath(tab), fullPath, StringComparison.OrdinalIgnoreCase));

                return tab != null && IsLoaded(tab) ? DescribeTab(tab) : null;
            }).ConfigureAwait(false);

            if (found != null)
            {
                return Reply(found);
            }

            await Task.Delay(100, cancellation).ConfigureAwait(false);
        }

        throw new TimeoutException($"'{path}' did not finish loading in time; get_status shows its tab.");
    }

    private JsonObject CloseTab(JsonObject arguments)
    {
        var tab = FindTab(arguments);

        if (tab.IsConsole)
        {
            throw new ToolException("The console tab cannot be closed.");
        }

        RequestCloseTab(Tabs.IndexOf(tab));
        return Reply(new JsonObject { ["closed"] = !Tabs.Contains(tab) });
    }

    private JsonObject SelectTab(JsonObject arguments)
    {
        var tab = FindTab(arguments);
        SelectedTab = Tabs.IndexOf(tab);
        return Reply(DescribeTab(tab));
    }

    private async Task<JsonObject> Screenshot(JsonObject arguments, CancellationToken cancellation)
    {
        var path = (string?)arguments["path"] ?? Path.Join(Path.GetTempPath(), "fastuiviewer_screenshot.png");
        var capture = await OnUi(() => AppHost.CaptureWindow(path)).ConfigureAwait(false);
        await capture.WaitAsync(cancellation).ConfigureAwait(false);

        var png = await File.ReadAllBytesAsync(path, cancellation).ConfigureAwait(false);

        return new JsonObject
        {
            ["content"] = new JsonArray(
                new JsonObject { ["type"] = "text", ["text"] = new JsonObject { ["path"] = path }.ToJsonString(ReplyJson) },
                new JsonObject { ["type"] = "image", ["data"] = Convert.ToBase64String(png), ["mimeType"] = "image/png" }),
        };
    }

    private async Task<JsonObject> Camera(JsonObject arguments, CancellationToken cancellation)
    {
        var view = await WaitForScene(arguments, cancellation).ConfigureAwait(false);
        var (position, angles) = await view.AutomationCamera(ReadVector(arguments, "position"), ReadVector(arguments, "angles")).ConfigureAwait(false);

        return Reply(new JsonObject
        {
            ["position"] = WriteVector(position),
            ["angles"] = WriteVector(angles),
        });
    }

    /// <summary>The 3D view of the named tab once it loaded.</summary>
    private async Task<SceneView> WaitForScene(JsonObject arguments, CancellationToken cancellation)
    {
        var deadline = DateTime.UtcNow + LoadTimeout;

        while (DateTime.UtcNow < deadline)
        {
            var (view, loaded) = await OnUi(() =>
            {
                var tab = FindTab(arguments);
                return (ViewerOf(tab) as SceneView, IsLoaded(tab));
            }).ConfigureAwait(false);

            if (loaded)
            {
                return view ?? throw new ToolException("The tab has no 3D view.");
            }

            await Task.Delay(100, cancellation).ConfigureAwait(false);
        }

        throw new TimeoutException("The tab did not finish loading in time.");
    }

    private static Vector3? ReadVector(JsonObject arguments, string name)
    {
        if (arguments[name] is not JsonArray { Count: 3 } values)
        {
            return arguments[name] == null ? null : throw new ToolException($"'{name}' must be three numbers.");
        }

        return new Vector3((float)values[0]!, (float)values[1]!, (float)values[2]!);
    }

    private static JsonArray WriteVector(Vector3 value) => new(MathF.Round(value.X, 2), MathF.Round(value.Y, 2), MathF.Round(value.Z, 2));

    private JsonObject GetLog(JsonObject arguments)
    {
        var since = Math.Clamp((int?)arguments["since"] ?? 0, 0, ConsoleLines.Count);
        var lines = new JsonArray();

        for (var i = since; i < ConsoleLines.Count; i++)
        {
            lines.Add((JsonNode)ConsoleLines[i]);
        }

        return Reply(new JsonObject { ["lines"] = lines, ["next"] = ConsoleLines.Count });
    }

    private JsonObject Quit()
    {
        ExitRequested = true;
        return Reply(new JsonObject { ["closing"] = true });
    }
}
#endif
