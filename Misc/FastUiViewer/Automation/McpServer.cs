#if DEBUG
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FastUi.Automation;

internal static class AutomationTask
{
    /// <summary>Wraps <paramref name="work"/> so running it completes <paramref name="done"/> with its result or failure.</summary>
    public static Action Completing<T>(TaskCompletionSource<T> done, Func<T> work) => () =>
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
    };
}

/// <summary>A tool: snake_case name, description, JSON schema of the arguments, and handler.</summary>
internal sealed record McpTool(string Name, string Description, JsonObject Schema, Func<JsonObject, CancellationToken, Task<JsonObject>> Call);

/// <summary>A failure worded for the caller.</summary>
#pragma warning disable CA1032 // Implement standard exception constructors
internal sealed class ToolException(string message) : Exception(message);
#pragma warning restore CA1032

/// <summary>
/// Source 2 Viewer's opt-in automation endpoint, enabled with <c>--mcp</c> in Debug builds: one loopback HTTP endpoint
/// that speaks the MCP revision in <see cref="ProtocolVersion"/> over JSON-RPC 2.0, with no handshake and no state
/// between calls.
/// </summary>
/// <remarks>There is no sandbox: the tools open any file the user can open. It listens only when asked to.</remarks>
internal sealed class McpServer : IDisposable
{
    public const int DefaultPort = 13338;

    private const string ProtocolVersion = "2026-07-28";
    private const string Meta = "io.modelcontextprotocol/";

    // ERROR_OPERATION_ABORTED, an answer cut off by the process exiting
    private const int OperationAborted = 995;

    private const string Instructions = """
        Drives the FastUiViewer window, a port of Source 2 Viewer.
        A successful call replies with JSON. A failed call replies with plain text and isError.
        Positions are [x, y, z] in world units. Angles are [pitch, yaw, roll] in degrees, with pitch positive downwards.
        'tab' defaults to the active tab, which the user can switch, so pass the id from open_file or get_status.
        """;

    private readonly HttpListener Listener = new();
    private readonly Dictionary<string, McpTool> Tools;
    private readonly CancellationTokenSource Shutdown = new();

    // The viewer state the tools drive is shared, so calls run one at a time
    private readonly SemaphoreSlim CallLock = new(1, 1);

    public McpServer(int port, IEnumerable<McpTool> tools)
    {
        Tools = tools.ToDictionary(static tool => tool.Name, StringComparer.Ordinal);
        Listener.Prefixes.Add(string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{port}/"));
        Listener.Start();

        _ = Task.Run(AcceptLoop);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Automation server listening on http://127.0.0.1:{port}/mcp"));
    }

    public void Dispose()
    {
        Shutdown.Cancel();
        Listener.Close();
        Shutdown.Dispose();
        CallLock.Dispose();
    }

    private async Task AcceptLoop()
    {
        while (Listener.IsListening)
        {
            HttpListenerContext context;

            try
            {
                context = await Listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException)
            {
                return;
            }

            _ = Task.Run(() => Respond(context));
        }
    }

    private async Task Respond(HttpListenerContext context)
    {
        var response = context.Response;

        try
        {
            var (status, body) = await Handle(context.Request).ConfigureAwait(false);
            response.StatusCode = status;

            if (status == 405)
            {
                response.AddHeader("Allow", "POST");
            }

            if (body != null)
            {
                response.ContentType = "application/json";
                await using var writer = new Utf8JsonWriter(response.OutputStream);
                body.WriteTo(writer);
            }

            response.Close();
        }
        catch (HttpListenerException e) when (e.ErrorCode == OperationAborted)
        {
            // The viewer exited while answering, as quit makes it
        }
#pragma warning disable CA1031 // A failure answering one request must not take the server down
        catch (Exception e)
#pragma warning restore CA1031
        {
            Console.WriteLine("Automation request failed: " + e);
            response.Abort();
        }
    }

    private async Task<(int Status, JsonNode? Body)> Handle(HttpListenerRequest request)
    {
        if (request.Url?.AbsolutePath != "/mcp")
        {
            return (404, Error(null, -32601, "The only endpoint is POST /mcp."));
        }

        if (request.HttpMethod != "POST")
        {
            return (405, null);
        }

        if (!IsLoopback(request))
        {
            return (403, Error(null, -32600, "The server accepts only loopback hosts and origins."));
        }

        JsonObject? rpc;

        try
        {
            rpc = await JsonNode.ParseAsync(request.InputStream).ConfigureAwait(false) as JsonObject;
        }
        catch (JsonException)
        {
            return (400, Error(null, -32700, "Parse error"));
        }

        if (rpc == null || (string?)rpc["method"] is not { } method)
        {
            return (400, Error(null, -32600, "Expected a single JSON-RPC request object."));
        }

        var id = rpc["id"]?.DeepClone();
        var parameters = rpc["params"] as JsonObject;

        // Without an id the message is a notification, which needs no answer
        if (id == null)
        {
            return (202, null);
        }

        var version = (string?)parameters?["_meta"]?[Meta + "protocolVersion"] ?? request.Headers["MCP-Protocol-Version"] ?? ProtocolVersion;

        if (version != ProtocolVersion)
        {
            var versions = new JsonObject
            {
                ["supported"] = new JsonArray(ProtocolVersion),
                ["requested"] = version,
            };

            return (400, Error(id, -32022, $"Unsupported protocol version. This server speaks only MCP {ProtocolVersion}.", versions));
        }

        var toolName = method == "tools/call" ? (string?)parameters?["name"] : null;

        return method switch
        {
            "server/discover" => (200, Result(id, new JsonObject
            {
                ["supportedVersions"] = new JsonArray(ProtocolVersion),
                ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                ["instructions"] = Instructions,
            })),
            "tools/list" => (200, Result(id, ListTools())),
            "tools/call" when toolName == null => (400, Error(id, -32602, "tools/call needs 'name'.")),
            "tools/call" when !Tools.ContainsKey(toolName) => (400, Error(id, -32602, $"Unknown tool '{toolName}'. The tools are {string.Join(", ", Tools.Keys)}.")),
            "tools/call" when parameters?["arguments"] is not (null or JsonObject) => (400, Error(id, -32602, "'arguments' must be an object.")),
            "tools/call" => (200, Result(id, await Call(Tools[toolName], parameters?["arguments"] as JsonObject ?? []).ConfigureAwait(false))),
            _ => (404, Error(id, -32601, $"Method not found: {method}")),
        };
    }

    private JsonObject ListTools()
    {
        var tools = new JsonArray();

        foreach (var tool in Tools.Values)
        {
            tools.Add((JsonNode)new JsonObject
            {
                ["name"] = tool.Name,
                ["description"] = tool.Description,
                ["inputSchema"] = tool.Schema.DeepClone(),
            });
        }

        return new JsonObject { ["tools"] = tools };
    }

    private async Task<JsonObject> Call(McpTool tool, JsonObject arguments)
    {
        await CallLock.WaitAsync(Shutdown.Token).ConfigureAwait(false);

        try
        {
            return await tool.Call(arguments, Shutdown.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is ToolException or InvalidOperationException or FormatException or IOException or TimeoutException)
        {
            return new JsonObject
            {
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = e.Message }),
                ["isError"] = true,
            };
        }
        finally
        {
            CallLock.Release();
        }
    }

    /// <summary>Rejects non-loopback hosts and origins, so a browser page cannot drive the viewer through DNS rebinding.</summary>
    private static bool IsLoopback(HttpListenerRequest request)
    {
        if (request.Url?.IsLoopback != true)
        {
            return false;
        }

        var origin = request.Headers["Origin"];
        return origin == null || (Uri.TryCreate(origin, UriKind.Absolute, out var uri) && uri.IsLoopback);
    }

    private static JsonObject Result(JsonNode id, JsonObject result)
    {
        result["resultType"] = "complete";
        result["_meta"] = new JsonObject
        {
            [Meta + "serverInfo"] = new JsonObject
            {
                ["name"] = "fastuiviewer",
                ["version"] = AboutView.Version,
            },
        };

        return new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["result"] = result,
        };
    }

    private static JsonObject Error(JsonNode? id, int code, string message, JsonNode? data = null)
    {
        var error = new JsonObject
        {
            ["code"] = code,
            ["message"] = message,
        };

        if (data != null)
        {
            error["data"] = data;
        }

        return new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["error"] = error,
        };
    }
}
#endif
