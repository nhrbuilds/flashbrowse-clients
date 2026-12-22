using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using NUnit.Framework;

namespace Flashbrowse.Tests;

/// <summary>
/// Every tool of <c>spec/tool-surface.json</c>, served by the fake MCP server.
/// </summary>
/// <remarks>
/// The committed surface is the contract a client types its tools from, so the
/// fake serves it verbatim: one case per tool requires the client to report the
/// tool's name, description, and schema unchanged, and a second case per tool
/// requires the arguments a caller passes to arrive as the JSON the caller
/// wrote.
/// </remarks>
[TestFixture]
public sealed class ToolSurfaceTests
{
    /// <summary>Returns one case per tool of the committed surface.</summary>
    /// <returns>The cases.</returns>
    internal static IEnumerable<TestCaseData> Tools()
    {
        foreach (JsonObject tool in Surface())
        {
            yield return new TestCaseData(tool["name"]!.GetValue<string>())
                .SetName($"Tool {tool["name"]!.GetValue<string>()}");
        }
    }

    /// <summary>The tool matrix enumerates cases, or says it could not.</summary>
    /// <remarks>
    /// Like the flag matrix, this one is generated from the spec: a checkout
    /// without <c>spec/tool-surface.json</c> used to run zero cases and pass.
    /// </remarks>
    [Test]
    public void TheToolMatrixIsNotEmpty()
    {
        List<JsonObject> tools = Surface().ToList();

        Assert.That(tools, Is.Not.Empty, "spec/tool-surface.json gave the tool matrix no cases at all");
        Assert.That(tools, Has.Count.EqualTo(25), "the published tool surface changed size");
    }

    /// <summary>The client reports the tool exactly as the spec publishes it.</summary>
    /// <param name="name">The tool's name.</param>
    [TestCaseSource(nameof(Tools))]
    public async Task TheClientReportsTheToolAsSpecified(string name)
    {
        JsonObject expected = Surface().First(tool => string.Equals(
            tool["name"]!.GetValue<string>(), name, StringComparison.Ordinal));
        await using FlashbrowseMcpClient client = await StartAsync();

        Tool tool = (await client.ListToolsAsync()).SingleOrDefault(
            entry => string.Equals(entry.Name, name, StringComparison.Ordinal))
            ?? throw new AssertionException($"the client did not report the tool {name}");

        Assert.That(tool.Description, Is.EqualTo(expected["description"]!.GetValue<string>()), $"{name}: description");
        Assert.That(
            tool.InputSchema.GetRawText(),
            Is.EqualTo(JsonNode.Parse(expected["inputSchema"]!.ToJsonString())!.ToJsonString()),
            $"{name}: input schema");
        JsonObject schema = expected["inputSchema"]!.AsObject();
        if (schema["required"] is JsonArray required)
        {
            JsonElement properties = tool.InputSchema.GetProperty("properties");
            foreach (JsonNode? property in required)
            {
                Assert.That(
                    properties.TryGetProperty(property!.GetValue<string>(), out _),
                    Is.True,
                    $"{name}: a required property is missing from the schema it reports");
            }
        }
    }

    /// <summary>The arguments a caller passes reach the server as the JSON the caller wrote.</summary>
    /// <param name="name">The tool's name.</param>
    [TestCaseSource(nameof(Tools))]
    public async Task TheArgumentsOfTheToolArriveUnchanged(string name)
    {
        JsonObject expected = Surface().First(tool => string.Equals(
            tool["name"]!.GetValue<string>(), name, StringComparison.Ordinal));
        Dictionary<string, object?> arguments = SampleArguments(expected["inputSchema"]!.AsObject());
        arguments["flashbrowse_probe"] = "kept";
        await using FlashbrowseMcpClient client = await StartAsync();

        CallToolResult result = await client.CallToolAsync(name, arguments);

        TextContentBlock text = result.Content[0] as TextContentBlock
            ?? throw new AssertionException($"{name}: the fake answered with {result.Content[0].GetType().Name}");
        JsonObject echoed = JsonNode.Parse(text.Text)!.AsObject();
        Assert.That(echoed.ContainsKey("flashbrowse_probe"), Is.True, $"{name}: an argument was dropped");
        foreach (KeyValuePair<string, object?> argument in arguments)
        {
            Assert.That(
                echoed[argument.Key]?.ToJsonString(),
                Is.EqualTo(JsonSerializer.SerializeToNode(argument.Value)?.ToJsonString()),
                $"{name}: {argument.Key} was not passed through unchanged");
        }
    }

    /// <summary>The surface is the 25 tools the release publishes, in the order the spec lists them.</summary>
    [Test]
    public async Task TheSurfaceIsTheWholeList()
    {
        await using FlashbrowseMcpClient client = await StartAsync();
        IReadOnlyList<Tool> tools = await client.ListToolsAsync();
        List<string> expected = Surface().Select(tool => tool["name"]!.GetValue<string>()).ToList();
        Assert.That(tools.Select(tool => tool.Name), Is.EqualTo(expected));
        Assert.That(tools, Has.Count.EqualTo(25));
    }

    /// <summary>Starts a client over a fake server that serves the committed surface.</summary>
    /// <returns>The initialized client.</returns>
    internal static async Task<FlashbrowseMcpClient> StartAsync()
    {
        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        environment["FLASHBROWSE_FAKE_MCP_SURFACE"] = Path.Combine(Support.RepoRoot(), "spec", "tool-surface.json");
        environment["FLASHBROWSE_FAKE_MCP_ECHO_ALL"] = "1";
        FlashbrowseClient client = Support.FakeClient(environment, Support.RecorderPath());
        return await client.StartMcpClientAsync();
    }

    /// <summary>Reads the tools of the committed surface.</summary>
    /// <returns>The tool definitions.</returns>
    private static List<JsonObject> Surface() => SurfaceCache.Value;

    /// <summary>Builds arguments a schema accepts, so each tool is called with its own shape.</summary>
    /// <param name="schema">The tool's input schema.</param>
    /// <returns>The arguments.</returns>
    private static Dictionary<string, object?> SampleArguments(JsonObject schema)
    {
        Dictionary<string, object?> arguments = new(StringComparer.Ordinal);
        if (schema["properties"] is not JsonObject properties)
        {
            return arguments;
        }
        foreach (KeyValuePair<string, JsonNode?> property in properties)
        {
            arguments[property.Key] = SampleValue(property.Value!.AsObject());
        }
        return arguments;
    }

    /// <summary>Builds one value a property's schema accepts.</summary>
    /// <param name="schema">The property's schema.</param>
    /// <returns>The value.</returns>
    private static object? SampleValue(JsonObject schema)
    {
        if (schema["enum"] is JsonArray choices && choices.Count > 0)
        {
            return choices[0]!.GetValue<object>();
        }
        string? type = schema["type"]?.GetValue<string>();
        if (type is null && schema["type"] is JsonArray union)
        {
            type = union.Select(node => node!.GetValue<string>())
                .FirstOrDefault(candidate => !string.Equals(candidate, "null", StringComparison.Ordinal));
        }
        switch (type)
        {
            case "integer":
                return Convert.ToInt32(
                    schema["minimum"]?.GetValue<double>() ?? 1, System.Globalization.CultureInfo.InvariantCulture);
            case "number":
                return schema["minimum"]?.GetValue<double>() ?? 1.5;
            case "boolean":
                return true;
            case "array":
                return schema["items"] is JsonObject items ? new List<object?> { SampleValue(items) } : new List<object?>();
            case "object":
                return new Dictionary<string, object?>(StringComparer.Ordinal) { ["k"] = "v" };
            default:
                return "sample-value";
        }
    }

    /// <summary>The committed surface, read once.</summary>
    private static readonly Lazy<List<JsonObject>> SurfaceCache = new(() =>
    {
        JsonObject document = JsonNode.Parse(File.ReadAllText(
            Path.Combine(Support.RepoRoot(), "spec", "tool-surface.json")))!.AsObject();
        return document["tools"]!.AsArray().Select(tool => tool!.AsObject().DeepClone().AsObject()).ToList();
    });
}
