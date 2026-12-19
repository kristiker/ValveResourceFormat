#if DEBUG
using System.Globalization;
using System.Diagnostics;
using System.IO.Enumeration;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FastUi.Automation;
using SkiaSharp;
using ValveResourceFormat.Utils;
using ValvePak;
using ValveResourceFormat.IO;

namespace FastUi;

/// <summary>The automation tools of <c>--mcp</c>, which drive the tabs from another process as Source 2 Viewer's do.</summary>
internal sealed partial class ViewerApp
{
    private static readonly TimeSpan LoadTimeout = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan FrameTimeout = TimeSpan.FromSeconds(30);

    private McpServer? Automation;

    // Run at the start of the next frame, once the frame they were queued in has built the sidebar
    private readonly List<Action> AfterFrameActions = [];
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
            Automation = new McpServer(AutomationPort, [.. CreateTools(), CreateEvalTool()]);
            AutomationClock.IsEnabled = true;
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
            Schema([
                ("since", "integer", "Index of the first line to return, from an earlier 'next'.", false),
                ("level", "string", "Lowest level to return: debug, info (default), warn or error.", false),
                ("include", "string", "Case insensitive regex the lines must match.", false),
            ]), (arguments, _) => OnUi(() => GetLog(arguments))),
        new("quit", "Close the viewer.", Schema([]), (_, _) => OnUi(Quit)),
        new("get_info", "Describe a tab without selecting it: its file, its viewer and its inner tabs.", Schema([TabArgument]), (arguments, _) => OnUi(() => GetInfo(arguments))),
        new("select_sub_tab", "List the inner tabs of a tab, such as the DATA and block tabs of a resource. 'name' selects one.",
            Schema([TabArgument, ("name", "string", "Exact title of the inner tab to select.", false)]), (arguments, _) => OnUi(() => SelectSubTab(arguments))),
        new("reload_tab", "Reopen a tab from its file and wait for it to load. The tab gets a new id, and 'replaced' is the old one.", Schema([TabArgument]), ReloadTab),
        new("list_package", "List the files of a package tab or of a .vpk on disk, sorted by path, with sizes in bytes.",
            Schema([
                TabArgument,
                ("package", "string", "Absolute path of a .vpk on disk to read instead of a tab.", false),
                ("folder", "string", "Only files under this folder, such as models/heroes.", false),
                ("pattern", "string", "Case insensitive wildcard with * and ?, such as *.vmdl_c. Matches the file name, or the whole path if it contains a /.", false),
                ("offset", "integer", "Files to skip, from 'next_offset'.", false),
                ("limit", "integer", "Maximum files, 100 by default.", false),
            ]), ListPackage),
        new("compare_screenshots", "Compare two image files pixel by pixel. Counts the pixels that differ by more than 'threshold' in any channel.",
            Schema([("a", "string", "Absolute path of the first image.", true), ("b", "string", "Absolute path of the second image.", true), ("threshold", "integer", "Largest channel difference still counted as equal, 0 by default.", false)]),
            (arguments, _) => Task.FromResult(CompareScreenshots(arguments))),
        new("pause", "Hold the simulation of every 3D tab still: entities, particles, animation and shader time. The camera still moves.",
            Schema([("paused", "boolean", "False returns to real time and ends a running step.", false)]), (arguments, _) => Task.FromResult(Pause(arguments))),
        new("step", "Pause, then simulate 'seconds' over frames of 'timestep' each and wait until they are drawn, so captures do not depend on the frame rate.",
            Schema([TabArgument, ("seconds", "number", "Seconds to simulate, up to 600.", true), ("timestep", "number", "Seconds per frame, 1/64 by default.", false)]), Step),
        new("pick", "Identify what a 3D tab draws at a pixel: the node, its entity id and materials, and the world position and distance from the depth buffer. Pixels start at the top left of the render area, whose size camera returns as 'viewport'.",
            Schema([TabArgument, ("x", "integer", "Pixel X. Defaults to the centre.", false), ("y", "integer", "Pixel Y. Defaults to the centre.", false)]), Pick),
        new("trace", "Trace a ray, or sweep a box, against what the player collides with in a 3D tab: the static world and solid entities such as doors. A hit without an entity is the world.",
            Schema([
                TabArgument,
                ("from", "array", "Start point. Defaults to the camera position, which the reply then gives.", false),
                ("direction", "array", "Direction. Defaults to the camera view direction.", false),
                ("to", "array", "End point, instead of 'direction'.", false),
                ("max_distance", "number", "World units to trace along 'direction', 65536 by default.", false),
                ("hull", "array", "Half extents of a box to sweep. The player box is [16, 16, 36].", false),
                ("triggers", "boolean", "Also stop at enabled trigger volumes.", false),
            ]), Trace),
        new("find_entities", "Search the entities of a map and of the spawn groups it loaded, such as its 3D sky. An entity must match every filter given. 'classname', 'targetname' and 'value' are case insensitive regular expressions: anchor with ^ and $. Returns entity ids, and 'next_offset' when more match.",
            Schema([
                TabArgument,
                ("classname", "string", "Classname regex.", false),
                ("targetname", "string", "Targetname regex.", false),
                ("key", "string", "Exact key the entity must have.", false),
                ("value", "string", "Regex for the value of 'key', or of any key.", false),
                ("trigger", "boolean", "True for only triggers, false for none.", false),
                ("sky", "boolean", "True for only 3D sky entities, false for none.", false),
                ("near", "array", "Only entities within 'radius' of this point.", false),
                ("radius", "number", "World units from 'near', 512 by default.", false),
                ("fields", "strings", "Exact keys to return with each match.", false),
                ("offset", "integer", "An earlier 'next_offset'.", false),
                ("limit", "integer", "Maximum matches, 50 by default.", false),
            ]), FindEntities),
        new("get_entity", "Describe one entity: keyvalues, outputs, where it renders, and the class it spawned as with its live state.",
            Schema([TabArgument, ("id", "integer", "Entity id.", true), ("keys", "string", "Case insensitive regex for the keys of the keyvalues to return. Omit for all.", false)]),
            async (arguments, cancellation) => Reply(await (await WaitForWorld(arguments, cancellation).ConfigureAwait(false)).AutomationGetEntity(RequiredInt(arguments, "id"), Pattern(arguments, "keys")).ConfigureAwait(false))),
        new("set_simulation", "Play, pause or stop the world of a map tab, as its toolbar does. Entities only take inputs while playing.",
            Schema([TabArgument, ("state", "string", "playing, paused or stopped.", true)]),
            async (arguments, cancellation) => Reply(await (await WaitForWorld(arguments, cancellation).ConfigureAwait(false)).AutomationSetSimulation((string?)arguments["state"] ?? string.Empty).ConfigureAwait(false))),
        new("fire_input", "Queue an input for one entity of a playing world, with the player as activator. It is delivered while time runs, so step next.",
            Schema([TabArgument, ("id", "integer", "Entity id.", true), ("input", "string", "Input name, such as Trigger.", true), ("parameter", "string", "Input parameter.", false), ("delay", "number", "Seconds before delivery.", false)]),
            async (arguments, cancellation) => Reply(await (await WaitForWorld(arguments, cancellation).ConfigureAwait(false))
                .AutomationFireInput(RequiredInt(arguments, "id"), RequiredString(arguments, "input"), (string?)arguments["parameter"], (float?)arguments["delay"] ?? 0f).ConfigureAwait(false))),
        new("fire_output", "Fire an output of one entity of a playing world, with the player as activator, for what the viewer does not simulate, such as a trigger touch.",
            Schema([TabArgument, ("id", "integer", "Entity id.", true), ("output", "string", "Output name from get_entity, such as OnTrigger.", true), ("value", "string", "Value for connections without their own parameter.", false)]),
            async (arguments, cancellation) => Reply(await (await WaitForWorld(arguments, cancellation).ConfigureAwait(false))
                .AutomationFireOutput(RequiredInt(arguments, "id"), RequiredString(arguments, "output"), (string?)arguments["value"]).ConfigureAwait(false))),
        new("frame", "Move the camera of a 3D tab at once to frame an entity of a map or a box, or the whole scene with neither.",
            Schema([TabArgument, ("entity", "integer", "Entity id.", false), ("min", "array", "One corner of a world box, with 'max'.", false), ("max", "array", "Opposite corner of the box.", false)]), Frame),
        new("set_viewport", "Render a tab at an exact pixel size, capped to its viewport, so screenshots of two builds compare. Pass no size to follow the window again.",
            Schema([TabArgument, ("width", "integer", "Render width in pixels.", false), ("height", "integer", "Render height in pixels.", false)]), SetViewport),
        new("get_particles", "List the particle systems of a 3D tab. 'age' is in seconds, 'particles' counts the live particles of the system and its children, and 'skipped_renderers' are renderer classes that draw nothing.",
            Schema([
                TabArgument,
                ("entity", "integer", "Only systems that this map entity plays.", false),
                ("near", "array", "Only systems within 'radius' of this world point, nearest first.", false),
                ("radius", "number", "Distance from 'near', 512 by default.", false),
                ("limit", "integer", "Maximum systems to return, 20 by default.", false),
                ("tree", "boolean", "Add the tree of child systems, each with its own particle count and the average color, alpha, radius and position of its particles.", false),
            ]), GetParticles),
        new("spawn_particle", "Add a particle system to a 3D tab, loaded from the tab's files. It plays once unless 'loop' is true. To put it on the ground of a map, trace down and pass the hit position.",
            Schema([
                TabArgument,
                ("path", "string", "Particle system, such as particles/explosions_fx/explosion_basic.vpcf.", true),
                ("position", "array", "Position of control point 0.", false),
                ("angles", "array", "Orientation of control point 0.", false),
                ("control_points", "points", ControlPointsDescription, false),
                ("seed", "integer", "Random seed from 0 to 4095, pinned for every replay, so every run plays the same.", false),
                ("loop", "boolean", "Restart when finished.", false),
                ("preview", "boolean", "Use its preview control points and model, as the particle viewer does.", false),
            ]), SpawnParticle),
        new("set_particles", "Change the particle systems in 'nodes', or every system of a 3D tab. A map entity that drives a control point resets it on the next frame.",
            Schema([
                TabArgument,
                ("nodes", "integers", "Particle node ids from spawn_particle or get_particles.", false),
                ("seed", "integer", "Random seed from 0 to 4095, pinned for every replay from the next restart. -1 unpins it.", false),
                ("control_points", "points", ControlPointsDescription, false),
                ("restart", "boolean", "Restart the systems. Defaults to true with 'seed'.", false),
                ("remove", "boolean", "Remove the systems. Only those spawn_particle added can be removed. Without 'nodes', removes all of them.", false),
            ]), SetParticles),
        new("list_controls", "List the sidebar and toolbar controls of a tab, top to bottom, with the 'group' box each sits in. Kinds: checkbox, dropdown, tree (checked item count, or each path with 'items'), slider (0 to 1), number (a tick index with its range) and button. Selects the tab, since only the shown tab builds its sidebar.",
            Schema([TabArgument, ("items", "boolean", "Include the options of dropdowns and the paths of trees.", false)]), ListControls),
        new("set_controls", "Change sidebar or toolbar controls as a user would, all in the next frame. Returns each changed control, and fails if any change matched no control.",
            new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["tab"] = new JsonObject { ["type"] = "integer", ["description"] = "Tab id. Defaults to the active tab." },
                    ["changes"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["description"] = "'name' is the name from list_controls. Give 'group' only when two controls share a name. 'item' is a tree path, such as 'Clip/Player Clip'. 'value' is true or false for a checkbox or tree item, the option text or index for a dropdown, and a number for a slider or number. Omit it to press a button or toggle a checkbox.",
                        ["items"] = new JsonObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JsonObject
                            {
                                ["name"] = new JsonObject { ["type"] = "string" },
                                ["group"] = new JsonObject { ["type"] = "string" },
                                ["item"] = new JsonObject { ["type"] = "string" },
                                ["value"] = new JsonObject(),
                            },
                            ["required"] = new JsonArray("name"),
                        },
                    },
                },
                ["required"] = new JsonArray("changes"),
            }, SetControls),
        new("reload_shaders", "Recompile the shaders of a 3D tab from the source tree. Saving a shader file already reloads them.", Schema([TabArgument]), ReloadShaders),
    ];

    private static readonly (string Name, string Type, string Description, bool Required) TabArgument = ("tab", "integer", "Tab id. Defaults to the active tab.", false);

    private static JsonObject Schema((string Name, string Type, string Description, bool Required)[] arguments)
    {
        var properties = new JsonObject();
        var required = new JsonArray();

        foreach (var (name, type, description, isRequired) in arguments)
        {
            var property = new JsonObject { ["type"] = type, ["description"] = description };

            if (type is "strings" or "integers")
            {
                property["type"] = "array";
                property["items"] = new JsonObject { ["type"] = type == "strings" ? "string" : "integer" };
            }
            else if (type == "points")
            {
                property["type"] = "object";
                property["additionalProperties"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "number" }, ["minItems"] = 3, ["maxItems"] = 3 };
            }
            else if (type == "array")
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
        var (position, angles, width, height) = await view.AutomationCamera(ReadVector(arguments, "position"), ReadVector(arguments, "angles")).ConfigureAwait(false);

        return Reply(new JsonObject
        {
            ["position"] = WriteVector(position),
            ["angles"] = WriteVector(angles),
            ["viewport"] = new JsonArray(width, height),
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
        var include = Pattern(arguments, "include");
        var level = (string?)arguments["level"] ?? "info";

        if (!Enum.TryParse<Log.Category>(level, ignoreCase: true, out var lowest))
        {
            throw new ToolException("'level' is debug, info, warn or error.");
        }

        var lines = new JsonArray();

        for (var i = since; i < ConsoleLines.Count; i++)
        {
            var line = ConsoleLines[i];
            var text = line.Prefix + line.Text;

            if (line.Category >= lowest && include?.IsMatch(text) != false)
            {
                lines.Add((JsonNode)text);
            }
        }

        return Reply(new JsonObject { ["lines"] = lines, ["next"] = ConsoleLines.Count });
    }

    private JsonObject GetInfo(JsonObject arguments)
    {
        var tab = FindTab(arguments);
        var info = DescribeTab(tab);

        if (tab.File is { } file)
        {
            info["sub_tabs"] = new JsonArray([.. file.SubTabNames.Select(static name => (JsonNode)name)]);
            info["selected_sub_tab"] = file.SelectedSubTabName;
        }

        return Reply(info);
    }

    private JsonObject SelectSubTab(JsonObject arguments)
    {
        var tab = FindTab(arguments);
        var file = tab.File ?? throw new ToolException(string.Create(CultureInfo.InvariantCulture, $"Tab {IdOf(tab)} has no inner tabs."));

        if ((string?)arguments["name"] is { } name && !file.SelectSubTab(name))
        {
            throw new ToolException($"No inner tab '{name}', the tabs are {string.Join(", ", file.SubTabNames)}.");
        }

        return Reply(new JsonObject
        {
            ["tabs"] = new JsonArray([.. file.SubTabNames.Select(static name => (JsonNode)name)]),
            ["selected"] = file.SelectedSubTabName,
        });
    }

    private async Task<JsonObject> ReloadTab(JsonObject arguments, CancellationToken cancellation)
    {
        var (replaced, path) = await OnUi(() =>
        {
            var tab = FindTab(arguments);
            var link = tab.File is { } file && tab.Owner is { } owner ? VpkLink.Create([owner.Path, file.Path]) : TabPath(tab);

            if (link.Length == 0)
            {
                throw new ToolException(string.Create(CultureInfo.InvariantCulture, $"Tab {IdOf(tab)} has no file to reopen."));
            }

            var id = IdOf(tab);
            RequestCloseTab(Tabs.IndexOf(tab));
            return (id, link);
        }).ConfigureAwait(false);

        var reply = await OpenFile(new JsonObject { ["path"] = path }, cancellation).ConfigureAwait(false);
        var reopened = JsonNode.Parse((string)reply["content"]![0]!["text"]!)!.AsObject();
        reopened["replaced"] = replaced;
        return Reply(reopened);
    }

    private async Task<JsonObject> ListPackage(JsonObject arguments, CancellationToken cancellation)
    {
        var folder = ((string?)arguments["folder"] ?? string.Empty).Replace('\\', '/').Trim('/');
        var pattern = (string?)arguments["pattern"];
        var offset = Math.Max(0, (int?)arguments["offset"] ?? 0);
        var limit = Math.Max(1, (int?)arguments["limit"] ?? 100);

        if ((string?)arguments["package"] is { } packagePath)
        {
            return await Task.Run(() =>
            {
                using var onDisk = new Package();
                onDisk.Read(packagePath);
                return ListEntries(onDisk, Path.GetFullPath(packagePath), folder, pattern, offset, limit);
            }, cancellation).ConfigureAwait(false);
        }

        // On the UI thread, where the tab cannot close and dispose its package meanwhile
        return await OnUi(() =>
        {
            var tab = FindTab(arguments);
            var tree = tab.Package ?? tab.Owner;

            if (tree?.Package is not { } package)
            {
                throw new ToolException(string.Create(CultureInfo.InvariantCulture, $"Tab {IdOf(tab)} is not a package or a file in one. Pass 'package' to read a .vpk on disk."));
            }

            return ListEntries(package, tree.Path, folder, pattern, offset, limit);
        }).ConfigureAwait(false);
    }

    private static JsonObject ListEntries(Package package, string packagePath, string folder, string? pattern, int offset, int limit)
    {
        var matchesPath = pattern?.Contains('/', StringComparison.Ordinal) == true;
        var matches = new List<PackageEntry>();

        foreach (var (_, entries) in package.Entries ?? [])
        {
            foreach (var entry in entries)
            {
                var path = entry.GetFullPath();

                if (folder.Length > 0 && !path.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (pattern != null && !FileSystemName.MatchesSimpleExpression(pattern, matchesPath ? path : entry.GetFileName()))
                {
                    continue;
                }

                matches.Add(entry);
            }
        }

        matches.Sort(static (a, b) => string.Compare(a.GetFullPath(), b.GetFullPath(), StringComparison.OrdinalIgnoreCase));

        var files = new JsonArray();

        foreach (var entry in matches.Skip(offset).Take(limit))
        {
            files.Add((JsonNode)new JsonObject { ["path"] = entry.GetFullPath(), ["size"] = entry.TotalLength });
        }

        var reply = new JsonObject
        {
            ["package"] = VpkLink.Create([packagePath]),
            ["total"] = matches.Count,
            ["files"] = files,
        };

        if (offset + limit < matches.Count)
        {
            reply["next_offset"] = offset + limit;
        }

        return Reply(reply);
    }

    private static JsonObject CompareScreenshots(JsonObject arguments)
    {
        var pathA = (string?)arguments["a"] ?? throw new ToolException("compare_screenshots needs 'a'.");
        var pathB = (string?)arguments["b"] ?? throw new ToolException("compare_screenshots needs 'b'.");
        var threshold = (int?)arguments["threshold"] ?? 0;

        using var a = SKBitmap.Decode(pathA) ?? throw new ToolException($"Could not read '{pathA}'.");
        using var b = SKBitmap.Decode(pathB) ?? throw new ToolException($"Could not read '{pathB}'.");

        if (a.Width != b.Width || a.Height != b.Height)
        {
            throw new ToolException(string.Create(CultureInfo.InvariantCulture, $"The images differ in size: {a.Width}x{a.Height} and {b.Width}x{b.Height}."));
        }

        var different = 0;
        var largest = 0;

        for (var y = 0; y < a.Height; y++)
        {
            for (var x = 0; x < a.Width; x++)
            {
                var pixelA = a.GetPixel(x, y);
                var pixelB = b.GetPixel(x, y);
                var difference = Math.Max(Math.Max(Math.Abs(pixelA.Red - pixelB.Red), Math.Abs(pixelA.Green - pixelB.Green)), Math.Max(Math.Abs(pixelA.Blue - pixelB.Blue), Math.Abs(pixelA.Alpha - pixelB.Alpha)));
                largest = Math.Max(largest, difference);

                if (difference > threshold)
                {
                    different++;
                }
            }
        }

        return Reply(new JsonObject
        {
            ["width"] = a.Width,
            ["height"] = a.Height,
            ["different_pixels"] = different,
            ["largest_difference"] = largest,
        });
    }

    private async Task<JsonObject> ReloadShaders(JsonObject arguments, CancellationToken cancellation)
    {
        var view = await WaitForScene(arguments, cancellation).ConfigureAwait(false);
        var start = Stopwatch.GetTimestamp();
        var error = await view.AutomationReloadShaders().ConfigureAwait(false);

        if (error != null)
        {
            throw new ToolException("Failed to reload shaders: " + error);
        }

        return Reply(new JsonObject { ["milliseconds"] = Math.Round(Stopwatch.GetElapsedTime(start).TotalMilliseconds) });
    }

    private static JsonObject Pause(JsonObject arguments)
    {
        var paused = (bool?)arguments["paused"] ?? true;
        AutomationClock.SetPaused(paused);
        return Reply(new JsonObject { ["paused"] = paused });
    }

    private async Task<JsonObject> Step(JsonObject arguments, CancellationToken cancellation)
    {
        var seconds = (float?)arguments["seconds"] ?? throw new ToolException("step needs 'seconds'.");
        var timestep = (float?)arguments["timestep"] ?? 1f / 64f;

        if (seconds is <= 0f or > 600f || timestep is < 0.002f or > 0.125f)
        {
            throw new ToolException("'seconds' must be in (0, 600] and 'timestep' in [0.002, 0.125].");
        }

        var view = await WaitForScene(arguments, cancellation).ConfigureAwait(false);
        AutomationClock.Step(seconds, timestep);

        try
        {
            await view.AutomationRunStep(cancellation).ConfigureAwait(false);
        }
        catch
        {
            // Stay paused where the step got to
            AutomationClock.SetPaused(true);
            throw;
        }

        return Reply(new JsonObject { ["time"] = Math.Round(await view.AutomationUptime().ConfigureAwait(false), 4) });
    }

    private async Task<JsonObject> Frame(JsonObject arguments, CancellationToken cancellation)
    {
        var min = ReadVector(arguments, "min");
        var max = ReadVector(arguments, "max");

        if ((min == null) != (max == null))
        {
            throw new ToolException("Pass both 'min' and 'max'.");
        }

        if ((int?)arguments["entity"] is { } id)
        {
            if (min != null)
            {
                throw new ToolException("Pass 'entity' or a box, not both.");
            }

            return Reply(await (await WaitForWorld(arguments, cancellation).ConfigureAwait(false)).AutomationFrameEntity(id).ConfigureAwait(false));
        }

        AABB? box = null;

        if (min is { } low && max is { } high)
        {
            box = new AABB(Vector3.Min(low, high), Vector3.Max(low, high));
        }

        var view = await WaitForScene(arguments, cancellation).ConfigureAwait(false);
        return Reply(await view.AutomationFrame(box).ConfigureAwait(false));
    }

    private async Task<JsonObject> SetViewport(JsonObject arguments, CancellationToken cancellation)
    {
        var width = (int?)arguments["width"];
        var height = (int?)arguments["height"];

        if ((width == null) != (height == null) || width < 1 || height < 1)
        {
            throw new ToolException("Pass a positive 'width' and 'height', or neither to follow the window.");
        }

        var view = await OnUi(() => ViewerOf(FindTab(arguments)) as RenderView).ConfigureAwait(false) ?? throw new ToolException("The tab renders no view.");
        view.AutomationSetViewport(width ?? 0, height ?? 0);

        // The new size applies at the next layout, and the frame after it renders at that size
        await view.AutomationNextFrame().WaitAsync(FrameTimeout, cancellation).ConfigureAwait(false);
        await view.AutomationNextFrame().WaitAsync(FrameTimeout, cancellation).ConfigureAwait(false);

        var (renderWidth, renderHeight) = view.AutomationViewport;
        return Reply(new JsonObject { ["width"] = renderWidth, ["height"] = renderHeight });
    }

    private const string ControlPointsDescription = "Control point positions by index, 0 to 63, such as {\"1\": [0, 0, 100]}. Orientations stay.";

    private async Task<JsonObject> GetParticles(JsonObject arguments, CancellationToken cancellation)
    {
        var query = new SceneView.ParticleQuery(
            (int?)arguments["entity"],
            ReadVector(arguments, "near"),
            (float?)arguments["radius"] ?? 512f,
            Math.Max(1, (int?)arguments["limit"] ?? 20),
            (bool?)arguments["tree"] ?? false);

        var view = await WaitForScene(arguments, cancellation).ConfigureAwait(false);
        return Reply(await view.AutomationGetParticles(query).ConfigureAwait(false));
    }

    private async Task<JsonObject> SpawnParticle(JsonObject arguments, CancellationToken cancellation)
    {
        var path = RequiredString(arguments, "path");
        var seed = ReadSeed(arguments, allowUnpin: false);
        var view = await WaitForScene(arguments, cancellation).ConfigureAwait(false);

        return Reply(await view.AutomationSpawnParticle(
            path,
            ReadVector(arguments, "position") ?? Vector3.Zero,
            ReadVector(arguments, "angles") ?? Vector3.Zero,
            ReadControlPoints(arguments),
            seed,
            (bool?)arguments["loop"] ?? false,
            (bool?)arguments["preview"] ?? false).WaitAsync(LoadTimeout, cancellation).ConfigureAwait(false));
    }

    private async Task<JsonObject> SetParticles(JsonObject arguments, CancellationToken cancellation)
    {
        int[]? nodes = null;

        if (arguments["nodes"] is JsonArray ids)
        {
            nodes = [.. ids.Select(static id => (int)id!)];
        }

        var seed = ReadSeed(arguments, allowUnpin: true);
        var view = await WaitForScene(arguments, cancellation).ConfigureAwait(false);

        return Reply(await view.AutomationSetParticles(nodes, seed, ReadControlPoints(arguments), (bool?)arguments["restart"], (bool?)arguments["remove"] ?? false).ConfigureAwait(false));
    }

    private static int? ReadSeed(JsonObject arguments, bool allowUnpin)
    {
        var seed = (int?)arguments["seed"];
        var lowest = allowUnpin ? -1 : 0;

        if (seed < lowest || seed > 4095)
        {
            throw new ToolException(string.Create(CultureInfo.InvariantCulture, $"'seed' must be in the range {lowest} to 4095."));
        }

        return seed;
    }

    private static Dictionary<int, Vector3>? ReadControlPoints(JsonObject arguments)
    {
        if (arguments["control_points"] is not JsonObject points)
        {
            return null;
        }

        var controlPoints = new Dictionary<int, Vector3>();

        foreach (var (key, _) in points)
        {
            if (!int.TryParse(key, CultureInfo.InvariantCulture, out var index))
            {
                throw new ToolException($"Control point '{key}' is not an index.");
            }

            controlPoints[index] = ReadVector(points, key)!.Value;
        }

        return controlPoints;
    }

    private async Task<JsonObject> Pick(JsonObject arguments, CancellationToken cancellation)
    {
        var view = await WaitForScene(arguments, cancellation).ConfigureAwait(false);
        try
        {
            return Reply(await view.AutomationPick((int?)arguments["x"], (int?)arguments["y"]).WaitAsync(FrameTimeout, cancellation).ConfigureAwait(false));
        }
        catch (TimeoutException)
        {
            throw new ToolException("The tab drew no frame to pick in time.");
        }
    }

    private async Task<JsonObject> Trace(JsonObject arguments, CancellationToken cancellation)
    {
        var direction = ReadVector(arguments, "direction");
        var to = ReadVector(arguments, "to");
        var hull = ReadVector(arguments, "hull");

        if (to != null && direction != null)
        {
            throw new ToolException("Pass 'direction' or 'to', not both.");
        }

        if (direction == Vector3.Zero)
        {
            throw new ToolException("'direction' must not be zero.");
        }

        if (hull is { } extents && Vector3.Min(extents, Vector3.Zero) != Vector3.Zero)
        {
            throw new ToolException("'hull' half extents must not be negative.");
        }

        var view = await WaitForScene(arguments, cancellation).ConfigureAwait(false);
        var maxDistance = (float?)arguments["max_distance"] ?? 65536f;
        var triggers = (bool?)arguments["triggers"] ?? false;
        return Reply(await view.AutomationTrace(ReadVector(arguments, "from"), direction, to, maxDistance, hull, triggers).ConfigureAwait(false));
    }

    private async Task<JsonObject> FindEntities(JsonObject arguments, CancellationToken cancellation)
    {
        string[]? fields = null;

        if (arguments["fields"] is JsonArray names)
        {
            fields = [.. names.Select(static name => (string)name!)];
        }

        var filter = new WorldView.EntityFilter(
            Pattern(arguments, "classname"),
            Pattern(arguments, "targetname"),
            (string?)arguments["key"],
            Pattern(arguments, "value"),
            (bool?)arguments["trigger"],
            (bool?)arguments["sky"],
            ReadVector(arguments, "near"),
            (float?)arguments["radius"] ?? 512f,
            fields,
            Math.Max(0, (int?)arguments["offset"] ?? 0),
            Math.Max(1, (int?)arguments["limit"] ?? 50));

        var view = await WaitForWorld(arguments, cancellation).ConfigureAwait(false);
        return Reply(await view.AutomationFindEntities(filter).ConfigureAwait(false));
    }

    private async Task<WorldView> WaitForWorld(JsonObject arguments, CancellationToken cancellation)
        => await WaitForScene(arguments, cancellation).ConfigureAwait(false) as WorldView ?? throw new ToolException("The tab is not a map.");

    private static Regex? Pattern(JsonObject arguments, string name)
    {
        if ((string?)arguments[name] is not { } pattern)
        {
            return null;
        }

        try
        {
            return new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        }
        catch (RegexParseException e)
        {
            // Messages are resource keys in this build, so name the position instead
            throw new ToolException(string.Create(CultureInfo.InvariantCulture, $"'{name}' is not a valid regex: {e.Error} at offset {e.Offset}."));
        }
    }

    private static int RequiredInt(JsonObject arguments, string name) => (int?)arguments[name] ?? throw new ToolException($"'{name}' is required.");

    private static string RequiredString(JsonObject arguments, string name) => (string?)arguments[name] ?? throw new ToolException($"'{name}' is required.");

    private void RunAfterFrameActions()
    {
        if (AfterFrameActions.Count == 0)
        {
            return;
        }

        var actions = AfterFrameActions.ToArray();
        AfterFrameActions.Clear();

        foreach (var action in actions)
        {
            action();
        }
    }

    /// <summary>Shows the tab, runs <paramref name="before"/>, and after the next frame built it returns what <paramref name="after"/> reads.</summary>
    private async Task<T> AroundNextFrame<T>(JsonObject arguments, Action before, Func<T> after, CancellationToken cancellation)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);

        await OnUi(() =>
        {
            SelectedTab = Tabs.IndexOf(FindTab(arguments));
            before();

            // Queued actions run at the end of a frame, so the next frame builds the sidebar, and the one after collects it
            AfterFrameActions.Add(() =>
            {
                AfterFrameActions.Add(() => done.SetResult(after()));
                Wake();
            });

            return true;
        }).ConfigureAwait(false);

        Wake();
        return await done.Task.WaitAsync(FrameTimeout, cancellation).ConfigureAwait(false);
    }

    private async Task<JsonObject> ListControls(JsonObject arguments, CancellationToken cancellation)
    {
        var items = (bool?)arguments["items"] ?? false;
        var controls = await AroundNextFrame(arguments, () => ControlProbe.BeginListing(items), ControlProbe.EndListing, cancellation).ConfigureAwait(false);
        return Reply(new JsonObject { ["controls"] = new JsonArray([.. controls]) });
    }

    private async Task<JsonObject> SetControls(JsonObject arguments, CancellationToken cancellation)
    {
        if (arguments["changes"] is not JsonArray { Count: > 0 } requested)
        {
            throw new ToolException("'changes' must list at least one change.");
        }

        var changes = new List<ControlProbe.Change>();

        foreach (var node in requested)
        {
            if (node is not JsonObject change || (string?)change["name"] is not { } name)
            {
                throw new ToolException("Each change needs a 'name'.");
            }

            changes.Add(new ControlProbe.Change((string?)change["group"], name, (string?)change["item"], change["value"]?.DeepClone()));
        }

        var applied = await AroundNextFrame(arguments, () => ControlProbe.Queue(changes), ControlProbe.TakeChanges, cancellation).ConfigureAwait(false);
        var results = new JsonArray();
        var failures = new List<string>();

        foreach (var change in applied)
        {
            if (change.Error != null)
            {
                failures.Add(change.Error);
            }
            else if (!change.Applied)
            {
                failures.Add($"No enabled control '{change.Name}' was built; list_controls lists them.");
            }
            else
            {
                results.Add((JsonNode)change.Result!);
            }
        }

        // All changes apply in the same frame, so the others did apply
        if (failures.Count > 0)
        {
            throw new ToolException(string.Create(CultureInfo.InvariantCulture, $"{string.Join(" ", failures)} The other {results.Count} changes applied."));
        }

        return Reply(new JsonObject { ["changed"] = results });
    }

    private JsonObject Quit()
    {
        ExitRequested = true;
        return Reply(new JsonObject { ["closing"] = true });
    }
}
#endif
