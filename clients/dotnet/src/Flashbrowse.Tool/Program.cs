using System.Diagnostics;
using System.Runtime.InteropServices;
using Flashbrowse;

namespace Flashbrowse.Tool;

/// <summary>
/// The <c>flashbrowse-dotnet</c> command: a passthrough to the native CLI.
/// </summary>
/// <remarks>
/// It forwards its arguments unchanged, gives the child this process's own
/// standard streams, forwards the signals it receives, and exits with the
/// child's exit code. <c>update</c> without <c>--check</c> is refused, because
/// the client owns the binary it installed.
/// </remarks>
internal static class Program
{
    /// <summary>The subcommands the native CLI defines.</summary>
    private static readonly HashSet<string> Commands = new(StringComparer.Ordinal)
    {
        "mcp", "open", "act", "dump", "bench", "setup", "doctor", "stats", "update", "close",
    };

    /// <summary>The global flags that consume the following argument.</summary>
    private static readonly HashSet<string> ValueFlags = new(StringComparer.Ordinal)
    {
        "--engine", "--chrome-path", "--firefox-path", "--chrome-variant", "--resource-policy",
        "--stealth-profile", "--log-format", "--tree-format", "--wss-ca-file",
    };

    /// <summary>The explanation an update without a check prints.</summary>
    private const string UpdateHint =
        "a flashbrowse-dotnet installation manages the native binary itself, so `update` only checks the " +
        "release channel: pass --check, and upgrade the tool to move to a newer native release";

    /// <summary>Runs the passthrough and returns the exit code the process should use.</summary>
    /// <param name="args">The arguments this command was given.</param>
    /// <param name="stderr">Where this command reports its own failures.</param>
    /// <returns>The child's exit code, or 1 when the command could not run.</returns>
    internal static int Run(string[] args, TextWriter stderr)
    {
        if (IsUpdateCommand(args) && !RequestsHelp(args) && !args.Contains("--check", StringComparer.Ordinal))
        {
            stderr.WriteLine("flashbrowse: " + UpdateHint);
            return 1;
        }
        FlashbrowseClient client = new();
        ChildProcess child;
        try
        {
            child = client.Spawn(args, new SpawnOptions { Inherit = true });
        }
        catch (FlashbrowseException error)
        {
            stderr.WriteLine("flashbrowse: " + error.Message);
            return 1;
        }
        using PosixSignalRegistration? terminateRegistration = OperatingSystem.IsWindows()
            ? null
            : PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
            {
                context.Cancel = true;
                child.Terminate();
            });
        using PosixSignalRegistration? interruptRegistration = OperatingSystem.IsWindows()
            ? null
            : PosixSignalRegistration.Create(PosixSignal.SIGINT, context =>
            {
                context.Cancel = true;
                child.Terminate();
            });
        ConsoleCancelEventHandler cancelHandler = (_, _) => child.Terminate();
        Console.CancelKeyPress += cancelHandler;
        try
        {
            int code;
            try
            {
                code = child.WaitForExitAsync().GetAwaiter().GetResult();
            }
            catch (InvalidOperationException error)
            {
                stderr.WriteLine("flashbrowse: " + error.Message);
                return 1;
            }
            return code;
        }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
        }
    }

    /// <summary>Runs the command and returns the process exit code.</summary>
    /// <param name="args">The arguments this command was given.</param>
    /// <returns>The exit code.</returns>
    private static int Main(string[] args) => Run(args, Console.Error);

    /// <summary>Reports whether the command word of these arguments is <c>update</c>.</summary>
    /// <param name="args">The arguments.</param>
    /// <returns><see langword="true"/> when the command is <c>update</c>.</returns>
    private static bool IsUpdateCommand(string[] args)
    {
        for (int index = 0; index < args.Length; index++)
        {
            string argument = args[index];
            if (Commands.Contains(argument))
            {
                return string.Equals(argument, "update", StringComparison.Ordinal);
            }
            if (ValueFlags.Contains(argument))
            {
                index++;
                continue;
            }
            if (argument.Length == 0 || argument[0] != '-')
            {
                return false;
            }
        }
        return false;
    }

    /// <summary>Reports whether the arguments ask the CLI for its help, which is forwarded.</summary>
    /// <param name="args">The arguments.</param>
    /// <returns><see langword="true"/> when help is requested.</returns>
    private static bool RequestsHelp(string[] args) =>
        args.Contains("--help", StringComparer.Ordinal) || args.Contains("-h", StringComparer.Ordinal);
}
