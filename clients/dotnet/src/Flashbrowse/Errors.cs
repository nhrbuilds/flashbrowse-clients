using System.Text.Json;

namespace Flashbrowse;

/// <summary>
/// The base exception of this package: it reports what failed, the command that
/// failed, the executable it ran, and how the child ended.
/// </summary>
/// <remarks>
/// Every exception this package throws derives from this type, so one
/// <c>catch (FlashbrowseException)</c> covers all of them, and the specific
/// subclass says which layer failed.
/// </remarks>
public class FlashbrowseException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="FlashbrowseException"/> class.</summary>
    /// <param name="message">What failed.</param>
    /// <param name="innerException">The underlying failure, when there is one.</param>
    public FlashbrowseException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }

    /// <summary>Gets the arguments the client passed to the binary, without its path.</summary>
    public IReadOnlyList<string> Command { get; internal set; } = Array.Empty<string>();

    /// <summary>Gets the executable the client ran, or tried to run.</summary>
    public string? BinaryPath { get; internal set; }

    /// <summary>
    /// Gets the child's exit code, or 0 when it did not exit normally: it was
    /// killed by a signal, by its timeout, or it never started.
    /// </summary>
    public int ExitCode { get; internal set; }

    /// <summary>Gets the signal that ended the child, or <see langword="null"/> when none did.</summary>
    public int? Signal { get; internal set; }

    /// <summary>Gets the tail of what the child wrote to standard error.</summary>
    public string? StderrTail { get; internal set; }
}

/// <summary>
/// Reports that the native executable could not be found, downloaded, verified,
/// or started.
/// </summary>
public class BinaryNotFoundException : FlashbrowseException
{
    /// <summary>Initializes a new instance of the <see cref="BinaryNotFoundException"/> class.</summary>
    /// <param name="message">What could not be resolved.</param>
    /// <param name="innerException">The underlying failure, when there is one.</param>
    public BinaryNotFoundException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Reports that an archive or a managed copy did not match the length or the
/// digest the pin publishes.
/// </summary>
public class VerificationException : BinaryNotFoundException
{
    /// <summary>Initializes a new instance of the <see cref="VerificationException"/> class.</summary>
    /// <param name="message">What did not match.</param>
    public VerificationException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// Reports that a command was still running when its timeout elapsed, and that
/// the client ended it.
/// </summary>
public class CommandTimeoutException : FlashbrowseException
{
    /// <summary>Initializes a new instance of the <see cref="CommandTimeoutException"/> class.</summary>
    /// <param name="message">Which command ran past its timeout.</param>
    public CommandTimeoutException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// Reports that a command wrote more than the configured output limit, and that
/// the client stopped it instead of buffering the rest.
/// </summary>
public class OutputLimitException : FlashbrowseException
{
    /// <summary>Initializes a new instance of the <see cref="OutputLimitException"/> class.</summary>
    /// <param name="message">Which command wrote past its limit.</param>
    public OutputLimitException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// Reports that a persistent session could not be opened, closed, or read.
/// </summary>
public class SessionException : FlashbrowseException
{
    /// <summary>Initializes a new instance of the <see cref="SessionException"/> class.</summary>
    /// <param name="message">What the session could not do.</param>
    public SessionException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// Reports that a step needs something this process does not provide, such as a
/// writable cache directory for a download.
/// </summary>
public class DependencyException : FlashbrowseException
{
    /// <summary>Initializes a new instance of the <see cref="DependencyException"/> class.</summary>
    /// <param name="message">What is missing.</param>
    public DependencyException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// Reports a JSON-RPC, framing, or transport failure of the MCP client.
/// </summary>
/// <remarks>
/// When the failure was a JSON-RPC error response, <see cref="Code"/>,
/// <see cref="Method"/>, and <see cref="ErrorData"/> are exactly what the
/// server sent, and <see cref="Exception.Message"/> is the server's message.
/// </remarks>
public class McpClientException : FlashbrowseException
{
    /// <summary>Initializes a new instance of the <see cref="McpClientException"/> class.</summary>
    /// <param name="message">What the request could not do.</param>
    /// <param name="innerException">The underlying failure, when there is one.</param>
    public McpClientException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }

    /// <summary>
    /// Gets the JSON-RPC error code, or <see langword="null"/> when the failure
    /// was not a JSON-RPC error response.
    /// </summary>
    public int? Code { get; internal set; }

    /// <summary>Gets the JSON-RPC method the client was calling.</summary>
    public string? Method { get; internal set; }

    /// <summary>Gets the raw <c>data</c> payload the server attached to its error, when it sent one.</summary>
    public JsonElement? ErrorData { get; internal set; }
}

/// <summary>
/// Reports that an MCP request did not answer within its request timeout.
/// </summary>
public class McpTimeoutException : McpClientException
{
    /// <summary>Initializes a new instance of the <see cref="McpTimeoutException"/> class.</summary>
    /// <param name="message">Which method ran past its timeout.</param>
    /// <param name="method">The JSON-RPC method that did not answer.</param>
    public McpTimeoutException(string message, string method)
        : base(message)
    {
        Method = method;
    }
}
