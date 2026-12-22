using System.Text.Json;
using ModelContextProtocol.Protocol;
using NUnit.Framework;

namespace Flashbrowse.Tests;

/// <summary>Cases C28 to C35: the MCP client.</summary>
[TestFixture]
public sealed class ConformanceMcpTests
{
    /// <summary>C28: initialize negotiates a revision and reports the server.</summary>
    [Test]
    public async Task C28InitializeNegotiatesARevision()
    {
        await using (FlashbrowseMcpClient client = await StartAsync(Support.IsolatedEnvironment()))
        {
            Assert.That(client.ProtocolVersion, Is.EqualTo("2025-06-18"));
            Assert.That(client.ServerName, Is.EqualTo("fake-flashbrowse"));
            Assert.That(client.ServerVersion, Is.EqualTo("9.9.9"));
        }
        foreach (string version in new[] { "2025-03-26", "2024-11-05" })
        {
            Dictionary<string, string> environment = Support.IsolatedEnvironment();
            environment["FLASHBROWSE_FAKE_MCP_PROTOCOL"] = version;
            await using FlashbrowseMcpClient client = await StartAsync(environment);
            Assert.That(client.ProtocolVersion, Is.EqualTo(version));
        }
    }

    /// <summary>C29: list_tools returns the server's whole tool surface.</summary>
    [Test]
    public async Task C29ListToolsReturnsTheWholeSurface()
    {
        await using (FlashbrowseMcpClient client = await StartAsync(Support.IsolatedEnvironment()))
        {
            IReadOnlyList<Tool> tools = await client.ListToolsAsync();
            Assert.That(tools, Has.Count.EqualTo(6));
            foreach (Tool tool in tools)
            {
                Assert.That(tool.Name, Is.Not.Empty);
                Assert.That(tool.Description, Is.Not.Empty);
                Assert.That(tool.InputSchema.ValueKind, Is.EqualTo(JsonValueKind.Object));
            }
        }
        Dictionary<string, string> paged = Support.IsolatedEnvironment();
        paged["FLASHBROWSE_FAKE_MCP_PAGE_TOOLS"] = "1";
        await using FlashbrowseMcpClient pagedClient = await StartAsync(paged);
        Assert.That(await pagedClient.ListToolsAsync(), Has.Count.EqualTo(6), "pagination lost tools");
    }

    /// <summary>C30: call_tool returns the server's result, including tool-level failures.</summary>
    [Test]
    public async Task C30CallToolReturnsResultsIncludingFailures()
    {
        await using FlashbrowseMcpClient client = await StartAsync(Support.IsolatedEnvironment());

        CallToolResult echoed = await client.CallToolAsync(
            "echo", new Dictionary<string, object?> { ["text"] = "hi" });
        Assert.That(echoed.Content, Has.Count.EqualTo(1));
        TextContentBlock text = echoed.Content[0] as TextContentBlock ?? throw new AssertionException(
            $"echo returned {echoed.Content[0].GetType().Name}");
        Assert.That(text.Text, Is.EqualTo("{\"text\":\"hi\"}"));

        CallToolResult failure = await client.CallToolAsync("isfailure");
        Assert.That(failure.IsError, Is.True, "a tool-level failure was swallowed");
    }

    /// <summary>C31: a JSON-RPC error carries code, method and data.</summary>
    [Test]
    public async Task C31AJsonRpcErrorCarriesCodeMethodAndData()
    {
        await using FlashbrowseMcpClient client = await StartAsync(Support.IsolatedEnvironment());

        McpClientException error = Assert.ThrowsAsync<McpClientException>(
            async () => await client.CallToolAsync("fail"))!;

        Assert.That(error.Code, Is.EqualTo(-32602));
        Assert.That(error.Method, Is.EqualTo("tools/call"));
        Assert.That(error.ErrorData?.GetProperty("tool").GetString(), Is.EqualTo("fail"));
        Assert.That(error.ErrorData?.GetProperty("reason").GetString(), Is.EqualTo("deliberate"));
        Assert.That(error.Message, Does.Contain("invalid params"));
    }

    /// <summary>C32: a request past its timeout raises the MCP timeout error.</summary>
    [Test]
    public async Task C32ARequestTimeoutRaisesTheMcpTimeout()
    {
        await using FlashbrowseMcpClient client = await StartAsync(
            Support.IsolatedEnvironment(),
            new McpClientOptions { RequestTimeout = TimeSpan.FromMilliseconds(500) });

        McpTimeoutException error = Assert.ThrowsAsync<McpTimeoutException>(
            async () => await client.CallToolAsync("slow", new Dictionary<string, object?> { ["seconds"] = 5 }))!;

        Assert.That(error.Message, Does.Contain("tools/call"));
        Assert.That(error.Method, Is.EqualTo("tools/call"));
    }

    /// <summary>C33: an oversized server line fails the connection.</summary>
    [Test]
    public async Task C33AnOversizedLineFailsTheConnection()
    {
        await using FlashbrowseMcpClient client = await StartAsync(
            Support.IsolatedEnvironment(),
            new McpClientOptions { MaxLineBytes = 1024, MaxResponseLineBytes = 1024 });

        McpClientException error = Assert.ThrowsAsync<LineLimitException>(
            async () => await client.CallToolAsync("big", new Dictionary<string, object?> { ["bytes"] = 65536 }))!;

        Assert.That(error.Message, Does.Contain("1024"));
        Assert.That(((LineLimitException)error).IsRequest, Is.False, "the server's line was the oversized one");
    }

    /// <summary>C34: close is idempotent and stops the server.</summary>
    [Test]
    public async Task C34CloseIsIdempotentAndStopsTheServer()
    {
        FlashbrowseMcpClient client = await StartAsync(Support.IsolatedEnvironment());
        int pid = client.Pid;
        Assert.That(pid, Is.Not.Zero, "the MCP client reports no server pid");

        await client.CloseAsync();
        await client.CloseAsync();

        Assert.That(Support.WaitGone(pid, TimeSpan.FromSeconds(10)), Is.True, "the server still runs after close");
    }

    /// <summary>C35: notify reaches the server.</summary>
    [Test]
    public async Task C35NotifyReachesTheServer()
    {
        string log = Path.Combine(Support.NewDirectory(), "notifications.jsonl");
        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        environment["FLASHBROWSE_FAKE_MCP_LOG"] = log;
        await using FlashbrowseMcpClient client = await StartAsync(environment);

        await client.NotifyAsync(
            "notifications/progress", new Dictionary<string, object?> { ["progressToken"] = "t", ["progress"] = 1 });
        await client.CallToolAsync("echo", new Dictionary<string, object?>());

        Assert.That(File.ReadAllText(log), Does.Contain("notifications/progress"));
    }

    /// <summary>Starts an MCP client over the fake server.</summary>
    /// <param name="environment">The environment overlay.</param>
    /// <param name="options">The client's settings, or <see langword="null"/> for the defaults.</param>
    /// <returns>The initialized client.</returns>
    private static async Task<FlashbrowseMcpClient> StartAsync(
        Dictionary<string, string> environment,
        McpClientOptions? options = null)
    {
        FlashbrowseClient client = Support.FakeClient(environment, Support.RecorderPath());
        return await client.StartMcpClientAsync(null, options);
    }
}
