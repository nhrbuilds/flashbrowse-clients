using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Flashbrowse.Fixtures;

/// <summary>The MCP server half of the fake: newline-delimited JSON-RPC over standard streams.</summary>
internal sealed class FakeMcpServer
{
    /// <summary>The revision the server negotiates unless a case asks for another.</summary>
    private const string DefaultProtocol = "2025-06-18";

    private readonly Stream _input = Console.OpenStandardInput();

    private readonly Stream _output = Console.OpenStandardOutput();

    private readonly object _writeGate = new();

    private readonly List<JsonObject> _tools = LoadTools();

    /// <summary>Serves requests until standard input closes.</summary>
    /// <returns>The exit code.</returns>
    internal int Run()
    {
        foreach (string line in Lines())
        {
            JsonNode? message;
            try
            {
                message = JsonNode.Parse(line);
            }
            catch (JsonException)
            {
                continue;
            }
            if (message is not JsonObject request)
            {
                continue;
            }
            JsonNode? id = request["id"];
            string method = request["method"]?.GetValue<string>() ?? string.Empty;
            if (id is null)
            {
                Record(method);
                continue;
            }
            JsonObject? parameters = request["params"] as JsonObject;
            try
            {
                switch (method)
                {
                    case "initialize":
                        Respond(id, InitializeResult());
                        break;
                    case "tools/list":
                        Respond(id, ToolsPage(parameters));
                        break;
                    case "tools/call":
                        JsonObject? result = CallTool(id, parameters);
                        if (result is not null)
                        {
                            Respond(id, result);
                        }
                        break;
                    default:
                        Error(id, -32601, $"method not found: {method}");
                        break;
                }
            }
            catch (InvalidOperationException error)
            {
                Error(id, -32603, error.Message);
            }
        }
        return 0;
    }

    /// <summary>Returns the initialize result, which names the revision this server negotiates.</summary>
    /// <returns>The result object.</returns>
    private static JsonObject InitializeResult() => new()
    {
        ["protocolVersion"] = Environment.GetEnvironmentVariable("FLASHBROWSE_FAKE_MCP_PROTOCOL") ?? DefaultProtocol,
        ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
        ["serverInfo"] = new JsonObject
        {
            ["name"] = "fake-flashbrowse",
            ["version"] = "9.9.9",
        },
    };

    /// <summary>Returns one page of the tool surface.</summary>
    /// <param name="parameters">The request's parameters.</param>
    /// <returns>The page.</returns>
    private JsonObject ToolsPage(JsonObject? parameters)
    {
        string? cursor = parameters?["cursor"]?.GetValue<string>();
        bool paged = Environment.GetEnvironmentVariable("FLASHBROWSE_FAKE_MCP_PAGE_TOOLS") == "1";
        if (!paged)
        {
            return new JsonObject { ["tools"] = new JsonArray(_tools.Select(Clone).ToArray()) };
        }
        JsonArray page;
        JsonObject result;
        if (string.IsNullOrEmpty(cursor))
        {
            page = new JsonArray(_tools.Take(3).Select(Clone).ToArray());
            result = new JsonObject { ["tools"] = page, ["nextCursor"] = "page-2" };
        }
        else
        {
            page = new JsonArray(_tools.Skip(3).Select(Clone).ToArray());
            result = new JsonObject { ["tools"] = page };
        }
        return result;
    }

    /// <summary>Answers one tool call, or sends an error itself.</summary>
    /// <param name="id">The request id.</param>
    /// <param name="parameters">The request's parameters.</param>
    /// <returns>The result object, or <see langword="null"/> when an error was sent instead.</returns>
    private JsonObject? CallTool(JsonNode id, JsonObject? parameters)
    {
        string name = parameters?["name"]?.GetValue<string>() ?? string.Empty;
        JsonObject arguments = parameters?["arguments"] as JsonObject ?? new JsonObject();
        if (Environment.GetEnvironmentVariable("FLASHBROWSE_FAKE_MCP_ECHO_ALL") == "1")
        {
            return TextResult(arguments.ToJsonString(), isError: false);
        }
        switch (name)
        {
            case "echo":
                return TextResult(arguments.ToJsonString(), isError: false);
            case "isfailure":
                return TextResult("deliberate tool failure", isError: true);
            case "fail":
                Error(
                    id,
                    -32602,
                    "invalid params: the fail tool is deliberate",
                    new JsonObject { ["tool"] = "fail", ["reason"] = "deliberate" });
                return null;
            case "slow":
                int seconds = arguments["seconds"]?.GetValue<int>() ?? 5;
                Thread.Sleep(TimeSpan.FromSeconds(seconds));
                return TextResult("slow", isError: false);
            case "big":
                int bytes = arguments["bytes"]?.GetValue<int>() ?? 65536;
                return TextResult(new string('x', bytes), isError: false);
            default:
                Error(id, -32602, $"unknown tool: {name}");
                return null;
        }
    }

    /// <summary>
    /// Returns the tools the fake serves: the committed surface when a case
    /// names it, so the client can be held to the real 25 tools offline, and
    /// six small tools otherwise.
    /// </summary>
    /// <returns>The tool definitions.</returns>
    private static List<JsonObject> LoadTools()
    {
        string? path = Environment.GetEnvironmentVariable("FLASHBROWSE_FAKE_MCP_SURFACE");
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            return BuildTools();
        }
        JsonObject surface = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        return surface["tools"]!.AsArray()
            .Select(tool => tool!.AsObject().DeepClone().AsObject())
            .ToList();
    }

    /// <summary>Builds the six tools a case sees when it does not name a surface.</summary>
    /// <returns>The tool definitions.</returns>
    private static List<JsonObject> BuildTools()
    {
        List<JsonObject> tools = new();
        foreach (string name in new[] { "echo", "isfailure", "fail", "slow", "big" })
        {
            tools.Add(new JsonObject
            {
                ["name"] = name,
                ["description"] = $"the {name} tool",
                ["inputSchema"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject { ["text"] = new JsonObject { ["type"] = "string" } },
                },
            });
        }
        tools.Add(new JsonObject
        {
            ["name"] = "noargs",
            ["description"] = "a tool that takes nothing",
            ["inputSchema"] = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() },
        });
        return tools;
    }

    /// <summary>Wraps a text payload in a tool result.</summary>
    /// <param name="text">The text.</param>
    /// <param name="isError">Whether the result reports a tool-level failure.</param>
    /// <returns>The result object.</returns>
    private static JsonObject TextResult(string text, bool isError) => new()
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
        ["isError"] = isError,
    };

    /// <summary>Reads standard input line by line.</summary>
    /// <returns>The lines, without their newlines.</returns>
    private IEnumerable<string> Lines()
    {
        List<byte> line = new();
        byte[] buffer = new byte[16 << 10];
        while (true)
        {
            int read = _input.Read(buffer, 0, buffer.Length);
            if (read == 0)
            {
                if (line.Count > 0)
                {
                    yield return Encoding.UTF8.GetString(line.ToArray());
                }
                yield break;
            }
            for (int index = 0; index < read; index++)
            {
                if (buffer[index] == (byte)'\n')
                {
                    yield return Encoding.UTF8.GetString(line.ToArray());
                    line.Clear();
                    continue;
                }
                line.Add(buffer[index]);
            }
        }
    }

    /// <summary>Records a notification's method where a case can read it.</summary>
    /// <param name="method">The notification's method.</param>
    private static void Record(string method)
    {
        string? path = Environment.GetEnvironmentVariable("FLASHBROWSE_FAKE_MCP_LOG");
        if (path is null)
        {
            return;
        }
        File.AppendAllText(
            path,
            new JsonObject { ["method"] = method, ["pid"] = Environment.ProcessId }.ToJsonString() + "\n");
    }

    /// <summary>Writes one response.</summary>
    /// <param name="id">The request id.</param>
    /// <param name="result">The result.</param>
    private void Respond(JsonNode id, JsonObject result)
    {
        Write(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), ["result"] = result });
    }

    /// <summary>Writes one error response.</summary>
    /// <param name="id">The request id.</param>
    /// <param name="code">The JSON-RPC error code.</param>
    /// <param name="message">The error's message.</param>
    /// <param name="data">The error's data, when a case sends some.</param>
    private void Error(JsonNode id, int code, string message, JsonObject? data = null)
    {
        JsonObject error = new() { ["code"] = code, ["message"] = message };
        if (data is not null)
        {
            error["data"] = data;
        }
        Write(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), ["error"] = error });
    }

    /// <summary>Writes one message as a line, and flushes it.</summary>
    /// <param name="message">The message.</param>
    private void Write(JsonObject message)
    {
        byte[] payload = Encoding.UTF8.GetBytes(message.ToJsonString() + "\n");
        lock (_writeGate)
        {
            _output.Write(payload, 0, payload.Length);
            _output.Flush();
        }
    }

    /// <summary>Copies a tool definition, so a request cannot mutate the fake's own copy.</summary>
    /// <param name="tool">The tool to copy.</param>
    /// <returns>A copy.</returns>
    private static JsonNode Clone(JsonObject tool) => tool.DeepClone();
}
