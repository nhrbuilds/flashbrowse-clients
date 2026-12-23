using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace Flashbrowse.Tests;

/// <summary>Every option class for one command, so a scenario can set one field at a time.</summary>
internal sealed class Scenario
{
    /// <summary>Gets the client's own options.</summary>
    internal FlashbrowseOptions Global { get; } = new();

    /// <summary>Gets the MCP server's options.</summary>
    internal McpOptions Mcp { get; } = new();

    /// <summary>Gets the open command's options.</summary>
    internal OpenOptions Open { get; } = new();

    /// <summary>Gets the act command's options.</summary>
    internal ActOptions Act { get; } = new();

    /// <summary>Gets the dump command's options.</summary>
    internal DumpOptions Dump { get; } = new();

    /// <summary>Gets the bench command's options.</summary>
    internal BenchOptions Bench { get; } = new();

    /// <summary>Gets the setup command's options.</summary>
    internal SetupOptions Setup { get; } = new();

    /// <summary>Gets the doctor command's options.</summary>
    internal DoctorOptions Doctor { get; } = new();

    /// <summary>Gets the stats command's options.</summary>
    internal StatsOptions Stats { get; } = new();

    /// <summary>Gets the update command's options.</summary>
    internal UpdateOptions Update { get; } = new();

    /// <summary>Gets the close command's options.</summary>
    internal CloseOptions Close { get; } = new();
}

/// <summary>
/// Renders one command's arguments from a scenario, so the flags a command can
/// reach can be compared with the spec.
/// </summary>
internal static class TypedSurface
{
    /// <summary>Returns the flags one command renders when every option is set.</summary>
    /// <param name="command">The command's name.</param>
    /// <returns>The flag names, without their values.</returns>
    internal static HashSet<string> FlagsFor(string command) => Flags(ArgvFor(command, FullySet()));

    /// <summary>Returns the flag names in an argument list.</summary>
    /// <param name="argv">The arguments.</param>
    /// <returns>The flags, without their values.</returns>
    internal static HashSet<string> Flags(IEnumerable<string> argv) => argv
        .Where(argument => argument.StartsWith("--", StringComparison.Ordinal))
        .Select(argument => argument.Split('=')[0])
        .ToHashSet(StringComparer.Ordinal);

    /// <summary>Returns one command's argument list: the global flags, then the command's.</summary>
    /// <param name="command">The command's name.</param>
    /// <param name="scenario">The options to render.</param>
    /// <returns>The full argument list, without the executable's path.</returns>
    internal static List<string> ArgvFor(string command, Scenario scenario)
    {
        List<string> argv = new(Arguments.Global(scenario.Global)) { command };
        argv.AddRange(command switch
        {
            "mcp" => Arguments.Mcp(scenario.Mcp),
            "open" => Arguments.Open("example.com", scenario.Open),
            "act" => Arguments.Act(1, scenario.Act),
            "dump" => Arguments.Dump("example.com", scenario.Dump),
            "bench" => Arguments.Bench(new[] { "example.com" }, scenario.Bench),
            "setup" => Arguments.Setup(scenario.Setup),
            "doctor" => Arguments.Doctor(scenario.Doctor),
            "stats" => Arguments.Stats(scenario.Stats),
            "update" => scenario.Update.Check ? new List<string> { "--check" } : new List<string>(),
            "close" => Arguments.Close(scenario.Close.SessionId),
            _ => throw new ArgumentOutOfRangeException(nameof(command), command, "unknown command"),
        });
        return argv;
    }

    /// <summary>Returns a scenario with every flag set.</summary>
    /// <returns>The scenario.</returns>
    internal static Scenario FullySet()
    {
        Scenario scenario = new();
        foreach (string[] pair in FlagMatrix.EveryFlag)
        {
            FlagMatrix.Apply(pair[0], pair[1], scenario);
        }
        return scenario;
    }
}

/// <summary>
/// Every flag of the spec, with the typed option that renders it.
/// </summary>
/// <remarks>
/// The flag list comes from <c>spec/cli-flags.json</c>, not from this file, so a
/// native release that adds a flag fails the completeness case until a typed
/// option renders it.
/// </remarks>
internal static class FlagMatrix
{
    private static readonly Dictionary<string, (Action<Scenario> Apply, string Token)> Global = new(StringComparer.Ordinal)
    {
        ["--engine"] = (s => s.Global.Engine = Engine.Firefox, "firefox"),
        ["--chrome-path"] = (s => s.Global.ChromePath = "/opt/chrome", "/opt/chrome"),
        ["--firefox-path"] = (s => s.Global.FirefoxPath = "/opt/firefox", "/opt/firefox"),
        ["--chrome-variant"] = (s => s.Global.ChromeVariant = ChromeVariant.Full, "full"),
        ["--text-only"] = (s => s.Global.TextOnly = true, string.Empty),
        ["--full-render"] = (s => s.Global.FullRender = true, string.Empty),
        ["--resource-policy"] = (s => s.Global.ResourcePolicy = ResourcePolicy.TextOnly, "text-only"),
        ["--stealth-profile"] = (s => s.Global.StealthProfile = StealthProfile.Windows, "windows"),
        ["--wss-ca-file"] = (s => s.Global.WssCaFile = "/tmp/ca.pem", "/tmp/ca.pem"),
        ["--wss-insecure"] = (s => s.Global.WssInsecure = true, string.Empty),
        ["--no-sandbox"] = (s => s.Global.NoSandbox = true, "true"),
        ["--allow-file"] = (s => s.Global.AllowFile = true, "true"),
        ["--allow-link-local"] = (s => s.Global.AllowLinkLocal = true, "true"),
        ["--verbose"] = (s => s.Global.Verbose = true, string.Empty),
        ["--log-format"] = (s => s.Global.LogFormat = LogFormat.Json, "json"),
        ["--tree-format"] = (s => s.Global.TreeFormat = TreeFormat.Compact, "compact"),
    };

    private static readonly Dictionary<string, Dictionary<string, (Action<Scenario> Apply, string Token)>> Commands = new(
        StringComparer.Ordinal)
    {
        ["mcp"] = new(StringComparer.Ordinal)
        {
            ["--cdp-url"] = (s => s.Mcp.CdpUrl = "ws://127.0.0.1:9222/devtools/browser/x", "ws://127.0.0.1:9222/devtools/browser/x"),
            ["--bidi-url"] = (s => s.Mcp.BidiUrl = "ws://127.0.0.1:9223", "ws://127.0.0.1:9223"),
            ["--user-data-dir"] = (s => s.Mcp.UserDataDir = "/tmp/profile", "/tmp/profile"),
            ["--storage-state-root"] = (s => s.Mcp.StorageStateRoot = "/tmp/state", "/tmp/state"),
            ["--file-root"] = (s => s.Mcp.FileRoot = "/tmp/files", "/tmp/files"),
        },
        ["open"] = new(StringComparer.Ordinal)
        {
            ["--session-id"] = (s => s.Open.SessionId = "demo", "demo"),
            ["--cdp-url"] = (s => s.Open.CdpUrl = "ws://127.0.0.1:9222/devtools/browser/x", "ws://127.0.0.1:9222/devtools/browser/x"),
            ["--bidi-url"] = (s => s.Open.BidiUrl = "ws://127.0.0.1:9223", "ws://127.0.0.1:9223"),
            ["--user-data-dir"] = (s => s.Open.UserDataDir = "/tmp/profile", "/tmp/profile"),
            ["--geometry"] = (s => s.Open.Geometry = true, string.Empty),
            ["--max-depth"] = (s => s.Open.MaxDepth = 4, "4"),
            ["--target"] = (s => s.Open.Target = 7, "7"),
            ["--out"] = (s => s.Open.Out = "/tmp/tree.txt", "/tmp/tree.txt"),
            ["--auto-outline-tokens"] = (s => s.Open.AutoOutlineTokens = 120, "120"),
            ["--section"] = (s => s.Open.Section = "s2", "s2"),
            ["--page"] = (s => s.Open.Page = 40, "40"),
            ["--outline"] = (s => s.Open.Outline = true, string.Empty),
        },
        ["act"] = new(StringComparer.Ordinal)
        {
            ["--session-id"] = (s => s.Act.SessionId = "demo", "demo"),
            ["--action"] = (s => s.Act.Action = BrowserAction.Hover, "hover"),
            ["--value"] = (s => s.Act.Value = "text", "text"),
            ["--auto-outline-tokens"] = (s => s.Act.AutoOutlineTokens = 120, "120"),
            ["--section"] = (s => s.Act.Section = "s2", "s2"),
            ["--page"] = (s => s.Act.Page = 40, "40"),
            ["--outline"] = (s => s.Act.Outline = true, string.Empty),
        },
        ["dump"] = new(StringComparer.Ordinal)
        {
            ["--format"] = (s => s.Dump.Format = DumpFormat.AxTree, "axtree"),
            ["--no-prune"] = (s => s.Dump.NoPrune = true, string.Empty),
            ["--strict"] = (s => s.Dump.Strict = true, string.Empty),
            ["--min-words"] = (s => s.Dump.MinWords = 3, "3"),
            ["--geometry"] = (s => s.Dump.Geometry = true, string.Empty),
            ["--max-depth"] = (s => s.Dump.MaxDepth = 4, "4"),
            ["--target"] = (s => s.Dump.Target = 7, "7"),
            ["--out"] = (s => s.Dump.Out = "/tmp/tree.txt", "/tmp/tree.txt"),
            ["--auto-outline-tokens"] = (s => s.Dump.AutoOutlineTokens = 120, "120"),
            ["--section"] = (s => s.Dump.Section = "s2", "s2"),
            ["--page"] = (s => s.Dump.Page = 40, "40"),
            ["--outline"] = (s => s.Dump.Outline = true, string.Empty),
        },
        ["bench"] = new(StringComparer.Ordinal)
        {
            ["--geometry"] = (s => s.Bench.Geometry = true, string.Empty),
        },
        ["setup"] = new(StringComparer.Ordinal)
        {
            ["--force"] = (s => s.Setup.Force = true, string.Empty),
            ["--chrome"] = (s => s.Setup.Chrome = ChromeVariant.Full, "full"),
        },
        ["doctor"] = new(StringComparer.Ordinal)
        {
            ["--json"] = (s => s.Doctor.Json = true, string.Empty),
        },
        ["stats"] = new(StringComparer.Ordinal)
        {
            ["--limit"] = (s => s.Stats.Limit = 10, "10"),
            ["--json"] = (s => s.Stats.Json = true, string.Empty),
        },
        ["update"] = new(StringComparer.Ordinal)
        {
            ["--check"] = (s => s.Update.Check = true, string.Empty),
        },
        ["close"] = new(StringComparer.Ordinal)
        {
            ["--session-id"] = (s => s.Close.SessionId = "demo", "demo"),
        },
    };

    /// <summary>Gets the commands the matrix covers.</summary>
    internal static IReadOnlyList<string> CommandNames { get; } = new[]
    {
        "mcp", "open", "act", "dump", "bench", "setup", "doctor", "stats", "update", "close",
    };

    /// <summary>Gets every flag of the spec as a command and flag pair.</summary>
    internal static IEnumerable<string[]> EveryFlag =>
        CommandNames.SelectMany(command => CaseFlags(command).Select(flag => new[] { command, flag }));

    /// <summary>Returns the token a flag renders when its option is set.</summary>
    /// <param name="command">The command.</param>
    /// <param name="flag">The flag.</param>
    /// <returns>The token, or <see langword="null"/> when no option renders the flag.</returns>
    internal static string? TokenFor(string command, string flag) => Lookup(command, flag)?.Token;

    /// <summary>Sets one flag's option on a scenario.</summary>
    /// <param name="command">The command.</param>
    /// <param name="flag">The flag.</param>
    /// <param name="scenario">The scenario to set.</param>
    /// <returns><see langword="true"/> when a typed option renders the flag.</returns>
    internal static bool Apply(string command, string flag, Scenario scenario)
    {
        (Action<Scenario> Apply, string Token)? setter = Lookup(command, flag);
        if (setter is null)
        {
            return false;
        }
        setter.Value.Apply(scenario);
        return true;
    }

    /// <summary>Returns the flags one command's help lists, from the spec.</summary>
    /// <param name="command">The command.</param>
    /// <returns>The flags, without the two the binary answers itself.</returns>
    internal static IEnumerable<string> CaseFlags(string command) =>
        CommandNames.Contains(command) ? SpecFlagsFor(command) : Enumerable.Empty<string>();

    /// <summary>Reads the flags the spec lists for a command.</summary>
    /// <param name="command">The command.</param>
    /// <returns>The flags.</returns>
    private static IEnumerable<string> SpecFlagsFor(string command)
    {
        JsonObject spec = Spec();
        HashSet<string> flags = new(
            spec["global"]!["flags"]!.AsArray().Select(flag => flag!["name"]!.GetValue<string>()),
            StringComparer.Ordinal);
        foreach (JsonNode? flag in spec["commands"]![command]!["flags"]!.AsArray())
        {
            flags.Add(flag!["name"]!.GetValue<string>());
        }
        flags.Remove("--help");
        flags.Remove("--version");
        return flags.OrderBy(flag => flag, StringComparer.Ordinal);
    }

    /// <summary>Reads the committed CLI surface once.</summary>
    /// <returns>The spec document.</returns>
    internal static JsonObject Spec() => SpecCache.Value;

    /// <summary>Finds the setter for one flag of one command.</summary>
    /// <param name="command">The command.</param>
    /// <param name="flag">The flag.</param>
    /// <returns>The setter, or <see langword="null"/>.</returns>
    private static (Action<Scenario> Apply, string Token)? Lookup(string command, string flag)
    {
        if (Global.TryGetValue(flag, out (Action<Scenario> Apply, string Token) global))
        {
            return global;
        }
        return Commands.TryGetValue(command, out Dictionary<string, (Action<Scenario> Apply, string Token)>? byCommand) &&
               byCommand.TryGetValue(flag, out (Action<Scenario> Apply, string Token) commandSetter)
            ? commandSetter
            : null;
    }

    /// <summary>The committed CLI surface, read once.</summary>
    private static readonly Lazy<JsonObject> SpecCache = new(() => JsonNode.Parse(File.ReadAllText(
        Path.Combine(Support.RepoRoot(), "spec", "cli-flags.json")))!.AsObject());
}

/// <summary>
/// Enough JSON-RPC over a child's standard streams to read the tool surface, so
/// case C37 asks the server directly instead of through the client it is
/// checking.
/// </summary>
internal sealed class RawJsonRpc : IAsyncDisposable
{
    private readonly Process _process;

    private readonly Stream _stdin;

    private readonly Stream _stdout;

    private int _nextId = 1;

    /// <summary>Initializes a new instance of the <see cref="RawJsonRpc"/> class and starts the server.</summary>
    /// <param name="executable">The flashbrowse binary.</param>
    internal RawJsonRpc(string executable)
    {
        ProcessStartInfo startInfo = new(executable)
        {
            ArgumentList = { "mcp" },
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        _process = Process.Start(startInfo)!;
        _stdin = _process.StandardInput.BaseStream;
        _stdout = _process.StandardOutput.BaseStream;
        _ = Task.Run(() => _process.StandardError.BaseStream.CopyTo(Stream.Null));
    }

    /// <summary>Sends one request and returns its result.</summary>
    /// <param name="method">The method to call.</param>
    /// <param name="parameters">Its parameters, or <see langword="null"/>.</param>
    /// <returns>The result object.</returns>
    internal async Task<JsonObject> RequestAsync(string method, JsonObject? parameters)
    {
        int id = _nextId++;
        JsonObject request = new() { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method };
        if (parameters is not null)
        {
            request["params"] = parameters;
        }
        await WriteAsync(request).ConfigureAwait(false);
        while (true)
        {
            JsonObject message = await ReadAsync().ConfigureAwait(false);
            if (message["id"]?.GetValue<int>() != id)
            {
                continue;
            }
            if (message["error"] is JsonObject error)
            {
                throw new InvalidOperationException($"{method} failed: {error.ToJsonString()}");
            }
            return message["result"]!.AsObject();
        }
    }

    /// <summary>Sends one notification.</summary>
    /// <param name="method">The method to notify.</param>
    /// <param name="parameters">Its parameters, or <see langword="null"/>.</param>
    /// <returns>A task that completes when it is written.</returns>
    internal async Task NotifyAsync(string method, JsonObject? parameters)
    {
        JsonObject notification = new() { ["jsonrpc"] = "2.0", ["method"] = method };
        if (parameters is not null)
        {
            notification["params"] = parameters;
        }
        await WriteAsync(notification).ConfigureAwait(false);
    }

    /// <summary>Stops the server.</summary>
    /// <returns>A completed task.</returns>
    public async ValueTask DisposeAsync()
    {
        try
        {
            _stdin.Close();
        }
        catch (IOException)
        {
            // The server closed its end first.
        }
        using CancellationTokenSource cts = new(TimeSpan.FromSeconds(5));
        try
        {
            await _process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _process.Kill(entireProcessTree: true);
            await _process.WaitForExitAsync().ConfigureAwait(false);
        }
        _process.Dispose();
    }

    /// <summary>Writes one message.</summary>
    /// <param name="message">The message.</param>
    /// <returns>A task that completes when it is written.</returns>
    private async Task WriteAsync(JsonObject message)
    {
        byte[] payload = Encoding.UTF8.GetBytes(message.ToJsonString() + "\n");
        await _stdin.WriteAsync(payload).ConfigureAwait(false);
        await _stdin.FlushAsync().ConfigureAwait(false);
    }

    /// <summary>Reads one message.</summary>
    /// <returns>The message.</returns>
    private async Task<JsonObject> ReadAsync()
    {
        List<byte> line = new();
        byte[] buffer = new byte[1];
        while (true)
        {
            int read = await _stdout.ReadAsync(buffer).ConfigureAwait(false);
            if (read == 0)
            {
                throw new InvalidOperationException("the MCP server closed stdout");
            }
            if (buffer[0] == (byte)'\n')
            {
                string text = Encoding.UTF8.GetString(line.ToArray()).TrimEnd('\r');
                line.Clear();
                if (text.Length == 0)
                {
                    continue;
                }
                return JsonNode.Parse(text)!.AsObject();
            }
            line.Add(buffer[0]);
            if (line.Count > 64 << 20)
            {
                throw new InvalidOperationException("the MCP server emitted a line past the size limit");
            }
        }
    }
}
