using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using SdkClientOptions = ModelContextProtocol.Client.McpClientOptions;

namespace Flashbrowse;

/// <summary>
/// Runs the flashbrowse command line and its MCP server for one executable, one
/// environment, and one directory.
/// </summary>
/// <remarks>
/// <para>
/// A client is safe to share between concurrent commands. Every method that can
/// block takes a <see cref="CancellationToken"/>, and cancelling it ends the
/// command it is blocking on.
/// </para>
/// <para>
/// Resolution happens per command, in this order: the configured executable or
/// <c>FLASHBROWSE_BIN</c>; the managed copy in the cache, re-hashed against the
/// pin; <c>flashbrowse</c> on <c>PATH</c>, refusing an npm JavaScript shim; and
/// finally the pinned archive, downloaded, verified, and installed.
/// </para>
/// </remarks>
public sealed class FlashbrowseClient
{
    private readonly Resolver _resolver;

    /// <summary>Initializes a new instance of the <see cref="FlashbrowseClient"/> class.</summary>
    /// <param name="options">The client's options, or <see langword="null"/> for the defaults.</param>
    public FlashbrowseClient(FlashbrowseOptions? options = null)
    {
        Options = options ?? new FlashbrowseOptions();
        _resolver = new Resolver(Options);
    }

    /// <summary>Gets the options this client was built with.</summary>
    public FlashbrowseOptions Options { get; }

    /// <summary>Gets the native release this client drives.</summary>
    public Pin Pin => _resolver.Pin;

    /// <summary>Gets the resolver behind this client, which tests configure.</summary>
    internal Resolver Resolver => _resolver;

    /// <summary>Returns the executable a command would run, installing the pinned archive when nothing is installed.</summary>
    /// <param name="cancellationToken">Ends the resolution, including its download.</param>
    /// <returns>The executable's path.</returns>
    public Task<string> ResolveBinaryAsync(CancellationToken cancellationToken = default) =>
        _resolver.ResolveAsync(cancellationToken);

    /// <summary>Downloads, verifies, and installs the pinned native release, and returns its executable.</summary>
    /// <param name="cancellationToken">Ends the download.</param>
    /// <returns>The installed executable's path.</returns>
    public Task<string> EnsureBinaryAsync(CancellationToken cancellationToken = default) =>
        _resolver.InstallAsync(cancellationToken);

    /// <summary>
    /// Runs one CLI command and returns its standard output exactly as the binary
    /// wrote it, without trimming or parsing.
    /// </summary>
    /// <param name="arguments">The command and its arguments, such as <c>open example.com</c>.</param>
    /// <param name="options">The command's limits, or <see langword="null"/> for the defaults.</param>
    /// <param name="cancellationToken">Ends the command.</param>
    /// <returns>The command's standard output.</returns>
    public async Task<string> RunAsync(
        IReadOnlyList<string> arguments,
        RunOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        return await ExecuteAsync(arguments, options ?? new RunOptions(), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Starts one CLI command and returns it with piped standard streams.
    /// </summary>
    /// <param name="arguments">The command and its arguments.</param>
    /// <param name="options">The spawn's settings, or <see langword="null"/> for the defaults.</param>
    /// <param name="cancellationToken">Ends the resolution that precedes the spawn.</param>
    /// <returns>The running child.</returns>
    public async Task<ChildProcess> SpawnAsync(
        IReadOnlyList<string> arguments,
        SpawnOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        SpawnOptions settings = options ?? new SpawnOptions();
        (string executable, List<string> argv) = await PrepareAsync(arguments, cancellationToken)
            .ConfigureAwait(false);
        string cwd = settings.WorkingDirectory ?? _resolver.WorkDirectory();
        ClientEnvironment environment = _resolver.Environment.With(settings.Environment);
        try
        {
            return ProcessRunner.Start(executable, argv, cwd, environment, settings.Inherit);
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            throw Failures.Start(executable, argv, error);
        }
    }

    /// <summary>Starts one CLI command and returns it with piped standard streams.</summary>
    /// <param name="arguments">The command and its arguments.</param>
    /// <param name="options">The spawn's settings, or <see langword="null"/> for the defaults.</param>
    /// <returns>The running child.</returns>
    public ChildProcess Spawn(IReadOnlyList<string> arguments, SpawnOptions? options = null) =>
        SpawnAsync(arguments, options).GetAwaiter().GetResult();

    /// <summary>Opens a URL and returns the rendered accessibility tree.</summary>
    /// <param name="url">The URL to open; its scheme may be omitted.</param>
    /// <param name="options">The command's options, or <see langword="null"/> for the defaults.</param>
    /// <param name="cancellationToken">Ends the command.</param>
    /// <returns>The rendered tree.</returns>
    /// <exception cref="SessionException">The session id is already open, or its record cannot be read.</exception>
    public async Task<string> OpenAsync(
        string url,
        OpenOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(url);
        OpenOptions settings = options ?? new OpenOptions();
        List<string> arguments = Arguments.Open(url, settings);
        if (!settings.SessionId.TryGet(out string? sessionId) || string.IsNullOrEmpty(sessionId))
        {
            return await ExecuteAsync(arguments, settings.ProcessSettings(), cancellationToken)
                .ConfigureAwait(false);
        }
        string? path = SessionPath(sessionId, settings.Environment, settings.WorkingDirectory);
        if (path is null)
        {
            return await ExecuteAsync(arguments, settings.ProcessSettings(), cancellationToken)
                .ConfigureAwait(false);
        }
        string? previous = Sessions.Reservation(path);
        if (string.Equals(previous, "opening", StringComparison.Ordinal))
        {
            throw new SessionException($"session \"{sessionId}\" is already opening in this process");
        }
        Sessions.Reserve(path, "opening");
        SessionLock? held = null;
        try
        {
            held = SessionLock.Acquire(path);
            SessionRecord? record = Sessions.ReadRecord(path);
            if (Sessions.RecordLive(record))
            {
                RestoreReservation(path, previous);
                throw new SessionException(string.Equals(previous, "open", StringComparison.Ordinal)
                    ? $"session \"{sessionId}\" is already open in this process"
                    : $"session \"{sessionId}\" already exists. Close it before opening it again");
            }
        }
        catch (SessionException)
        {
            // A record that cannot be read and a lock another process holds both
            // arrive here, and both must leave the id exactly as they found it:
            // the reservation is still "opening" until this handler restores it.
            held?.Dispose();
            RestoreReservation(path, previous);
            throw;
        }
        try
        {
            string output = await ExecuteAsync(arguments, settings.ProcessSettings(), cancellationToken)
                .ConfigureAwait(false);
            Sessions.Reserve(path, "open");
            return output;
        }
        catch (Exception)
        {
            // Close the attached tab first, while the endpoint still answers,
            // then remove the record. Both are best effort: the error being
            // reported is the one that failed the open.
            await TryCloseAsync(path, TimeSpan.FromSeconds(1)).ConfigureAwait(false);
            try
            {
                await ExecuteAsync(
                    Arguments.Close(sessionId!),
                    new RunOptions { Timeout = TimeSpan.FromSeconds(1), MaxOutputBytes = 4096 },
                    CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception cleanup) when (cleanup is FlashbrowseException)
            {
                // The open's own failure is what the caller is told about.
            }
            if (Sessions.RecordExists(path))
            {
                Sessions.Reserve(path, "open");
            }
            else
            {
                RestoreReservation(path, previous);
            }
            throw;
        }
        finally
        {
            held?.Dispose();
        }
    }

    /// <summary>Performs one action in a persistent session and returns the refreshed tree.</summary>
    /// <param name="actionId">The action id, as the tree renders it.</param>
    /// <param name="options">The command's options; its session id is required.</param>
    /// <param name="cancellationToken">Ends the command.</param>
    /// <returns>The refreshed tree.</returns>
    public async Task<string> ActAsync(
        int actionId,
        ActOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrEmpty(options.SessionId))
        {
            throw new ArgumentException("act requires a session id", nameof(options));
        }
        return await ExecuteAsync(Arguments.Act(actionId, options), options.ProcessSettings(), cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Extracts one of the representations the CLI publishes for a URL.</summary>
    /// <param name="url">The URL to extract from.</param>
    /// <param name="options">The command's options, or <see langword="null"/> for the defaults.</param>
    /// <param name="cancellationToken">Ends the command.</param>
    /// <returns>The extraction.</returns>
    public async Task<string> DumpAsync(
        string url,
        DumpOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(url);
        DumpOptions settings = options ?? new DumpOptions();
        return await ExecuteAsync(Arguments.Dump(url, settings), settings.ProcessSettings(), cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Runs the token and latency benchmark against the given URLs.</summary>
    /// <param name="urls">The URLs to benchmark; none benchmarks the CLI's default.</param>
    /// <param name="options">The command's options, or <see langword="null"/> for the defaults.</param>
    /// <param name="cancellationToken">Ends the command.</param>
    /// <returns>The benchmark report.</returns>
    public async Task<string> BenchAsync(
        IReadOnlyList<string>? urls = null,
        BenchOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        BenchOptions settings = options ?? new BenchOptions();
        return await ExecuteAsync(
            Arguments.Bench(urls ?? Array.Empty<string>(), settings), settings, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Downloads a managed Chrome for Testing.</summary>
    /// <param name="options">The command's options, or <see langword="null"/> for the defaults.</param>
    /// <param name="cancellationToken">Ends the command.</param>
    /// <returns>The command's output.</returns>
    public async Task<string> SetupAsync(SetupOptions? options = null, CancellationToken cancellationToken = default)
    {
        SetupOptions settings = options ?? new SetupOptions();
        return await ExecuteAsync(Arguments.Setup(settings), settings, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Diagnoses the environment.</summary>
    /// <param name="options">The command's options, or <see langword="null"/> for the defaults.</param>
    /// <param name="cancellationToken">Ends the command.</param>
    /// <returns>The report.</returns>
    public async Task<string> DoctorAsync(DoctorOptions? options = null, CancellationToken cancellationToken = default)
    {
        DoctorOptions settings = options ?? new DoctorOptions();
        return await ExecuteAsync(Arguments.Doctor(settings), settings, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads the aggregated metrics.</summary>
    /// <param name="options">The command's options, or <see langword="null"/> for the defaults.</param>
    /// <param name="cancellationToken">Ends the command.</param>
    /// <returns>The report.</returns>
    public async Task<string> StatsAsync(StatsOptions? options = null, CancellationToken cancellationToken = default)
    {
        StatsOptions settings = options ?? new StatsOptions();
        return await ExecuteAsync(Arguments.Stats(settings), settings, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Asks the release channel for the latest native version.
    /// </summary>
    /// <remarks>
    /// A client that installed the binary owns it, so a self update would replace
    /// it with a copy this client does not know about. Only the check is
    /// forwarded, and an update without <see cref="UpdateOptions.Check"/> is
    /// refused before anything is spawned.
    /// </remarks>
    /// <param name="options">The command's options; <see cref="UpdateOptions.Check"/> is required.</param>
    /// <param name="cancellationToken">Ends the command.</param>
    /// <returns>The release channel's answer.</returns>
    /// <exception cref="FlashbrowseException">The check was not requested.</exception>
    public async Task<string> UpdateAsync(UpdateOptions? options = null, CancellationToken cancellationToken = default)
    {
        UpdateOptions settings = options ?? new UpdateOptions();
        if (!settings.Check)
        {
            throw new FlashbrowseException(UpdateHint)
            {
                Command = new[] { "update" },
                BinaryPath = _resolver.ConfiguredPath() ?? HostPlatform.ExecutableName(_resolver.Platform.OsName),
            };
        }
        return await ExecuteAsync(UpdateCheckArguments, settings, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Stops a persistent session, closing the tab an attached session points at first.</summary>
    /// <param name="options">The command's options; its session id is required.</param>
    /// <param name="cancellationToken">Ends the command.</param>
    /// <returns>The command's output.</returns>
    public async Task<string> CloseAsync(CloseOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrEmpty(options.SessionId))
        {
            throw new ArgumentException("close requires a session id", nameof(options));
        }
        List<string> arguments = Arguments.Close(options.SessionId!);
        string? path = SessionPath(options.SessionId!, options.Environment, options.WorkingDirectory);
        if (path is null)
        {
            return await ExecuteAsync(arguments, options, cancellationToken).ConfigureAwait(false);
        }
        string? previous = Sessions.Reservation(path);
        if (string.Equals(previous, "opening", StringComparison.Ordinal))
        {
            throw new SessionException($"session \"{options.SessionId}\" is opening or closing in this process");
        }
        Sessions.Reserve(path, "opening");
        SessionLock? held = null;
        try
        {
            held = SessionLock.Acquire(path);
        }
        catch (Exception error) when (error is SessionException)
        {
            RestoreReservation(path, previous);
            throw;
        }
        try
        {
            SessionException? targetFailure = null;
            try
            {
                await Sessions.CloseAttachedTargetAsync(path, TimeSpan.Zero).ConfigureAwait(false);
            }
            catch (SessionException error)
            {
                targetFailure = error;
            }
            string output;
            try
            {
                output = await ExecuteAsync(arguments, options, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // A close that failed leaves the session where it was, so the
                // next close is allowed to try again.
                RestoreReservation(path, previous);
                throw;
            }
            if (Sessions.RecordExists(path))
            {
                Sessions.Reserve(path, "open");
            }
            else
            {
                Sessions.Release(path);
            }
            if (targetFailure is not null)
            {
                throw targetFailure;
            }
            return output;
        }
        finally
        {
            held.Dispose();
        }
    }

    /// <summary>Starts the MCP server with piped standard streams, for a caller that speaks the protocol itself.</summary>
    /// <param name="options">The server's options, or <see langword="null"/> for the defaults.</param>
    /// <param name="cancellationToken">Ends the resolution that precedes the spawn.</param>
    /// <returns>The running server.</returns>
    public async Task<ChildProcess> StartMcpAsync(
        McpOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        McpOptions settings = options ?? new McpOptions();
        return await SpawnAsync(
            Arguments.Mcp(settings),
            new SpawnOptions
            {
                WorkingDirectory = settings.WorkingDirectory,
                Environment = settings.Environment,
                Timeout = settings.Timeout,
                MaxOutputBytes = settings.MaxOutputBytes,
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Starts the MCP server with piped standard streams, for a caller that speaks the protocol itself.</summary>
    /// <param name="options">The server's options, or <see langword="null"/> for the defaults.</param>
    /// <returns>The running server.</returns>
    public ChildProcess StartMcp(McpOptions? options = null) => StartMcpAsync(options).GetAwaiter().GetResult();

    /// <summary>Starts one MCP server and returns it initialized and ready for requests.</summary>
    /// <param name="options">The server's options, or <see langword="null"/> for the defaults.</param>
    /// <param name="clientOptions">The client's timeouts and limits, or <see langword="null"/> for the defaults.</param>
    /// <param name="cancellationToken">Ends the handshake.</param>
    /// <returns>An initialized client.</returns>
    /// <exception cref="McpClientException">The handshake, the spawn, or the protocol failed.</exception>
    public async Task<FlashbrowseMcpClient> StartMcpClientAsync(
        McpOptions? options = null,
        McpClientOptions? clientOptions = null,
        CancellationToken cancellationToken = default)
    {
        McpOptions settings = options ?? new McpOptions();
        McpClientOptions effective = (clientOptions ?? new McpClientOptions()).WithDefaults();
        IReadOnlyList<string> command = Arguments.Mcp(settings);

        // The pinned server negotiates one revision; a server that refuses it is
        // retried once with the SDK's own negotiation, so a newer server works.
        List<string?> attempts = new() { effective.ProtocolVersion };
        if (!string.IsNullOrEmpty(effective.ProtocolVersion))
        {
            attempts.Add(null);
        }
        McpClientException? refusal = null;
        Exception? lastError = null;
        for (int attempt = 0; attempt < attempts.Count; attempt++)
        {
            string? version = attempts[attempt];
            bool lastAttempt = attempt == attempts.Count - 1;
            StdioMcpTransport? transport = null;
            McpClient? session = null;
            try
            {
                (string executable, List<string> argv) = await PrepareAsync(command, cancellationToken)
                    .ConfigureAwait(false);
                string cwd = settings.WorkingDirectory ?? _resolver.WorkDirectory();
                ClientEnvironment environment = _resolver.Environment.With(settings.Environment);
                Process process = StartMcpProcess(executable, argv, cwd, environment);
                transport = new StdioMcpTransport(
                    process, effective.MaxLineBytes!.Value, effective.MaxResponseLineBytes!.Value,
                    effective.ShutdownTimeout!.Value);
                SdkClientOptions sdkOptions = new()
                {
                    ClientInfo = new Implementation
                    {
                        Name = effective.ClientName!,
                        Version = effective.ClientVersion!,
                    },
                    ProtocolVersion = version,
                    InitializationTimeout = effective.InitializeTimeout!.Value,
                    Capabilities = new ClientCapabilities(),
                };
                using CancellationTokenSource handshake =
                    CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                handshake.CancelAfter(effective.InitializeTimeout!.Value);
                try
                {
                    session = await McpClient.CreateAsync(
                        transport, sdkOptions, NullLoggerFactory.Instance, handshake.Token).ConfigureAwait(false);
                }
                catch (Exception) when (handshake.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
                {
                    throw new McpTimeoutException(
                        $"the MCP handshake did not finish within {effective.InitializeTimeout}", "initialize");
                }
                if (string.IsNullOrEmpty(session.NegotiatedProtocolVersion))
                {
                    throw new McpClientException("the MCP server returned an invalid initialize result")
                    {
                        Method = "initialize",
                        StderrTail = transport.Stderr,
                    };
                }
                FlashbrowseMcpClient client = new(session, transport, effective);
                session = null;
                transport = null;
                return client;
            }
            catch (Exception error)
            {
                // The SDK keeps a refused handshake to itself, so the raw error
                // the server sent is what a caller is told about.
                RawError? raw = transport?.ClaimError("initialize");
                lastError = error;
                if (raw is not null)
                {
                    refusal ??= new McpClientException(raw.Message, error)
                    {
                        Code = raw.Code,
                        Method = "initialize",
                        ErrorData = raw.Data,
                    };
                }
                await CloseQuietlyAsync(session, transport).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (lastAttempt)
                {
                    break;
                }
                // A negotiated version the client would not accept arrives as a
                // plain MCP error, and is worth the one retry just as a refused
                // revision is.
                if (raw is null && error is not (McpProtocolException or McpException))
                {
                    throw Wrap(error, command, version);
                }
            }
        }
        throw refusal ?? Wrap(lastError!, command, attempts[0]);
    }

    /// <summary>Closes a half-built session and its server, ignoring the failures of a cleanup.</summary>
    /// <param name="session">The SDK session, when one was created.</param>
    /// <param name="transport">The transport, when one was created.</param>
    /// <returns>A task that completes when both are closed.</returns>
    private static async Task CloseQuietlyAsync(McpClient? session, StdioMcpTransport? transport)
    {
        if (session is not null)
        {
            try
            {
                await session.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or ObjectDisposedException)
            {
                // The transport is closed below either way.
            }
        }
        if (transport is not null)
        {
            await transport.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>The only argv an update may carry, because the package owns the binary.</summary>
    private static readonly string[] UpdateCheckArguments = { "update", "--check" };

    /// <summary>The explanation an update without a check reports.</summary>
    private const string UpdateHint =
        "a flashbrowse-dotnet installation manages the native binary itself, so `update` only checks the " +
        "release channel: call UpdateAsync with UpdateOptions.Check set, and upgrade the package to move " +
        "to a newer native release";

    /// <summary>Runs one command through the resolver and the runner.</summary>
    /// <param name="arguments">The command and its arguments.</param>
    /// <param name="options">The command's limits.</param>
    /// <param name="cancellationToken">Ends the command.</param>
    /// <returns>The command's standard output.</returns>
    private async Task<string> ExecuteAsync(
        IReadOnlyList<string> arguments,
        RunOptions options,
        CancellationToken cancellationToken)
    {
        (string executable, List<string> argv) = await PrepareAsync(arguments, cancellationToken)
            .ConfigureAwait(false);
        string cwd = options.WorkingDirectory ?? _resolver.WorkDirectory();
        ClientEnvironment environment = _resolver.Environment.With(options.Environment);
        return await ProcessRunner.RunAsync(executable, argv, cwd, environment, options, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Resolves the executable and renders the whole argument list.</summary>
    /// <param name="arguments">The command and its arguments.</param>
    /// <param name="cancellationToken">Ends the resolution.</param>
    /// <returns>The executable and the full argument list.</returns>
    private async Task<(string Executable, List<string> Argv)> PrepareAsync(
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        List<string> argv = Arguments.Global(Options);
        argv.AddRange(arguments);
        string executable = await _resolver.ResolveAsync(cancellationToken).ConfigureAwait(false);
        return (executable, argv);
    }

    /// <summary>Starts the MCP server process itself, which the transport reads and writes.</summary>
    /// <param name="executable">The executable.</param>
    /// <param name="argv">The full argument list.</param>
    /// <param name="workingDirectory">The server's working directory.</param>
    /// <param name="environment">The server's whole environment.</param>
    /// <returns>The started process.</returns>
    private static Process StartMcpProcess(
        string executable,
        IReadOnlyList<string> argv,
        string workingDirectory,
        ClientEnvironment environment)
    {
        ProcessStartInfo startInfo = new(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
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
        Process process = new() { StartInfo = startInfo };
        try
        {
            process.Start();
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            process.Dispose();
            throw Failures.Start(executable, argv, error);
        }
        return process;
    }

    /// <summary>Wraps a handshake failure in this package's own MCP error.</summary>
    /// <param name="error">The failure.</param>
    /// <param name="command">The command the client ran.</param>
    /// <param name="version">The revision it asked for.</param>
    /// <returns>The exception to throw.</returns>
    private static McpClientException Wrap(Exception error, IReadOnlyList<string> command, string? version)
    {
        if (error is McpClientException mcp)
        {
            mcp.Method ??= "initialize";
            return mcp;
        }
        if (error is McpProtocolException protocol)
        {
            return new McpClientException(McpErrors.ServerMessage(error), error)
            {
                Code = (int)protocol.ErrorCode,
                Method = "initialize",
            };
        }
        string message = version is null
            ? $"the MCP server could not be initialized: {error.Message}"
            : $"the MCP server refused protocol revision {version}: {error.Message}";
        return new McpClientException(message, error) { Method = "initialize" };
    }

    /// <summary>Closes an attached tab, ignoring the failures a cleanup may meet.</summary>
    /// <param name="path">The session record's path.</param>
    /// <param name="timeout">The bound on the request.</param>
    /// <returns>A task that completes when the attempt is over.</returns>
    private static async Task TryCloseAsync(string path, TimeSpan timeout)
    {
        try
        {
            await Sessions.CloseAttachedTargetAsync(path, timeout).ConfigureAwait(false);
        }
        catch (SessionException)
        {
            // The open's own failure is what the caller is told about.
        }
    }

    /// <summary>Returns a session's record path, honouring the command's environment.</summary>
    /// <param name="sessionId">The session id.</param>
    /// <param name="environment">The command's own variables, if any.</param>
    /// <param name="workingDirectory">The command's own working directory, if any.</param>
    /// <returns>The record path, or <see langword="null"/> for an id the CLI does not manage.</returns>
    private string? SessionPath(
        string sessionId,
        IReadOnlyDictionary<string, string>? environment,
        string? workingDirectory) =>
        Sessions.PersistentPath(
            sessionId,
            _resolver.Environment.With(environment),
            _resolver.Platform.OsName,
            workingDirectory ?? _resolver.WorkDirectory());

    /// <summary>Puts the reservation table back the way it was before a failed open.</summary>
    /// <param name="path">The record's path.</param>
    /// <param name="previous">What the table said before.</param>
    private static void RestoreReservation(string path, string? previous)
    {
        if (string.Equals(previous, "open", StringComparison.Ordinal))
        {
            Sessions.Reserve(path, "open");
            return;
        }
        Sessions.Release(path);
    }
}
