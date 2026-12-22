using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Flashbrowse.Fixtures;

/// <summary>
/// The fake flashbrowse executable the conformance suite drives.
/// </summary>
/// <remarks>
/// <para>
/// One program stands in for both fakes the cases need: the CLI (it records its
/// arguments and prints what a case asks for) and the MCP server (it speaks
/// newline-delimited JSON-RPC over standard streams). It is a separate project
/// so the client under test spawns a real executable, not a test binary under a
/// special flag.
/// </para>
/// <para>
/// The behaviour is chosen by <c>FLASHBROWSE_FAKE_MODE</c>, and every knob is an
/// environment variable so one build covers every case.
/// </para>
/// </remarks>
internal static class Program
{
    /// <summary>Runs the fake.</summary>
    /// <param name="args">The arguments it was given.</param>
    /// <returns>The exit code.</returns>
    internal static int Main(string[] args)
    {
        if (args.Length > 0 && string.Equals(args[0], "mcp", StringComparison.Ordinal))
        {
            if (Environment.GetEnvironmentVariable("FLASHBROWSE_FAKE_MCP_SCRIPT") is { Length: > 0 } script)
            {
                return new FakeMcpScript(script).Run();
            }
            return new FakeMcpServer().Run();
        }
        return RunCli(args);
    }

    /// <summary>Removes the session record a close command names, as the native CLI does.</summary>
    /// <param name="args">The arguments the fake was given.</param>
    private static void DeleteSessionRecord(string[] args)
    {
        if (args.Length == 0 || !string.Equals(args[0], "close", StringComparison.Ordinal))
        {
            return;
        }
        int index = Array.IndexOf(args, "--session-id");
        if (index < 0 || index + 1 >= args.Length)
        {
            return;
        }
        string? root = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
        if (root is null)
        {
            string home = Environment.GetEnvironmentVariable("HOME") ?? ".";
            root = Path.Combine(home, ".cache");
        }
        string record = Path.Combine(root, "flashbrowse", "sessions", args[index + 1] + ".json");
        if (File.Exists(record))
        {
            File.Delete(record);
        }
    }

    /// <summary>
    /// Records one invocation beside the path a test names.
    /// </summary>
    /// <remarks>
    /// A case may run several fakes at once, so more than one process would be
    /// appending to one file. On a POSIX host an append is not atomic: with
    /// eight writers in a loop, one line in eight went missing. Each process
    /// therefore writes its own file, whose name carries the moment and the
    /// process id, and the reader orders those names, which keeps the sequence
    /// a caller sees.
    /// </remarks>
    /// <param name="path">The record path the test named.</param>
    /// <param name="line">The invocation, as one line.</param>
    private static void Record(string path, string line)
    {
        string name = string.Create(
            CultureInfo.InvariantCulture,
            $"{path}.{DateTime.UtcNow.Ticks:D19}-{Environment.ProcessId:D8}");
        File.WriteAllText(name, line + "\n");
    }

    /// <summary>Runs the fake CLI.</summary>
    /// <param name="args">The arguments it was given.</param>
    /// <returns>The exit code.</returns>
    private static int RunCli(string[] args)
    {
        if (Environment.GetEnvironmentVariable("FLASHBROWSE_FAKE_RECORD") is { Length: > 0 } record)
        {
            JsonObject entry = new()
            {
                ["argv"] = new JsonArray(args.Select(argument => (JsonNode?)JsonValue.Create(argument)).ToArray()),
                ["cwd"] = Directory.GetCurrentDirectory(),
                ["pid"] = Environment.ProcessId,
            };
            Record(record, entry.ToJsonString());
        }
        string mode = Environment.GetEnvironmentVariable("FLASHBROWSE_FAKE_MODE") ?? "record";
        if (mode == "record" && Environment.GetEnvironmentVariable("FLASHBROWSE_FAKE_DELETE_SESSION") == "1")
        {
            DeleteSessionRecord(args);
        }
        switch (mode)
        {
            case "raw":
                // Exactly the bytes case C11 asks for: a trailing space, then an
                // empty line, so any trimming or splitting shows.
                Console.Out.Write("flashbrowse 1.13.0 \n\n");
                Console.Out.Flush();
                return 0;
            case "fail":
                Console.Error.Write(Environment.GetEnvironmentVariable("FLASHBROWSE_FAKE_STDERR") ?? "boom");
                Console.Error.Flush();
                return int.Parse(
                    Environment.GetEnvironmentVariable("FLASHBROWSE_FAKE_EXIT") ?? "3",
                    CultureInfo.InvariantCulture);
            case "flood":
                long bytes = long.Parse(
                    Environment.GetEnvironmentVariable("FLASHBROWSE_FAKE_BYTES") ?? "8388608",
                    CultureInfo.InvariantCulture);
                byte[] block = Encoding.ASCII.GetBytes(new string('x', 64 << 10));
                using (Stream stdout = Console.OpenStandardOutput())
                {
                    for (long written = 0; written < bytes; written += block.Length)
                    {
                        stdout.Write(block, 0, (int)Math.Min(block.Length, bytes - written));
                    }
                    stdout.Flush();
                }
                return 0;
            case "exit":
                return int.Parse(
                    Environment.GetEnvironmentVariable("FLASHBROWSE_FAKE_EXIT") ?? "0",
                    CultureInfo.InvariantCulture);
            case "stderrflood":
                long stderrBytes = long.Parse(
                    Environment.GetEnvironmentVariable("FLASHBROWSE_FAKE_BYTES") ?? "262144",
                    CultureInfo.InvariantCulture);
                byte[] noise = Encoding.ASCII.GetBytes(new string('e', 4096));
                using (Stream error = Console.OpenStandardError())
                {
                    for (long written = 0; written < stderrBytes; written += noise.Length)
                    {
                        error.Write(noise, 0, (int)Math.Min(noise.Length, stderrBytes - written));
                    }
                    error.Flush();
                }
                return int.Parse(
                    Environment.GetEnvironmentVariable("FLASHBROWSE_FAKE_EXIT") ?? "3",
                    CultureInfo.InvariantCulture);
            case "spew":
                long exact = long.Parse(
                    Environment.GetEnvironmentVariable("FLASHBROWSE_FAKE_BYTES") ?? "1024",
                    CultureInfo.InvariantCulture);
                using (Stream stdout = Console.OpenStandardOutput())
                {
                    byte[] chunk = Encoding.ASCII.GetBytes(new string('s', 1024));
                    for (long written = 0; written < exact; written += chunk.Length)
                    {
                        stdout.Write(chunk, 0, (int)Math.Min(chunk.Length, exact - written));
                    }
                    stdout.Flush();
                }
                return 0;
            case "unicode":
                Console.Out.Write("h\u00e9llo \u4e16\u754c \ud83d\ude00\n");
                Console.Out.Flush();
                return 0;
            case "ignoreterm":
                // A child that refuses SIGTERM, so only a kill can end it.
                using (System.Runtime.InteropServices.PosixSignalRegistration.Create(
                    System.Runtime.InteropServices.PosixSignal.SIGTERM,
                    context => context.Cancel = true))
                {
                    Thread.Sleep(Timeout.Infinite);
                }
                return 0;
            case "hang":
                Thread.Sleep(Timeout.Infinite);
                return 0;
            case "spawnchild":
                // A command that leaves a descendant behind unless the whole
                // tree is stopped, the way a browser outlives a killed CLI.
                using (System.Diagnostics.Process child = System.Diagnostics.Process.Start(
                    new System.Diagnostics.ProcessStartInfo("sleep")
                    {
                        ArgumentList = { "60" },
                        UseShellExecute = false,
                    })!)
                {
                    if (Environment.GetEnvironmentVariable("FLASHBROWSE_FAKE_CHILD_RECORD") is { Length: > 0 } childRecord)
                    {
                        File.WriteAllText(childRecord, child.Id.ToString(CultureInfo.InvariantCulture));
                    }
                    Thread.Sleep(Timeout.Infinite);
                }
                return 0;
            default:
                JsonArray arguments = new(args.Select(argument => (JsonNode?)JsonValue.Create(argument)).ToArray());
                Console.Out.Write(arguments.ToJsonString());
                Console.Out.Flush();
                return 0;
        }
    }
}
