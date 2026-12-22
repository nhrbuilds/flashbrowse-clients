using System.Text.Json.Nodes;
using NUnit.Framework;

namespace Flashbrowse.Tests;

/// <summary>
/// Protocol framing and failure handling, driven by a scripted server.
/// </summary>
/// <remarks>
/// Each case scripts the exact bytes a server sends, so one misbehaviour is
/// exercised at a time: what a client must tolerate (partial lines, CRLF, blank
/// lines, unknown and duplicate ids, notifications) and what it must report
/// (invalid JSON, a closed stream, an oversized line, a refused handshake).
/// </remarks>
[TestFixture]
public sealed class McpProtocolTests
{
    /// <summary>The initialize result a well behaved script answers with.</summary>
    private const string InitializeResult =
        "{\"jsonrpc\":\"2.0\",\"id\":%ID%,\"result\":{\"protocolVersion\":\"2025-06-18\"," +
        "\"capabilities\":{\"tools\":{}},\"serverInfo\":{\"name\":\"scripted\",\"version\":\"1.0.0\"}}}";

    /// <summary>An ordinary answer to <c>tools/list</c>, with one small tool.</summary>
    private const string ToolsResult =
        "{\"jsonrpc\":\"2.0\",\"id\":%ID%,\"result\":{\"tools\":[{\"name\":\"echo\",\"description\":\"e\"," +
        "\"inputSchema\":{\"type\":\"object\",\"properties\":{}}}]}}";

    /// <summary>The steps every script starts with: the handshake, then the notification beside it.</summary>
    private const string Handshake = "expect\nline " + InitializeResult + "\nexpect\n";

    /// <summary>An invalid JSON line fails the requests that follow it.</summary>
    [Test]
    public async Task InvalidJsonFailsTheRequest()
    {
        await using FlashbrowseMcpClient client = await ScriptedAsync(
            Handshake + "expect\nline {\"jsonrpc\":\"2.0\",\"id\":%ID%,\"result\":{\n");

        McpClientException error = Assert.ThrowsAsync<McpClientException>(
            async () => await client.CallToolAsync("echo"))!;

        Assert.That(error.Message, Does.Contain("invalid JSON"));
        Assert.That(error.Method, Is.EqualTo("tools/call"));
    }

    /// <summary>The initialize request announces the pinned release, in three parts.</summary>
    [Test]
    public async Task TheInitializeAnnouncesThePinnedVersion()
    {
        string captured = Path.Combine(Support.NewDirectory(), "initialize.json");
        await using FlashbrowseMcpClient client = await ScriptedAsync(
            "expect\ncapture " + captured + "\nline " + InitializeResult + "\nexpect\n");

        string version = JsonNode.Parse(File.ReadAllText(captured))!["params"]!["clientInfo"]!["version"]!
            .GetValue<string>();

        Assert.That(version, Is.EqualTo(Pin.Load().Version), "the client did not announce the pinned release");
        Assert.That(version.Split('.'), Has.Length.EqualTo(3), "the version carried an assembly revision");
    }

    /// <summary>A response for an id the client never sent is ignored.</summary>
    [Test]
    public async Task AnUnknownResponseIdIsIgnored()
    {
        await using FlashbrowseMcpClient client = await ScriptedAsync(
            Handshake + "expect\nline {\"jsonrpc\":\"2.0\",\"id\":999999,\"result\":{\"tools\":[]}}\nline " + ToolsResult);

        IReadOnlyList<ModelContextProtocol.Protocol.Tool> tools = await client.ListToolsAsync();

        Assert.That(tools, Has.Count.EqualTo(1));
        Assert.That(tools[0].Name, Is.EqualTo("echo"));
    }

    /// <summary>A response sent twice is answered from the first, and the second is ignored.</summary>
    [Test]
    public async Task ADuplicateResponseIsIgnored()
    {
        await using FlashbrowseMcpClient client = await ScriptedAsync(
            Handshake + "expect\nline " + ToolsResult + "\nline " + ToolsResult);

        Assert.That(await client.ListToolsAsync(), Has.Count.EqualTo(1));
    }

    /// <summary>A response without an id is ignored rather than mistaken for a result.</summary>
    [Test]
    public async Task AResponseWithoutAnIdIsIgnored()
    {
        await using FlashbrowseMcpClient client = await ScriptedAsync(
            Handshake + "expect\nline {\"jsonrpc\":\"2.0\",\"result\":{\"tools\":[]}}\nline " + ToolsResult);

        Assert.That(await client.ListToolsAsync(), Has.Count.EqualTo(1));
    }

    /// <summary>A line split across two writes is reassembled before it is read.</summary>
    [Test]
    public async Task APartialLineIsReassembled()
    {
        await using FlashbrowseMcpClient client = await ScriptedAsync(
            Handshake + "expect\nemit {\"jsonrpc\":\"2.0\",\"id\":%ID%\nsleep 80\nemit ,\"result\":{\"tools\":[]}}\\n");

        Assert.That(await client.ListToolsAsync(), Is.Empty);
    }

    /// <summary>A line that ends with a carriage return and a newline is read like any other.</summary>
    [Test]
    public async Task ACarriageReturnLineIsAccepted()
    {
        await using FlashbrowseMcpClient client = await ScriptedAsync(
            Handshake + "expect\nemit " + ToolsResult + "\\r\\n");

        Assert.That(await client.ListToolsAsync(), Has.Count.EqualTo(1));
    }

    /// <summary>Blank lines between messages are skipped.</summary>
    [Test]
    public async Task BlankLinesAreSkipped()
    {
        await using FlashbrowseMcpClient client = await ScriptedAsync(
            Handshake + "expect\nline \nline \nline " + ToolsResult);

        Assert.That(await client.ListToolsAsync(), Has.Count.EqualTo(1));
    }

    /// <summary>A notification from the server does not interfere with the request in flight.</summary>
    [Test]
    public async Task AServerNotificationIsDelivered()
    {
        await using FlashbrowseMcpClient client = await ScriptedAsync(
            Handshake + "expect\nline {\"jsonrpc\":\"2.0\",\"method\":\"notifications/message\",\"params\":{\"level\":\"info\"}}\nline " +
            ToolsResult);

        Assert.That(await client.ListToolsAsync(), Has.Count.EqualTo(1));
    }

    /// <summary>A server that exits before answering fails the request instead of hanging.</summary>
    [Test]
    public async Task AClosedServerFailsTheRequest()
    {
        await using FlashbrowseMcpClient client = await ScriptedAsync(Handshake + "expect\nclose\n");

        McpClientException error = Assert.ThrowsAsync<McpClientException>(
            async () => await client.CallToolAsync("echo"))!;

        Assert.That(error.Message, Does.Contain("closed"));
        Assert.That(error.Method, Is.EqualTo("tools/call"));
    }

    /// <summary>A server that closes in the middle of a line reports an incomplete line.</summary>
    [Test]
    public async Task ALineCutShortIsReported()
    {
        await using FlashbrowseMcpClient client = await ScriptedAsync(
            Handshake + "expect\nemit {\"jsonrpc\":\"2.0\",\"id\":%ID%\nclose\n");

        McpClientException error = Assert.ThrowsAsync<McpClientException>(
            async () => await client.CallToolAsync("echo"))!;

        Assert.That(error.Message, Does.Contain("incomplete"));
    }

    /// <summary>A line past the limit fails the connection and names the limit.</summary>
    [Test]
    public async Task AnOversizedLineNamesTheLimit()
    {
        string filler = new string('x', 4096);
        await using FlashbrowseMcpClient client = await ScriptedAsync(
            Handshake + "expect\nemit " + filler + "\n",
            new McpClientOptions { MaxResponseLineBytes = 1024, MaxLineBytes = 1024 });

        McpClientException error = Assert.ThrowsAsync<LineLimitException>(
            async () => await client.CallToolAsync("echo"))!;

        Assert.That(error, Is.InstanceOf<FlashbrowseException>(), "the limit is outside the one hierarchy");
        Assert.That(error.Message, Does.Contain("1024"));
        Assert.That(((LineLimitException)error).Limit, Is.EqualTo(1024));
        Assert.That(((LineLimitException)error).IsRequest, Is.False);
    }

    /// <summary>A line exactly at the limit is accepted, so the boundary is inclusive.</summary>
    [Test]
    public async Task ALineExactlyAtTheLimitIsAccepted()
    {
        const int limit = 1024;
        const string frame = "{\"jsonrpc\":\"2.0\",\"id\":2,\"result\":{\"tools\":[{\"name\":\"echo\",\"description\":\"";
        const string tail = "\",\"inputSchema\":{\"type\":\"object\",\"properties\":{}}}]}}";
        string payload = frame + new string('y', limit - frame.Length - tail.Length) + tail;
        Assert.That(payload.Length, Is.EqualTo(limit), "the fixture is not exactly at the limit");

        await using FlashbrowseMcpClient client = await ScriptedAsync(
            Handshake + "expect\nline " + payload + "\n",
            new McpClientOptions { MaxResponseLineBytes = limit, MaxLineBytes = limit });

        IReadOnlyList<ModelContextProtocol.Protocol.Tool> tools = await client.ListToolsAsync();
        Assert.That(tools, Has.Count.EqualTo(1));
    }

    /// <summary>An initialize answer without a revision is refused.</summary>
    [Test]
    public void AnInvalidInitializeResultIsRefused()
    {
        FlashbrowseMcpClient? client = null;
        McpClientException error = Assert.ThrowsAsync<McpClientException>(async () =>
        {
            client = await ScriptedAsync(
                "expect\nline {\"jsonrpc\":\"2.0\",\"id\":%ID%,\"result\":{\"capabilities\":{}}}\nhang\n");
        })!;

        Assert.That(error.Method, Is.EqualTo("initialize"));
        Assert.That(error.Message, Does.Contain("initialize").IgnoreCase);
        client?.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(5));
    }

    /// <summary>An initialize answered with an error reports the server's code.</summary>
    [Test]
    public void AnInitializeErrorReportsTheCode()
    {
        McpClientException error = Assert.CatchAsync<McpClientException>(async () =>
        {
            // A server that refuses the handshake answers every attempt the
            // same way, so whichever attempt is reported carries its refusal.
            string refusal =
                "expect\nline {\"jsonrpc\":\"2.0\",\"id\":%ID%,\"error\":{\"code\":-32602,\"message\":\"bad revision\"}}\n";
            await ScriptedAsync(refusal + refusal + refusal + refusal + "hang\n",
                new McpClientOptions
                {
                    InitializeTimeout = TimeSpan.FromSeconds(2),
                    ShutdownTimeout = TimeSpan.FromMilliseconds(500),
                });
        })!;

        Assert.That(error.Method, Is.EqualTo("initialize"));
        Assert.That(error.Message, Does.Contain("bad revision"), "the server's own message is what a caller sees");
        Assert.That(error.Code, Is.EqualTo(-32602));
    }

    /// <summary>An error without a data payload reports no data, and keeps its code.</summary>
    [Test]
    public async Task AnErrorWithoutDataKeepsItsCode()
    {
        await using FlashbrowseMcpClient client = await ScriptedAsync(
            Handshake + "expect\nline {\"jsonrpc\":\"2.0\",\"id\":%ID%,\"error\":{\"code\":-32601,\"message\":\"no such tool\"}}\n");

        McpClientException error = Assert.ThrowsAsync<McpClientException>(
            async () => await client.CallToolAsync("echo"))!;

        Assert.That(error.Code, Is.EqualTo(-32601));
        Assert.That(error.ErrorData, Is.Null);
        Assert.That(error.Message, Is.EqualTo("no such tool"));
    }

    /// <summary>The caller's cancellation ends a request the server never answers.</summary>
    [Test]
    public async Task CancellingEndsTheWait()
    {
        await using FlashbrowseMcpClient client = await ScriptedAsync(Handshake + "expect\nhang\n");
        using CancellationTokenSource cancellation = new(TimeSpan.FromMilliseconds(300));

        Assert.CatchAsync<OperationCanceledException>(
            async () => await client.CallToolAsync("echo", null, cancellation.Token));
    }

    /// <summary>Closing the client while a request waits ends the request and the server.</summary>
    [Test]
    public async Task ClosingDuringARequestEndsIt()
    {
        FlashbrowseMcpClient client = await ScriptedAsync(Handshake + "expect\nhang\n");
        int pid = client.Pid;
        Task<ModelContextProtocol.Protocol.CallToolResult> waiting = Task.Run(
            async () => await client.CallToolAsync("echo"));
        await Task.Delay(300);

        await client.CloseAsync();

        Assert.CatchAsync(async () => await waiting, "the waiting request did not fail");
        Assert.That(Support.WaitGone(pid, TimeSpan.FromSeconds(10)), Is.True, "the server still runs");
    }

    /// <summary>A handshake that never answers fails within the initialize timeout.</summary>
    [Test]
    public void AnInitializeTimeoutIsEnforced()
    {
        DateTime started = DateTime.UtcNow;
        McpTimeoutException error = Assert.ThrowsAsync<McpTimeoutException>(async () =>
        {
            await ScriptedAsync("expect\nhang\n", new McpClientOptions
            {
                InitializeTimeout = TimeSpan.FromSeconds(2),
                ShutdownTimeout = TimeSpan.FromMilliseconds(500),
            });
        })!;

        Assert.That(DateTime.UtcNow - started, Is.LessThan(TimeSpan.FromSeconds(15)));
        Assert.That(error.Method, Is.EqualTo("initialize"));
    }

    /// <summary>A finished request leaves nothing behind, however many are made.</summary>
    [Test]
    public async Task ASuccessfulRequestKeepsNoBookkeeping()
    {
        string script = Handshake;
        for (int index = 0; index < 5; index++)
        {
            script += "expect\nline " + ToolsResult + "\n";
        }
        await using FlashbrowseMcpClient client = await ScriptedAsync(script);

        for (int index = 0; index < 5; index++)
        {
            Assert.That(await client.ListToolsAsync(), Has.Count.EqualTo(1));
        }

        Assert.That(client.OutstandingRequests, Is.Zero, "the transport kept an entry per answered request");
    }

    /// <summary>Starts a client whose server follows a script.</summary>
    /// <param name="script">The script's directives.</param>
    /// <param name="options">The client's settings, or <see langword="null"/> for the defaults.</param>
    /// <returns>The initialized client.</returns>
    private static async Task<FlashbrowseMcpClient> ScriptedAsync(string script, McpClientOptions? options = null)
    {
        options ??= new McpClientOptions();
        // A scripted server often ends in a hang, and a close should not wait
        // seconds for a process that will never exit on its own.
        options.ShutdownTimeout ??= TimeSpan.FromMilliseconds(500);
        string path = Path.Combine(Support.NewDirectory(), "script.txt");
        File.WriteAllText(path, script);
        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        environment["FLASHBROWSE_FAKE_MCP_SCRIPT"] = path;
        FlashbrowseClient client = Support.FakeClient(environment, Support.RecorderPath());
        return await client.StartMcpClientAsync(null, options);
    }
}
