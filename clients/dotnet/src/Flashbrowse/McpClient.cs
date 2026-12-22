using System.Text.Json;
using System.Threading.Channels;
using System.Text.Json.Nodes;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Flashbrowse;

/// <summary>
/// One managed MCP server process and its JSON-RPC session.
/// </summary>
/// <remarks>
/// <para>
/// The official C# SDK owns the protocol: this client starts the server, hands
/// the SDK the connection, and adds the timeouts, the framing limits, and the
/// error types a wrapper needs.
/// </para>
/// <para>
/// Every method that can block takes a <see cref="CancellationToken"/>, and each
/// request is additionally bounded by
/// <see cref="McpClientOptions.RequestTimeout"/>.
/// </para>
/// </remarks>
public sealed class FlashbrowseMcpClient : IAsyncDisposable
{
    private readonly McpClient _session;

    private readonly StdioMcpTransport _transport;

    private readonly McpClientOptions _options;

    private readonly SemaphoreSlim _closeGate = new(1, 1);

    private int _closed;

    /// <summary>Initializes a new instance of the <see cref="FlashbrowseMcpClient"/> class.</summary>
    /// <param name="session">The SDK session.</param>
    /// <param name="transport">The streams it reads and writes.</param>
    /// <param name="options">The effective client settings.</param>
    internal FlashbrowseMcpClient(McpClient session, StdioMcpTransport transport, McpClientOptions options)
    {
        _session = session;
        _transport = transport;
        _options = options;
    }

    /// <summary>Gets the revision the server and the client negotiated.</summary>
    public string ProtocolVersion => _session.NegotiatedProtocolVersion ?? string.Empty;

    /// <summary>Gets the server's own name.</summary>
    public string ServerName => _session.ServerInfo?.Name ?? string.Empty;

    /// <summary>Gets the server's own version.</summary>
    public string ServerVersion => _session.ServerInfo?.Version ?? string.Empty;

    /// <summary>Gets the server process's id, or 0 once it has been reaped.</summary>
    public int Pid => _transport.Pid;

    /// <summary>Gets how many requests are still waiting for an answer.</summary>
    internal int OutstandingRequests => _transport.OutstandingMethods;

    /// <summary>Gets the tail of what the server wrote to standard error, which is where flashbrowse logs.</summary>
    public string StderrTail => _transport.Stderr;

    /// <summary>Returns the server's whole tool surface, following its cursor until it stops sending one.</summary>
    /// <param name="cancellationToken">Ends the requests.</param>
    /// <returns>Every tool the server exposes.</returns>
    public async Task<IReadOnlyList<Tool>> ListToolsAsync(CancellationToken cancellationToken = default)
    {
        List<Tool> collected = new();
        List<string> seen = new();
        string? cursor = null;
        while (true)
        {
            ListToolsResult page = await ListToolsPageAsync(cursor, cancellationToken).ConfigureAwait(false);
            collected.AddRange(page.Tools);
            if (string.IsNullOrEmpty(page.NextCursor) || seen.Contains(page.NextCursor!))
            {
                return collected;
            }
            seen.Add(page.NextCursor!);
            cursor = page.NextCursor;
        }
    }

    /// <summary>Returns one page of the tool surface, for a caller that paginates itself.</summary>
    /// <param name="cursor">The cursor the previous page returned, or <see langword="null"/> for the first.</param>
    /// <param name="cancellationToken">Ends the request.</param>
    /// <returns>The page.</returns>
    public Task<ListToolsResult> ListToolsPageAsync(string? cursor, CancellationToken cancellationToken = default)
    {
        ListToolsRequestParams parameters = new();
        if (!string.IsNullOrEmpty(cursor))
        {
            parameters.Cursor = cursor;
        }
        return CallAsync(
            "tools/list",
            token => _session.ListToolsAsync(parameters, token).AsTask(),
            cancellationToken);
    }

    /// <summary>Returns one tool's own result, including a result that reports a tool-level failure.</summary>
    /// <param name="toolName">The tool to call.</param>
    /// <param name="arguments">Its arguments, or <see langword="null"/> for none.</param>
    /// <param name="cancellationToken">Ends the request.</param>
    /// <returns>The server's result, unchanged.</returns>
    public Task<CallToolResult> CallToolAsync(
        string toolName,
        IReadOnlyDictionary<string, object?>? arguments = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(toolName))
        {
            throw new ArgumentException("the tool name must not be empty", nameof(toolName));
        }
        CallToolRequestParams parameters = new() { Name = toolName };
        if (arguments is not null)
        {
            parameters.Arguments = arguments.ToDictionary(
                entry => entry.Key,
                entry => JsonSerializer.SerializeToElement(entry.Value, McpJsonUtilities.DefaultOptions));
        }
        return CallAsync(
            "tools/call",
            token => _session.CallToolAsync(parameters, token).AsTask(),
            cancellationToken);
    }

    /// <summary>Sends a JSON-RPC notification, which the server observes and does not answer.</summary>
    /// <param name="method">The notification's method.</param>
    /// <param name="parameters">Its parameters, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Ends the write.</param>
    /// <returns>A task that completes when the notification is written.</returns>
    public async Task NotifyAsync(string method, object? parameters = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(method))
        {
            throw new ArgumentException("the MCP method must not be empty", nameof(method));
        }
        JsonRpcNotification notification = new()
        {
            JsonRpc = "2.0",
            Method = method,
            Params = parameters is null
                ? null
                : JsonSerializer.SerializeToNode(parameters, McpJsonUtilities.DefaultOptions),
        };
        try
        {
            await _session.SendMessageAsync(notification, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (error is not McpTimeoutException)
        {
            throw Map(error, method);
        }
    }

    /// <summary>Stops the server and releases the connection. It may be called more than once.</summary>
    /// <returns>A task that completes when the server is gone.</returns>
    public async Task CloseAsync()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
        {
            return;
        }
        await _closeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            try
            {
                await _session.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or ObjectDisposedException)
            {
                // The transport is closed below either way.
            }
            await _transport.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            _closeGate.Release();
        }
    }

    /// <summary>Stops the server and releases the connection.</summary>
    /// <returns>A completed task.</returns>
    public async ValueTask DisposeAsync() => await CloseAsync().ConfigureAwait(false);

    /// <summary>Runs one request under the request timeout and reports failures in this package's types.</summary>
    /// <typeparam name="TResult">The result type.</typeparam>
    /// <param name="method">The JSON-RPC method being called.</param>
    /// <param name="operation">The request.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <returns>The server's result.</returns>
    private async Task<TResult> CallAsync<TResult>(
        string method,
        Func<CancellationToken, Task<TResult>> operation,
        CancellationToken cancellationToken)
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_options.RequestTimeout!.Value);
        try
        {
            return await operation(timeout.Token).ConfigureAwait(false);
        }
        catch (McpTimeoutException)
        {
            throw;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new McpTimeoutException(
                $"MCP request \"{method}\" timed out after {_options.RequestTimeout}", method);
        }
        catch (OperationCanceledException)
        {
            // The caller's own token ended the request; that is not a failure
            // of this client to report as one.
            throw;
        }
        catch (Exception error)
        {
            throw Map(error, method);
        }
    }

    /// <summary>Turns an SDK error into the typed error a caller can inspect.</summary>
    /// <param name="error">The error the SDK threw.</param>
    /// <param name="method">The method being called.</param>
    /// <returns>The exception to throw.</returns>
    private McpClientException Map(Exception error, string method)
    {
        if (error is McpClientException already)
        {
            already.Method ??= method;
            return already;
        }
        if (McpErrors.LineLimit(error) is { } limit)
        {
            return new McpClientException(limit.Message, error)
            {
                Method = method,
                StderrTail = _transport.Stderr,
            };
        }
        if (error is McpProtocolException protocol)
        {
            RawError? raw = _transport.ClaimError(method);
            return new McpClientException(raw?.Message ?? McpErrors.ServerMessage(error), error)
            {
                Code = raw?.Code ?? (int)protocol.ErrorCode,
                Method = method,
                ErrorData = raw?.Data,
                StderrTail = _transport.Stderr,
            };
        }
        if (error is McpException)
        {
            return new McpClientException(McpErrors.ServerMessage(error), error)
            {
                Method = method,
                StderrTail = _transport.Stderr,
            };
        }
        if (error is IOException or ChannelClosedException or ClientTransportClosedException or ObjectDisposedException)
        {
            return new McpClientException($"the MCP server connection closed during \"{method}\"", error)
            {
                Method = method,
                StderrTail = _transport.Stderr,
            };
        }
        return new McpClientException($"MCP request \"{method}\" failed: {error.Message}", error)
        {
            Method = method,
            StderrTail = _transport.Stderr,
        };
    }
}
