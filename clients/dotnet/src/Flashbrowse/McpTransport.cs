using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Flashbrowse;

/// <summary>
/// Reports that an MCP message passed the configured line limit.
/// </summary>
/// <remarks>
/// It derives from <see cref="McpClientException"/>, so it is part of the one
/// hierarchy a caller catches, and a failed request reports it unchanged
/// rather than wrapping it in a second error.
/// </remarks>
public sealed class LineLimitException : McpClientException
{
    /// <summary>Initializes a new instance of the <see cref="LineLimitException"/> class.</summary>
    /// <param name="limit">The most bytes one message may take.</param>
    /// <param name="request">Whether this client's request passed the cap, rather than the server's message.</param>
    public LineLimitException(int limit, bool request = false)
        : base(request
            ? $"MCP request message exceeds the {limit} byte line limit"
            : $"MCP server message exceeds the {limit} byte line limit")
    {
        Limit = limit;
        IsRequest = request;
    }

    /// <summary>Gets the most bytes one message may take.</summary>
    public int Limit { get; }

    /// <summary>Gets a value indicating whether the oversized message was this client's own request.</summary>
    public bool IsRequest { get; }
}

/// <summary>A raw JSON-RPC error the server sent, kept so the failure reports exactly what arrived.</summary>
internal sealed record RawError(int Code, string Message, JsonElement? Data);

/// <summary>
/// One MCP server process and its newline-delimited JSON-RPC streams.
/// </summary>
/// <remarks>
/// <para>
/// The official C# SDK owns the protocol: it performs the initialize handshake,
/// negotiates the revision, and decodes results into its own types. This
/// transport adds the three things a wrapper needs around it and the SDK leaves
/// to the caller: a byte limit on every line it accepts, a byte limit on every
/// line it sends, and the tail of the server's stderr for error reporting.
/// </para>
/// <para>
/// It also keeps the raw error envelopes the server sends, so a caller sees the
/// server's own code, message, and data rather than a rewritten summary.
/// </para>
/// </remarks>
internal sealed class StdioMcpTransport : IClientTransport, ITransport, IAsyncDisposable
{
    private readonly Process _process;

    private readonly Stream _stdin;

    private readonly Stream _stdout;

    private readonly StderrTail _stderr;

    private readonly Channel<JsonRpcMessage> _incoming = Channel.CreateUnbounded<JsonRpcMessage>(
        new UnboundedChannelOptions { SingleReader = false, SingleWriter = true });

    private readonly ConcurrentDictionary<string, string> _outgoingMethods = new(StringComparer.Ordinal);

    private readonly ConcurrentQueue<(string Method, RawError Error)> _rawErrors = new();

    private readonly int _maxLineBytes;

    private readonly int _maxResponseLineBytes;

    private readonly TimeSpan _shutdownTimeout;

    private readonly SemaphoreSlim _writeGate = new(1, 1);

    private Task? _reader;

    private int _disposed;

    /// <summary>Initializes a new instance of the <see cref="StdioMcpTransport"/> class.</summary>
    /// <param name="process">The started server.</param>
    /// <param name="maxLineBytes">The most bytes one outgoing message may take.</param>
    /// <param name="maxResponseLineBytes">The most bytes one incoming message may take.</param>
    /// <param name="shutdownTimeout">How long the server may take to exit before it is signalled.</param>
    internal StdioMcpTransport(Process process, int maxLineBytes, int maxResponseLineBytes, TimeSpan shutdownTimeout)
    {
        _process = process;
        _stdin = process.StandardInput.BaseStream;
        _stdout = process.StandardOutput.BaseStream;
        _stderr = new StderrTail(ProcessRunner.StderrExcerptBytes);
        _maxLineBytes = maxLineBytes;
        _maxResponseLineBytes = maxResponseLineBytes;
        _shutdownTimeout = shutdownTimeout;
    }

    /// <summary>Gets the server process's id.</summary>
    internal int Pid
    {
        get
        {
            try
            {
                return _process.Id;
            }
            catch (InvalidOperationException)
            {
                return 0;
            }
        }
    }

    /// <summary>Gets a value indicating whether the server has exited.</summary>
    internal bool HasExited
    {
        get
        {
            try
            {
                return _process.HasExited;
            }
            catch (InvalidOperationException)
            {
                return true;
            }
        }
    }

    /// <summary>Gets the tail of what the server wrote to standard error.</summary>
    internal string Stderr => _stderr.Text();

    /// <summary>Gets the channel the SDK reads decoded messages from.</summary>
    public ChannelReader<JsonRpcMessage> MessageReader => _incoming.Reader;

    /// <summary>Gets the transport's session id, which a stdio connection does not have.</summary>
    public string? SessionId => null;

    /// <summary>Gets the transport's name, for the SDK's own diagnostics.</summary>
    public string Name => "flashbrowse-stdio";

    /// <summary>Starts reading the server's standard streams.</summary>
    /// <param name="cancellationToken">Unused: the connection lasts until it is closed.</param>
    /// <returns>This transport, ready to carry messages.</returns>
    public Task<ITransport> ConnectAsync(CancellationToken cancellationToken = default)
    {
        _reader ??= Task.Run(() => ReadLoopAsync(), CancellationToken.None);
        return Task.FromResult<ITransport>(this);
    }

    /// <summary>Sends one JSON-RPC message.</summary>
    /// <param name="message">The message to send.</param>
    /// <param name="cancellationToken">Ends the write.</param>
    /// <returns>A task that completes when the message is written.</returns>
    /// <exception cref="LineLimitException">The message is longer than the line limit.</exception>
    public async Task SendMessageAsync(JsonRpcMessage message, CancellationToken cancellationToken = default)
    {
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(message, McpJsonUtilities.DefaultOptions);
        if (payload.Length + 1 > _maxLineBytes)
        {
            throw new LineLimitException(_maxLineBytes, request: true);
        }
        if (message is JsonRpcRequest request)
        {
            _outgoingMethods[Key(request.Id)] = request.Method;
        }
        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _stdin.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
            await _stdin.WriteAsync("\n"u8.ToArray(), cancellationToken).ConfigureAwait(false);
            await _stdin.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException)
        {
            throw new McpClientException($"the MCP server connection is closed: {error.Message}", error);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    /// <summary>Gets how many request methods are still waiting for an answer.</summary>
    internal int OutstandingMethods => _outgoingMethods.Count;

    /// <summary>
    /// Takes the raw error the server sent for a method, so a failure can report
    /// the server's own code and data.
    /// </summary>
    /// <param name="method">The method the client called.</param>
    /// <returns>The raw error, or <see langword="null"/> when none matches.</returns>
    internal RawError? ClaimError(string method)
    {
        int count = _rawErrors.Count;
        for (int index = 0; index < count; index++)
        {
            if (!_rawErrors.TryDequeue(out (string Method, RawError Error) entry))
            {
                return null;
            }
            if (string.Equals(entry.Method, method, StringComparison.Ordinal))
            {
                return entry.Error;
            }
            _rawErrors.Enqueue(entry);
        }
        return null;
    }

    /// <summary>Stops the server: it closes standard input, waits, then signals and finally kills.</summary>
    /// <returns>A task that completes when the server is gone.</returns>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }
        try
        {
            _stdin.Close();
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException)
        {
            // The server closed its end first.
        }
        if (!await WaitForExitAsync(_shutdownTimeout).ConfigureAwait(false))
        {
            ProcessSignals.Terminate(_process);
            if (!await WaitForExitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false))
            {
                ProcessSignals.ForceKill(_process);
                await WaitForExitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }
        }
        _incoming.Writer.TryComplete();
        if (_reader is not null)
        {
            try
            {
                await _reader.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch (Exception error) when (error is TimeoutException or IOException or ObjectDisposedException)
            {
                // The read loop ends when the pipes are gone.
            }
        }
        _stdout.Dispose();
        _process.Dispose();
        _writeGate.Dispose();
    }

    /// <summary>Returns the key a request id is tracked under.</summary>
    /// <param name="id">The request id.</param>
    /// <returns>The key.</returns>
    private static string Key(RequestId id) => id.Id?.ToString() ?? string.Empty;

    /// <summary>Waits for the server to exit.</summary>
    /// <param name="timeout">The most time to wait.</param>
    /// <returns><see langword="true"/> when it exited in time.</returns>
    private async Task<bool> WaitForExitAsync(TimeSpan timeout)
    {
        try
        {
            using CancellationTokenSource cts = new(timeout);
            await _process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return true;
        }
    }

    /// <summary>Frames the server's standard output into messages.</summary>
    /// <returns>A task that completes when the stream ends.</returns>
    private async Task ReadLoopAsync()
    {
        byte[] buffer = new byte[64 << 10];
        MemoryStream line = new();
        Task stderrPump = Task.Run(() => PumpStderrAsync(_process.StandardError.BaseStream));
        Exception? failure = null;
        try
        {
            while (true)
            {
                int read;
                try
                {
                    read = await _stdout.ReadAsync(buffer).ConfigureAwait(false);
                }
                catch (Exception error) when (error is IOException or ObjectDisposedException)
                {
                    break;
                }
                if (read == 0)
                {
                    break;
                }
                int start = 0;
                for (int index = 0; index < read; index++)
                {
                    if (buffer[index] != (byte)'\n')
                    {
                        continue;
                    }
                    line.Write(buffer, start, index - start);
                    if (line.Length > _maxResponseLineBytes)
                    {
                        failure = new LineLimitException(_maxResponseLineBytes);
                        break;
                    }
                    Dispatch(line);
                    line.SetLength(0);
                    start = index + 1;
                }
                if (failure is not null)
                {
                    break;
                }
                line.Write(buffer, start, read - start);
                if (line.Length > _maxResponseLineBytes)
                {
                    failure = new LineLimitException(_maxResponseLineBytes);
                    break;
                }
            }
            if (failure is null && line.Length > 0)
            {
                failure = new McpClientException(
                    "the MCP server ended stdout with an incomplete protocol line");
            }
        }
        finally
        {
            _incoming.Writer.TryComplete(failure);
            await Task.WhenAny(stderrPump, Task.Delay(TimeSpan.FromSeconds(1))).ConfigureAwait(false);
        }
    }

    /// <summary>Reads one complete line into a message.</summary>
    /// <param name="line">The line's bytes, without its newline.</param>
    private void Dispatch(MemoryStream line)
    {
        if (line.Length == 0)
        {
            return;
        }
        byte[] payload = line.ToArray();
        // A message that answers nothing (no id, no method) cannot be matched to
        // a request, so it is dropped rather than allowed to fail the session.
        try
        {
            using JsonDocument document = JsonDocument.Parse(payload);
            JsonElement root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object &&
                !root.TryGetProperty("id", out _) &&
                !root.TryGetProperty("method", out _))
            {
                return;
            }
        }
        catch (JsonException error)
        {
            _incoming.Writer.TryComplete(new McpClientException(
                $"the MCP server emitted invalid JSON: {error.Message}", error));
            return;
        }
        JsonRpcMessage? message;
        try
        {
            message = JsonSerializer.Deserialize<JsonRpcMessage>(payload, McpJsonUtilities.DefaultOptions);
        }
        catch (JsonException error)
        {
            _incoming.Writer.TryComplete(new McpClientException(
                $"the MCP server emitted invalid JSON: {error.Message}", error));
            return;
        }
        if (message is null)
        {
            _incoming.Writer.TryComplete(new McpClientException("the MCP server emitted an empty message"));
            return;
        }
        if (message is JsonRpcError errorMessage)
        {
            if (_outgoingMethods.TryRemove(Key(errorMessage.Id), out string? method))
            {
                _rawErrors.Enqueue((method, new RawError(
                    errorMessage.Error.Code,
                    errorMessage.Error.Message,
                    errorMessage.Error.Data is JsonElement element ? element : null)));
            }
        }
        else if (message is JsonRpcResponse answer)
        {
            // The method is kept only until its answer arrives, so a long
            // session does not accumulate one entry per successful request.
            _outgoingMethods.TryRemove(Key(answer.Id), out _);
        }
        _incoming.Writer.TryWrite(message);
    }

    /// <summary>Keeps the tail of the server's standard error.</summary>
    /// <param name="source">The server's error stream.</param>
    /// <returns>A task that completes when the stream ends.</returns>
    private async Task PumpStderrAsync(Stream source)
    {
        byte[] buffer = new byte[16 << 10];
        try
        {
            while (true)
            {
                int read = await source.ReadAsync(buffer).ConfigureAwait(false);
                if (read == 0)
                {
                    return;
                }
                _stderr.Add(buffer.AsSpan(0, read));
            }
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // The server is gone, which is what the close asked for.
        }
    }
}

/// <summary>Reads one JSON-RPC error out of an SDK exception.</summary>
internal static class McpErrors
{
    /// <summary>The prefix the SDK adds to a server's error message.</summary>
    private const string RemotePrefix = "Request failed (remote): ";

    /// <summary>Returns the server's own message, without the SDK's prefix.</summary>
    /// <param name="exception">The exception the SDK threw.</param>
    /// <returns>The server's message.</returns>
    internal static string ServerMessage(Exception exception)
    {
        string message = exception.Message;
        return message.StartsWith(RemotePrefix, StringComparison.Ordinal)
            ? message[RemotePrefix.Length..]
            : message;
    }

    /// <summary>Finds a line-limit failure anywhere in an exception chain.</summary>
    /// <param name="exception">The exception to inspect.</param>
    /// <returns>The failure, or <see langword="null"/>.</returns>
    internal static LineLimitException? LineLimit(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is LineLimitException limit)
            {
                return limit;
            }
        }
        return null;
    }
}
