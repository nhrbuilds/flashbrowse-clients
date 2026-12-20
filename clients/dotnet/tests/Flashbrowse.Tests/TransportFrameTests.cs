using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using NUnit.Framework;

namespace Flashbrowse.Tests;

/// <summary>The transport's framing, without the SDK's session on top of it.</summary>
[TestFixture]
public sealed class TransportFrameTests
{
    /// <summary>A message split across two writes is read as one message.</summary>
    [Test]
    public async Task APartialLineBecomesOneMessage()
    {
        string script = Path.Combine(Support.NewDirectory(), "script.txt");
        File.WriteAllText(script,
            "expect\nemit {\"jsonrpc\":\"2.0\",\"id\":1\nsleep 100\nemit ,\"result\":{}}\\n");
        await using StdioMcpTransport transport = TransportFor(script);
        await transport.ConnectAsync();
        await WriteAsync(transport, "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\",\"params\":{}}\n");

        JsonRpcMessage message = await transport.MessageReader.ReadAsync();
        transport.MessageReader.TryRead(out _);

        Assert.That(message, Is.InstanceOf<JsonRpcResponse>());
        Assert.That(((JsonRpcResponse)message).Result!.ToJsonString(), Is.EqualTo("{}"));
    }

    /// <summary>A response without an id is dropped rather than failing the connection.</summary>
    [Test]
    public async Task AResponseWithoutAnIdIsDropped()
    {
        string script = Path.Combine(Support.NewDirectory(), "script.txt");
        File.WriteAllText(script,
            "expect\nline {\"jsonrpc\":\"2.0\",\"result\":{}}\nline {\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"x\":1}}\n");
        await using StdioMcpTransport transport = TransportFor(script);
        await transport.ConnectAsync();
        await WriteAsync(transport, "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\",\"params\":{}}\n");

        JsonRpcMessage message = await transport.MessageReader.ReadAsync();

        Assert.That(((JsonRpcResponse)message).Result!.ToJsonString(), Is.EqualTo("{\"x\":1}"));
    }

    /// <summary>An outgoing message past the line limit is refused before it is written.</summary>
    [Test]
    public async Task AnOversizedRequestIsRefused()
    {
        string script = Path.Combine(Support.NewDirectory(), "script.txt");
        File.WriteAllText(script, "hang\n");
        await using StdioMcpTransport transport = TransportFor(script, maxLineBytes: 64);
        await transport.ConnectAsync();

        LineLimitException error = Assert.ThrowsAsync<LineLimitException>(
            async () => await transport.SendMessageAsync(new JsonRpcNotification
            {
                JsonRpc = "2.0",
                Method = "notifications/progress",
                Params = JsonValue.Create(new string('x', 200)),
            }))!;

        Assert.That(error.Message, Does.Contain("64"));
    }

    /// <summary>Starts a transport over a scripted fake server.</summary>
    /// <param name="script">The script's path.</param>
    /// <param name="maxLineBytes">The outgoing line limit.</param>
    /// <returns>The transport.</returns>
    private static StdioMcpTransport TransportFor(string script, int maxLineBytes = 1 << 20)
    {
        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        environment["FLASHBROWSE_FAKE_MCP_SCRIPT"] = script;
        ProcessStartInfo startInfo = new(Support.FakePath())
        {
            ArgumentList = { "mcp" },
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (KeyValuePair<string, string> entry in environment)
        {
            startInfo.Environment[entry.Key] = entry.Value;
        }
        Process process = Process.Start(startInfo)!;
        return new StdioMcpTransport(process, maxLineBytes, 64 << 20, TimeSpan.FromSeconds(2));
    }

    /// <summary>Writes one request line.</summary>
    /// <param name="transport">The transport.</param>
    /// <param name="line">The line.</param>
    /// <returns>A task that completes when it is written.</returns>
    private static async Task WriteAsync(StdioMcpTransport transport, string line)
    {
        await transport.SendMessageAsync(
            JsonSerializer.Deserialize<JsonRpcMessage>(line, McpJsonUtilities.DefaultOptions)!);
    }
}
