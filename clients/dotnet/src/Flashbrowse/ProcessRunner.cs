using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text;

namespace Flashbrowse;

/// <summary>
/// A running flashbrowse command whose standard streams are pipes the caller
/// owns, or this process's own streams.
/// </summary>
public sealed class ChildProcess : IAsyncDisposable
{
    private readonly Process _process;

    /// <summary>Initializes a new instance of the <see cref="ChildProcess"/> class.</summary>
    /// <param name="process">The started child.</param>
    /// <param name="argv">The arguments it was given, without the executable's path.</param>
    /// <param name="executable">The executable that was started.</param>
    /// <param name="inherit">Whether the child shares this process's own standard streams.</param>
    internal ChildProcess(Process process, IReadOnlyList<string> argv, string executable, bool inherit)
    {
        _process = process;
        Arguments = argv;
        ExecutablePath = executable;
        Inherited = inherit;
    }

    /// <summary>Gets the arguments the child was given, without its executable's path.</summary>
    public IReadOnlyList<string> Arguments { get; }

    /// <summary>Gets the executable the child runs.</summary>
    public string ExecutablePath { get; }

    /// <summary>Gets the child's process id.</summary>
    public int Pid => _process.Id;

    /// <summary>
    /// Gets the child's standard input, or <see langword="null"/> when the child
    /// shares this process's own streams or has already exited.
    /// </summary>
    public Stream? StandardInput => StreamOf(() => _process.StandardInput.BaseStream);

    /// <summary>
    /// Gets the child's standard output, or <see langword="null"/> when the child
    /// shares this process's own streams or has already exited.
    /// </summary>
    public Stream? StandardOutput => StreamOf(() => _process.StandardOutput.BaseStream);

    /// <summary>
    /// Gets the child's standard error, or <see langword="null"/> when the child
    /// shares this process's own streams or has already exited.
    /// </summary>
    public Stream? StandardError => StreamOf(() => _process.StandardError.BaseStream);

    /// <summary>Gets a value indicating whether the child shares this process's own standard streams.</summary>
    public bool Inherited { get; }

    /// <summary>Gets the child's exit code once it has exited, or <see langword="null"/> while it runs.</summary>
    public int? ExitCode
    {
        get
        {
            try
            {
                return _process.HasExited ? _process.ExitCode : null;
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }
    }

    /// <summary>Waits for the child to exit.</summary>
    /// <param name="cancellationToken">Stops waiting; it does not stop the child.</param>
    /// <returns>The child's exit code.</returns>
    public async Task<int> WaitForExitAsync(CancellationToken cancellationToken = default)
    {
        await _process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        return _process.ExitCode;
    }

    /// <summary>
    /// Asks the child to stop: <c>SIGTERM</c> where the platform has signals, and
    /// an immediate kill on Windows, which has none.
    /// </summary>
    public void Terminate() => ProcessSignals.Terminate(_process);

    /// <summary>Ends the child and everything it started, immediately.</summary>
    public void Kill() => ProcessSignals.ForceKill(_process);

    /// <summary>Releases this object; a child it did not start detached keeps running.</summary>
    /// <returns>A completed task.</returns>
    public ValueTask DisposeAsync()
    {
        _process.Dispose();
        return ValueTask.CompletedTask;
    }

    /// <summary>Returns a stream, or <see langword="null"/> when the child has no pipes.</summary>
    /// <param name="open">Opens the stream.</param>
    /// <returns>The stream, or <see langword="null"/>.</returns>
    private Stream? StreamOf(Func<Stream> open)
    {
        if (Inherited)
        {
            return null;
        }
        try
        {
            return open();
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }
}

/// <summary>Sends the signals the platforms share a name for.</summary>
internal static class ProcessSignals
{
    /// <summary><c>SIGTERM</c>.</summary>
    internal const int TerminateSignal = 15;

    /// <summary><c>SIGKILL</c>.</summary>
    internal const int KillSignal = 9;

    /// <summary>Asks a child, and every process under it, to stop.</summary>
    /// <param name="process">The child to stop.</param>
    internal static void Terminate(Process process)
    {
        if (OperatingSystem.IsWindows())
        {
            KillTree(process);
            return;
        }
        SignalTree(process, TerminateSignal);
    }

    /// <summary>Ends a child, and every process under it, immediately.</summary>
    /// <param name="process">The child to end.</param>
    internal static void ForceKill(Process process)
    {
        if (OperatingSystem.IsWindows())
        {
            KillTree(process);
            return;
        }
        SignalTree(process, KillSignal);
    }

    /// <summary>Ends a child through the runtime, descendants included.</summary>
    /// <param name="process">The child to end.</param>
    private static void KillTree(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Already gone, which is what the caller asked for.
        }
    }

    /// <summary>
    /// Signals a child's descendants, then the child.
    /// </summary>
    /// <remarks>
    /// POSIX has no <c>Kill(entireProcessTree)</c> here, and .NET's process
    /// start cannot put the child in its own group, so the tree is walked from
    /// the host's own process table. Without this a timed-out <c>open</c> would
    /// leave the browser it started running.
    /// </remarks>
    /// <param name="process">The child.</param>
    /// <param name="signal">The signal to send.</param>
    private static void SignalTree(Process process, int signal)
    {
        int pid;
        try
        {
            pid = process.Id;
        }
        catch (InvalidOperationException)
        {
            return;
        }
        foreach (int descendant in Descendants(pid))
        {
            _ = SignalQuietly(descendant, signal);
        }
        _ = SignalQuietly(pid, signal);
    }

    /// <summary>Sends a signal, ignoring a process that has already gone.</summary>
    /// <param name="pid">The process id.</param>
    /// <param name="signal">The signal to send.</param>
    /// <returns>0 when the signal was delivered.</returns>
    private static int SignalQuietly(int pid, int signal)
    {
        try
        {
            return Signal(pid, signal);
        }
        catch (DllNotFoundException)
        {
            return -1;
        }
        catch (EntryPointNotFoundException)
        {
            return -1;
        }
    }

    /// <summary>Returns every process below one, breadth first.</summary>
    /// <param name="pid">The process to start from.</param>
    /// <returns>The descendants' ids.</returns>
    private static List<int> Descendants(int pid)
    {
        Dictionary<int, int> parents = ParentMap();
        List<int> found = new();
        HashSet<int> level = new() { pid };
        while (level.Count > 0)
        {
            HashSet<int> next = new();
            foreach (KeyValuePair<int, int> entry in parents)
            {
                if (level.Contains(entry.Value) && entry.Key != pid && !found.Contains(entry.Key))
                {
                    next.Add(entry.Key);
                }
            }
            found.AddRange(next);
            level = next;
        }
        return found;
    }

    /// <summary>Reads every process's parent, from the host's own process table.</summary>
    /// <returns>A map from a process id to its parent's.</returns>
    private static Dictionary<int, int> ParentMap()
    {
        Dictionary<int, int> parents = new();
        if (OperatingSystem.IsLinux())
        {
            foreach (string directory in Directory.EnumerateDirectories("/proc"))
            {
                if (!int.TryParse(Path.GetFileName(directory), out int child))
                {
                    continue;
                }
                string text;
                try
                {
                    text = File.ReadAllText(Path.Combine(directory, "stat"));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    continue;
                }
                // "pid (comm) state ppid ...": comm may hold spaces, so the
                // fields are counted from the last closing parenthesis.
                int close = text.LastIndexOf(')');
                if (close < 0)
                {
                    continue;
                }
                string[] fields = text[(close + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (fields.Length >= 2 && int.TryParse(fields[1], out int parent))
                {
                    parents[child] = parent;
                }
            }
            return parents;
        }
        foreach (string line in PsTable())
        {
            string[] fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length >= 2 && int.TryParse(fields[0], out int child) && int.TryParse(fields[1], out int parent))
            {
                parents[child] = parent;
            }
        }
        return parents;
    }

    /// <summary>Reads a <c>pid ppid</c> table from <c>ps</c>, for a host without <c>/proc</c>.</summary>
    /// <returns>The table's lines.</returns>
    private static string[] PsTable()
    {
        try
        {
            using Process ps = new()
            {
                StartInfo = new ProcessStartInfo("ps")
                {
                    ArgumentList = { "-A", "-o", "pid=,ppid=" },
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                },
            };
            if (!ps.Start())
            {
                return Array.Empty<string>();
            }
            string output = ps.StandardOutput.ReadToEnd();
            ps.WaitForExit(2000);
            return output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return Array.Empty<string>();
        }
    }

    /// <summary>Delivers a signal to a process.</summary>
    /// <param name="pid">The process id.</param>
    /// <param name="signal">The signal number.</param>
    /// <returns>0 when the signal was delivered.</returns>
    [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static extern int Signal(int pid, int signal);
}

/// <summary>Records that a stream passed its limit, across two threads, and lets a waiter observe it.</summary>
internal sealed class OverflowFlag
{
    private readonly TaskCompletionSource<bool> _signal = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Gets a value indicating whether the limit was passed.</summary>
    internal bool IsSet => _signal.Task.IsCompleted;

    /// <summary>Gets a task that completes when the limit is passed.</summary>
    internal Task Signal => _signal.Task;

    /// <summary>Notes that the limit was passed.</summary>
    internal void Raise() => _signal.TrySetResult(true);
}

/// <summary>Keeps the last few kilobytes of a stream, because stderr is reported rather than returned.</summary>
[SuppressMessage(
    "Design",
    "CA1001:Types that own disposable fields should be disposable",
    Justification = "The field is a MemoryStream over managed memory, so it owns no unmanaged resource; the instance lives for exactly one command and its text is read before the command returns.")]
internal sealed class StderrTail
{
    private readonly int _capacity;

    private readonly MemoryStream _buffer = new();

    private readonly object _gate = new();

    private long _total;

    /// <summary>Initializes a new instance of the <see cref="StderrTail"/> class.</summary>
    /// <param name="capacity">The most bytes to keep.</param>
    internal StderrTail(int capacity)
    {
        _capacity = capacity;
    }

    /// <summary>Adds what a child wrote.</summary>
    /// <param name="chunk">The bytes to add.</param>
    internal void Add(ReadOnlySpan<byte> chunk)
    {
        lock (_gate)
        {
            _total += chunk.Length;
            _buffer.Write(chunk);
            if (_buffer.Length > _capacity * 2L)
            {
                byte[] current = _buffer.ToArray();
                _buffer.SetLength(0);
                _buffer.Write(current, (int)(current.Length - _capacity), _capacity);
            }
        }
    }

    /// <summary>Returns the excerpt, marked when earlier output was dropped.</summary>
    /// <returns>The tail of the stream.</returns>
    internal string Text()
    {
        lock (_gate)
        {
            byte[] current = _buffer.ToArray();
            bool truncated = _total > current.Length;
            if (current.Length > _capacity)
            {
                current = current[(current.Length - _capacity)..];
                truncated = true;
            }
            string text = Encoding.UTF8.GetString(current);
            return truncated ? "[stderr excerpt truncated]\n" + text : text;
        }
    }
}

/// <summary>Runs one command and reports what happened.</summary>
internal static class ProcessRunner
{
    /// <summary>How much of a child's stderr an error carries.</summary>
    internal const int StderrExcerptBytes = 4000;

    /// <summary>The task a wait uses when nothing can end it.</summary>
    private static readonly TaskCompletionSource NeverSource = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>How long a child has to exit after <c>SIGTERM</c> before <c>SIGKILL</c>.</summary>
    internal static readonly TimeSpan KillGrace = TimeSpan.FromMilliseconds(250);

    /// <summary>How long to wait for the readers once the child is gone.</summary>
    internal static readonly TimeSpan DrainWait = TimeSpan.FromSeconds(5);

    /// <summary>Starts one command with piped standard streams, or inherited ones.</summary>
    /// <param name="executable">The executable to run.</param>
    /// <param name="argv">The full argument list.</param>
    /// <param name="workingDirectory">The child's working directory.</param>
    /// <param name="environment">The child's whole environment.</param>
    /// <param name="inherit">Shares this process's standard streams instead of pipes.</param>
    /// <returns>The started child.</returns>
    /// <exception cref="InvalidOperationException">The executable could not be started.</exception>
    internal static ChildProcess Start(
        string executable,
        IReadOnlyList<string> argv,
        string workingDirectory,
        ClientEnvironment environment,
        bool inherit)
    {
        ProcessStartInfo startInfo = BuildStartInfo(executable, argv, workingDirectory, environment, inherit);
        Process process = new() { StartInfo = startInfo };
        if (!process.Start())
        {
            process.Dispose();
            throw new InvalidOperationException($"could not start the flashbrowse executable {executable}");
        }
        return new ChildProcess(process, argv, executable, inherit);
    }

    /// <summary>
    /// Runs one command to its end and returns its standard output exactly as the
    /// binary wrote it, without trimming or parsing.
    /// </summary>
    /// <param name="executable">The executable to run.</param>
    /// <param name="argv">The full argument list.</param>
    /// <param name="workingDirectory">The child's working directory.</param>
    /// <param name="environment">The child's whole environment.</param>
    /// <param name="options">The command's limits.</param>
    /// <param name="cancellationToken">Ends the command.</param>
    /// <returns>The child's standard output.</returns>
    /// <exception cref="CommandTimeoutException">The command ran past its timeout.</exception>
    /// <exception cref="OutputLimitException">The command wrote past its output limit.</exception>
    /// <exception cref="FlashbrowseException">The command failed, was signalled, or was cancelled.</exception>
    internal static async Task<string> RunAsync(
        string executable,
        IReadOnlyList<string> argv,
        string workingDirectory,
        ClientEnvironment environment,
        RunOptions options,
        CancellationToken cancellationToken)
    {
        int limit = options.MaxOutputBytes ?? RunOptions.Defaults.MaxOutputBytes;
        if (limit <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options), options.MaxOutputBytes, "MaxOutputBytes must be positive");
        }

        using Process process = new()
        {
            StartInfo = BuildStartInfo(executable, argv, workingDirectory, environment, inherit: false),
        };
        try
        {
            process.Start();
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            throw Failures.Start(executable, argv, error);
        }

        MemoryStream output = new();
        StderrTail stderr = new(StderrExcerptBytes);
        OverflowFlag overflowed = new();
        Task stdoutReader = DrainAsync(process.StandardOutput.BaseStream, limit, output, () => overflowed.Raise());
        Task stderrReader = DrainAsync(process.StandardError.BaseStream, int.MaxValue, null, null, stderr);
        Task waiting = process.WaitForExitAsync(CancellationToken.None);

        // Three things can end the wait before the child does: its timeout, the
        // caller's cancellation, and an output overflow. The last one matters
        // because the child blocks once its pipe fills and this client stops
        // draining it.
        Task timeoutTask = options.Timeout is { } timeout ? Task.Delay(timeout, CancellationToken.None) : Never();
        Task cancelTask = cancellationToken.CanBeCanceled
            ? Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken)
            : Never();
        Task first = await Task.WhenAny(waiting, timeoutTask, cancelTask, overflowed.Signal).ConfigureAwait(false);
        bool timedOut = false;
        int? stoppedWith = null;
        if (!ReferenceEquals(first, waiting))
        {
            timedOut = ReferenceEquals(first, timeoutTask);
            // The child is stopped first: a cancellation that threw here would
            // leave it running behind a closed pipe.
            stoppedWith = await StopAsync(process, waiting).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
        }

        // Both readers end on their own once the child has closed its streams.
        // Closing them here instead would drop whatever a fast child wrote.
        await FinishReadersAsync(stdoutReader, stderrReader).ConfigureAwait(false);

        string tail = stderr.Text();
        if (timedOut)
        {
            throw Failures.Timeout(executable, argv, options.Timeout, tail, stoppedWith);
        }
        if (overflowed.IsSet)
        {
            throw Failures.OutputLimit(executable, argv, limit, tail, stoppedWith);
        }
        if (cancellationToken.IsCancellationRequested)
        {
            throw Failures.Cancelled(executable, argv, tail, stoppedWith);
        }
        if (process.ExitCode != 0)
        {
            throw Failures.Exit(executable, argv, process.ExitCode, tail);
        }
        return Encoding.UTF8.GetString(output.ToArray());
    }

    /// <summary>Asks a child to stop, and ends it when it does not.</summary>
    /// <param name="process">The child.</param>
    /// <param name="waiting">The wait that completes when it is gone.</param>
    /// <returns>The signal that ended it, or <see langword="null"/> where the platform has none.</returns>
    internal static async Task<int?> StopAsync(Process process, Task waiting)
    {
        ProcessSignals.Terminate(process);
        Task grace = await Task.WhenAny(waiting, Task.Delay(KillGrace)).ConfigureAwait(false);
        if (ReferenceEquals(grace, waiting))
        {
            return OperatingSystem.IsWindows() ? null : ProcessSignals.TerminateSignal;
        }
        ProcessSignals.ForceKill(process);
        await waiting.ConfigureAwait(false);
        return OperatingSystem.IsWindows() ? null : ProcessSignals.KillSignal;
    }

    /// <summary>Returns a task that never completes, for the waits a caller did not ask for.</summary>
    /// <returns>The task.</returns>
    private static Task Never() => NeverSource.Task;

    /// <summary>Waits for the readers to end, which they do when the child closes its streams.</summary>
    /// <param name="readers">The reading tasks.</param>
    /// <returns>A task that completes when they end.</returns>
    private static async Task FinishReadersAsync(params Task[] readers)
    {
        Task all = Task.WhenAll(readers);
        Task finished = await Task.WhenAny(all, Task.Delay(DrainWait)).ConfigureAwait(false);
        if (ReferenceEquals(finished, all))
        {
            await all.ConfigureAwait(false);
        }
    }

    /// <summary>Reads a stream into a sink, stopping the read once it passes a limit.</summary>
    /// <param name="source">The stream to read.</param>
    /// <param name="limit">The most bytes to keep.</param>
    /// <param name="sink">Where the bytes go, when they are kept.</param>
    /// <param name="overflow">Called when the stream passes the limit.</param>
    /// <param name="tail">Where the last bytes go, when only a tail is kept.</param>
    /// <returns>A task that completes when the stream ends.</returns>
    private static async Task DrainAsync(
        Stream source,
        int limit,
        MemoryStream? sink,
        Action? overflow,
        StderrTail? tail = null)
    {
        byte[] buffer = new byte[64 << 10];
        long written = 0;
        try
        {
            while (true)
            {
                int read = await source.ReadAsync(buffer).ConfigureAwait(false);
                if (read == 0)
                {
                    return;
                }
                if (tail is not null)
                {
                    tail.Add(buffer.AsSpan(0, read));
                }
                if (written + read > limit)
                {
                    int remaining = (int)Math.Max(0, limit - written);
                    if (remaining > 0)
                    {
                        sink?.Write(buffer, 0, remaining);
                    }
                    overflow?.Invoke();
                    return;
                }
                written += read;
                sink?.Write(buffer, 0, read);
            }
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // The child closed the pipe, or this client closed it on purpose.
        }
    }

    /// <summary>Builds the start settings of a child.</summary>
    /// <param name="executable">The executable to run.</param>
    /// <param name="argv">The full argument list.</param>
    /// <param name="workingDirectory">The child's working directory.</param>
    /// <param name="environment">The child's whole environment.</param>
    /// <param name="inherit">Shares this process's standard streams instead of pipes.</param>
    /// <returns>The start settings.</returns>
    private static ProcessStartInfo BuildStartInfo(
        string executable,
        IReadOnlyList<string> argv,
        string workingDirectory,
        ClientEnvironment environment,
        bool inherit)
    {
        ProcessStartInfo startInfo = new(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory,
            RedirectStandardInput = !inherit,
            RedirectStandardOutput = !inherit,
            RedirectStandardError = !inherit,
        };
        foreach (string argument in argv)
        {
            startInfo.ArgumentList.Add(argument);
        }
        startInfo.Environment.Clear();
        foreach (string entry in environment.ToList())
        {
            int separator = entry.IndexOf('=');
            startInfo.Environment[entry[..separator]] = entry[(separator + 1)..];
        }
        return startInfo;
    }
}

/// <summary>Builds the exceptions a failed command reports, with its context attached.</summary>
internal static class Failures
{
    /// <summary>Reports a child that could not be started.</summary>
    /// <param name="executable">The executable the client tried to run.</param>
    /// <param name="argv">The arguments it was given.</param>
    /// <param name="error">Why it could not start.</param>
    /// <returns>The exception to throw.</returns>
    internal static FlashbrowseException Start(string executable, IReadOnlyList<string> argv, Exception error)
    {
        return new FlashbrowseException(
            $"could not start the flashbrowse executable {executable}: {error.Message}", error)
        {
            Command = argv,
            BinaryPath = executable,
            StderrTail = error.Message,
        };
    }

    /// <summary>Reports a command that ran past its timeout.</summary>
    /// <param name="executable">The executable.</param>
    /// <param name="argv">The arguments.</param>
    /// <param name="timeout">The timeout it passed.</param>
    /// <param name="stderr">The tail of its standard error.</param>
    /// <returns>The exception to throw.</returns>
    /// <param name="signal">The signal that ended the child, where the platform has one.</param>
    /// <returns>The exception to throw.</returns>
    internal static CommandTimeoutException Timeout(
        string executable,
        IReadOnlyList<string> argv,
        TimeSpan? timeout,
        string stderr,
        int? signal)
    {
        return new CommandTimeoutException(
            $"flashbrowse {string.Join(' ', argv)} did not finish within {timeout}")
        {
            Command = argv,
            BinaryPath = executable,
            StderrTail = stderr,
            Signal = signal,
        };
    }

    /// <summary>Reports a command that wrote past its output limit.</summary>
    /// <param name="executable">The executable.</param>
    /// <param name="argv">The arguments.</param>
    /// <param name="limit">The limit it passed.</param>
    /// <param name="stderr">The tail of its standard error.</param>
    /// <param name="signal">The signal that ended the child, where the platform has one.</param>
    /// <returns>The exception to throw.</returns>
    internal static OutputLimitException OutputLimit(
        string executable,
        IReadOnlyList<string> argv,
        int limit,
        string stderr,
        int? signal)
    {
        return new OutputLimitException($"flashbrowse stdout exceeded the {limit} byte output limit")
        {
            Command = argv,
            BinaryPath = executable,
            StderrTail = stderr,
            Signal = signal,
        };
    }

    /// <summary>Reports a command whose caller cancelled it.</summary>
    /// <param name="executable">The executable.</param>
    /// <param name="argv">The arguments.</param>
    /// <param name="stderr">The tail of its standard error.</param>
    /// <param name="signal">The signal that ended the child, where the platform has one.</param>
    /// <returns>The exception to throw.</returns>
    internal static FlashbrowseException Cancelled(
        string executable,
        IReadOnlyList<string> argv,
        string stderr,
        int? signal)
    {
        return new FlashbrowseException($"flashbrowse {string.Join(' ', argv)} was cancelled")
        {
            Command = argv,
            BinaryPath = executable,
            StderrTail = stderr,
            Signal = signal,
        };
    }

    /// <summary>Reports a command that exited non-zero or was signalled.</summary>
    /// <param name="executable">The executable.</param>
    /// <param name="argv">The arguments.</param>
    /// <param name="exitCode">The code the child exited with.</param>
    /// <param name="stderr">The tail of its standard error.</param>
    /// <returns>The exception to throw.</returns>
    internal static FlashbrowseException Exit(string executable, IReadOnlyList<string> argv, int exitCode, string stderr)
    {
        // The runtime reports a signalled child as 128 + the signal and offers
        // no wait status, so 137 could be a kill or an ordinary exit. The code
        // is reported exactly as the platform gives it rather than guessed at.
        return new FlashbrowseException($"flashbrowse exited with code {exitCode}")
        {
            Command = argv,
            BinaryPath = executable,
            ExitCode = exitCode,
            StderrTail = stderr,
        };
    }
}
