using System.Text.Json;

namespace Flashbrowse;

/// <summary>The browser backend the CLI drives.</summary>
public enum Engine
{
    /// <summary>Chrome or Chromium over the DevTools protocol; the CLI's default.</summary>
    Chrome,

    /// <summary>Chromium over the DevTools protocol.</summary>
    Chromium,

    /// <summary>Firefox over WebDriver BiDi.</summary>
    Firefox,
}

/// <summary>The Chromium build the CLI should prefer.</summary>
public enum ChromeVariant
{
    /// <summary>The small headless shell.</summary>
    Shell,

    /// <summary>The full Chrome build, which separates a cross-site frame into its own process.</summary>
    Full,
}

/// <summary>How much of a page the CLI loads.</summary>
public enum ResourcePolicy
{
    /// <summary>Block trackers, fonts, and images; the CLI's default.</summary>
    AgentDefault,

    /// <summary>Block decorative media in addition to fonts and trackers.</summary>
    TextOnly,

    /// <summary>Load everything, including images and media.</summary>
    FullRender,
}

/// <summary>The browser fingerprint the CLI presents.</summary>
public enum StealthProfile
{
    /// <summary>The host's own native fingerprint.</summary>
    HostNative,

    /// <summary>A Windows fingerprint.</summary>
    Windows,
}

/// <summary>The shape of the CLI's own log lines on standard error.</summary>
public enum LogFormat
{
    /// <summary>Human-readable text; the CLI's default.</summary>
    Text,

    /// <summary>One JSON object per line.</summary>
    Json,
}

/// <summary>The shape of the rendered accessibility tree.</summary>
public enum TreeFormat
{
    /// <summary>The compressed tree as text; the CLI's default.</summary>
    Text,

    /// <summary>The compact tree.</summary>
    Compact,
}

/// <summary>The representation <c>dump</c> extracts.</summary>
public enum DumpFormat
{
    /// <summary>Markdown; the CLI's default.</summary>
    Markdown,

    /// <summary>The accessibility tree.</summary>
    AxTree,

    /// <summary>The accessibility tree, nested.</summary>
    AxTreeNested,

    /// <summary>The uncompressed accessibility tree.</summary>
    Raw,

    /// <summary>The fidelity report.</summary>
    Fidelity,
}

/// <summary>The interaction <c>act</c> performs.</summary>
public enum BrowserAction
{
    /// <summary>Click an element.</summary>
    Click,

    /// <summary>Tap an element.</summary>
    Tap,

    /// <summary>Double-click an element.</summary>
    DoubleClick,

    /// <summary>Right-click an element.</summary>
    RightClick,

    /// <summary>Drag one element onto another.</summary>
    DragAndDrop,

    /// <summary>Fill a field.</summary>
    Fill,

    /// <summary>Hover over an element.</summary>
    Hover,

    /// <summary>Press a key.</summary>
    PressKey,

    /// <summary>Scroll.</summary>
    Scroll,

    /// <summary>Select an option.</summary>
    Select,

    /// <summary>Upload a file.</summary>
    Upload,
}

/// <summary>
/// Configures one client: where its executable comes from, the environment every
/// command runs in, and the global flags every command receives.
/// </summary>
/// <remarks>
/// The global flags go before the command word, so one client applies them to
/// every command it runs.
/// </remarks>
public sealed class FlashbrowseOptions
{
    /// <summary>
    /// Gets or sets the executable to run. It wins over the environment, the
    /// managed cache, <c>PATH</c>, and the pinned archive.
    /// </summary>
    public string? BinaryPath { get; set; }

    /// <summary>
    /// Gets or sets the directory holding managed binaries and verified copies.
    /// It defaults to <c>FLASHBROWSE_DOTNET_CACHE</c>, then to
    /// <c>flashbrowse-dotnet</c> under the user's local application data.
    /// </summary>
    public string? CacheDirectory { get; set; }

    /// <summary>
    /// Gets or sets a base URL that replaces the release download URL, for a
    /// mirror. <c>FLASHBROWSE_DOWNLOAD_BASE_URL</c> is read when this is unset.
    /// </summary>
    public string? DownloadBaseUrl { get; set; }

    /// <summary>Gets or sets the bound on one archive download; 2 minutes is the default.</summary>
    public TimeSpan? DownloadTimeout { get; set; }

    /// <summary>
    /// Gets or sets the working directory of every command, and the base
    /// relative paths are resolved against. The process's own directory is the
    /// default.
    /// </summary>
    public string? WorkingDirectory { get; set; }

    /// <summary>
    /// Gets or sets variables overlaid on this process's environment for every
    /// command, and for the session paths this client reads.
    /// </summary>
    public IReadOnlyDictionary<string, string>? Environment { get; set; }

    /// <summary>
    /// Gets or sets the native release to drive, replacing the pin this package
    /// bundles. Leave it <see langword="null"/> to use the bundled pin.
    /// </summary>
    public Pin? Pin { get; set; }

    /// <summary>Gets or sets the browser backend: chrome by default.</summary>
    public Engine? Engine { get; set; }

    /// <summary>Gets or sets an explicit Chromium binary; it overrides <c>CHROME_PATH</c>.</summary>
    public Option<string> ChromePath { get; set; }

    /// <summary>Gets or sets an explicit Firefox binary; it overrides <c>FIREFOX_PATH</c>.</summary>
    public Option<string> FirefoxPath { get; set; }

    /// <summary>Gets or sets the Chromium build to prefer: the shell or the full build.</summary>
    public ChromeVariant? ChromeVariant { get; set; }

    /// <summary>Gets or sets a value indicating whether no images or media are loaded.</summary>
    public bool TextOnly { get; set; }

    /// <summary>Gets or sets a value indicating whether everything is loaded.</summary>
    public bool FullRender { get; set; }

    /// <summary>Gets or sets the resource policy, which overrides the two flags above.</summary>
    public ResourcePolicy? ResourcePolicy { get; set; }

    /// <summary>Gets or sets the fingerprint to present.</summary>
    public StealthProfile? StealthProfile { get; set; }

    /// <summary>Gets or sets a CA bundle for a <c>wss</c> browser endpoint.</summary>
    public Option<string> WssCaFile { get; set; }

    /// <summary>Gets or sets a value indicating whether an insecure certificate for a <c>wss</c> endpoint is accepted.</summary>
    public bool WssInsecure { get; set; }

    /// <summary>
    /// Gets or sets the sandbox setting: it renders <c>--no-sandbox=true</c> or
    /// <c>=false</c> when set, and nothing when it is unset.
    /// </summary>
    public Option<bool> NoSandbox { get; set; }

    /// <summary>
    /// Gets or sets the file access setting: it renders <c>--allow-file=true</c>
    /// or <c>=false</c> when set, and nothing when it is unset.
    /// </summary>
    public Option<bool> AllowFile { get; set; }

    /// <summary>
    /// Gets or sets the link-local access setting: it renders
    /// <c>--allow-link-local=true</c> or <c>=false</c> when set, and nothing
    /// when it is unset. A link-local address is where a cloud instance
    /// publishes its own credentials, so the native release keeps it shut.
    /// </summary>
    public Option<bool> AllowLinkLocal { get; set; }

    /// <summary>Gets or sets the tree rendering: text by default, or compact.</summary>
    public TreeFormat? TreeFormat { get; set; }

    /// <summary>Gets or sets a value indicating whether the CLI logs diagnostics to standard error.</summary>
    public bool Verbose { get; set; }

    /// <summary>Gets or sets the shape of those logs: text by default, or one JSON object per line.</summary>
    public LogFormat? LogFormat { get; set; }
}

/// <summary>The per-command process settings every command shares.</summary>
public class RunOptions
{
    /// <summary>Gets or sets a working directory that overrides the client's for this command.</summary>
    public string? WorkingDirectory { get; set; }

    /// <summary>Gets or sets variables overlaid on the client's environment for this command.</summary>
    public IReadOnlyDictionary<string, string>? Environment { get; set; }

    /// <summary>Gets or sets a bound on the command; <see langword="null"/> waits for ever.</summary>
    public TimeSpan? Timeout { get; set; }

    /// <summary>
    /// Gets or sets the most standard output the command may write before it is
    /// stopped. <see langword="null"/> selects <see cref="Defaults.MaxOutputBytes"/>.
    /// </summary>
    public int? MaxOutputBytes { get; set; }

    /// <summary>The limits and timeouts this package applies when nothing else is set.</summary>
    public static class Defaults
    {
        /// <summary>The most standard output a command may write before it is stopped: 64 MiB.</summary>
        public const int MaxOutputBytes = 64 << 20;

        /// <summary>The bound on one archive download.</summary>
        public static readonly TimeSpan DownloadTimeout = TimeSpan.FromSeconds(120);
    }
}

/// <summary>The settings of a raw child process.</summary>
public sealed class SpawnOptions : RunOptions
{
    /// <summary>
    /// Gets or sets a value indicating whether the child shares this process's
    /// own standard streams instead of getting pipes.
    /// </summary>
    public bool Inherit { get; set; }
}

/// <summary>The structural outline the tree commands can render instead of the whole tree.</summary>
public class OutlineOptions
{
    /// <summary>Gets or sets a value indicating whether the outline replaces the whole tree.</summary>
    public bool Outline { get; set; }

    /// <summary>Gets or sets the size past which an outline is rendered automatically.</summary>
    public Option<int> AutoOutlineTokens { get; set; }

    /// <summary>Gets or sets the one section of the outline to render.</summary>
    public Option<string> Section { get; set; }

    /// <summary>Gets or sets the line of the untruncated tree to start at, which is the cursor a paged report returned.</summary>
    public Option<int> Page { get; set; }
}

/// <summary>The flags that shape a rendered tree, shared by open and dump.</summary>
public class TreeOptions : OutlineOptions
{
    /// <summary>Gets or sets a value indicating whether each element's viewport geometry is rendered.</summary>
    public bool Geometry { get; set; }

    /// <summary>Gets or sets how deep the tree is read.</summary>
    public Option<int> MaxDepth { get; set; }

    /// <summary>Gets or sets the one action id whose subtree is rendered.</summary>
    public Option<int> Target { get; set; }

    /// <summary>Gets or sets a file the tree is written to instead of standard output.</summary>
    public Option<string> Out { get; set; }
}

/// <summary>Configures one <c>open</c> command.</summary>
public sealed class OpenOptions : TreeOptions
{
    /// <summary>Gets or sets a working directory that overrides the client's for this command.</summary>
    public string? WorkingDirectory { get; set; }

    /// <summary>Gets or sets variables overlaid on the client's environment for this command.</summary>
    public IReadOnlyDictionary<string, string>? Environment { get; set; }

    /// <summary>Gets or sets a bound on the command; <see langword="null"/> waits for ever.</summary>
    public TimeSpan? Timeout { get; set; }

    /// <summary>
    /// Gets or sets the most standard output the command may write before it is
    /// stopped. <see langword="null"/> selects <see cref="RunOptions.Defaults.MaxOutputBytes"/>.
    /// </summary>
    public int? MaxOutputBytes { get; set; }

    /// <summary>Gets or sets a session id that keeps the browser and its tab alive for later commands.</summary>
    public Option<string> SessionId { get; set; }

    /// <summary>Gets or sets an existing Chromium's DevTools endpoint to drive.</summary>
    public Option<string> CdpUrl { get; set; }

    /// <summary>Gets or sets an existing Firefox's WebDriver BiDi endpoint to drive.</summary>
    public Option<string> BidiUrl { get; set; }

    /// <summary>Gets or sets the browser profile directory to use.</summary>
    public Option<string> UserDataDir { get; set; }

    /// <summary>Returns this command's own process settings.</summary>
    /// <returns>The process settings.</returns>
    internal RunOptions ProcessSettings() => new()
    {
        WorkingDirectory = WorkingDirectory,
        Environment = Environment,
        Timeout = Timeout,
        MaxOutputBytes = MaxOutputBytes,
    };
}

/// <summary>Configures one <c>act</c> command.</summary>
public sealed class ActOptions : OutlineOptions
{
    /// <summary>Gets or sets a working directory that overrides the client's for this command.</summary>
    public string? WorkingDirectory { get; set; }

    /// <summary>Gets or sets variables overlaid on the client's environment for this command.</summary>
    public IReadOnlyDictionary<string, string>? Environment { get; set; }

    /// <summary>Gets or sets a bound on the command; <see langword="null"/> waits for ever.</summary>
    public TimeSpan? Timeout { get; set; }

    /// <summary>
    /// Gets or sets the most standard output the command may write before it is
    /// stopped. <see langword="null"/> selects <see cref="RunOptions.Defaults.MaxOutputBytes"/>.
    /// </summary>
    public int? MaxOutputBytes { get; set; }

    /// <summary>Gets or sets the persistent session to act in; it is required.</summary>
    public string? SessionId { get; set; }

    /// <summary>Gets or sets the interaction to perform; the CLI's default is a click.</summary>
    public BrowserAction? Action { get; set; }

    /// <summary>Gets or sets the text, key, or option the action needs.</summary>
    public Option<string> Value { get; set; }

    /// <summary>Returns this command's own process settings.</summary>
    /// <returns>The process settings.</returns>
    internal RunOptions ProcessSettings() => new()
    {
        WorkingDirectory = WorkingDirectory,
        Environment = Environment,
        Timeout = Timeout,
        MaxOutputBytes = MaxOutputBytes,
    };
}

/// <summary>Configures one <c>dump</c> command.</summary>
public sealed class DumpOptions : TreeOptions
{
    /// <summary>Gets or sets a working directory that overrides the client's for this command.</summary>
    public string? WorkingDirectory { get; set; }

    /// <summary>Gets or sets variables overlaid on the client's environment for this command.</summary>
    public IReadOnlyDictionary<string, string>? Environment { get; set; }

    /// <summary>Gets or sets a bound on the command; <see langword="null"/> waits for ever.</summary>
    public TimeSpan? Timeout { get; set; }

    /// <summary>
    /// Gets or sets the most standard output the command may write before it is
    /// stopped. <see langword="null"/> selects <see cref="RunOptions.Defaults.MaxOutputBytes"/>.
    /// </summary>
    public int? MaxOutputBytes { get; set; }

    /// <summary>Gets or sets the representation to extract; the CLI's default is markdown.</summary>
    public DumpFormat? Format { get; set; }

    /// <summary>Gets or sets a value indicating whether duplicate text the compressor would drop is kept.</summary>
    public bool NoPrune { get; set; }

    /// <summary>Gets or sets a value indicating whether a partial extraction fails instead of being reported.</summary>
    public bool Strict { get; set; }

    /// <summary>Gets or sets the length below which a block is dropped.</summary>
    public Option<int> MinWords { get; set; }

    /// <summary>Returns this command's own process settings.</summary>
    /// <returns>The process settings.</returns>
    internal RunOptions ProcessSettings() => new()
    {
        WorkingDirectory = WorkingDirectory,
        Environment = Environment,
        Timeout = Timeout,
        MaxOutputBytes = MaxOutputBytes,
    };
}

/// <summary>Configures one <c>bench</c> command.</summary>
public sealed class BenchOptions : RunOptions
{
    /// <summary>Gets or sets a value indicating whether each element's geometry is rendered.</summary>
    public bool Geometry { get; set; }
}

/// <summary>Configures one <c>setup</c> command.</summary>
public sealed class SetupOptions : RunOptions
{
    /// <summary>Gets or sets a value indicating whether the managed browser is downloaded even when one is present.</summary>
    public bool Force { get; set; }

    /// <summary>Gets or sets the Chromium build to install: the shell by default, or the full build.</summary>
    public ChromeVariant? Chrome { get; set; }
}

/// <summary>Configures one <c>doctor</c> command.</summary>
public sealed class DoctorOptions : RunOptions
{
    /// <summary>Gets or sets a value indicating whether the report is one JSON object.</summary>
    public bool Json { get; set; }
}

/// <summary>Configures one <c>stats</c> command.</summary>
public sealed class StatsOptions : RunOptions
{
    /// <summary>Gets or sets how many metric records are aggregated.</summary>
    public Option<int> Limit { get; set; }

    /// <summary>Gets or sets a value indicating whether the report is one JSON object.</summary>
    public bool Json { get; set; }
}

/// <summary>Configures one <c>update</c> command.</summary>
public sealed class UpdateOptions : RunOptions
{
    /// <summary>
    /// Gets or sets a value indicating whether the release channel is asked for
    /// the latest version without replacing this client's binary. It is the only
    /// mode the client runs.
    /// </summary>
    public bool Check { get; set; }
}

/// <summary>Configures one <c>close</c> command.</summary>
public sealed class CloseOptions : RunOptions
{
    /// <summary>Gets or sets the persistent session to stop; it is required.</summary>
    public string? SessionId { get; set; }
}

/// <summary>Configures the MCP server this client starts.</summary>
public sealed class McpOptions : RunOptions
{
    /// <summary>Gets or sets an existing Chromium's DevTools endpoint to drive.</summary>
    public Option<string> CdpUrl { get; set; }

    /// <summary>Gets or sets an existing Firefox's WebDriver BiDi endpoint to drive.</summary>
    public Option<string> BidiUrl { get; set; }

    /// <summary>Gets or sets the browser profile directory to use.</summary>
    public Option<string> UserDataDir { get; set; }

    /// <summary>Gets or sets the directory that confines cookie and storage state files.</summary>
    public Option<string> StorageStateRoot { get; set; }

    /// <summary>Gets or sets the directory that confines uploads, downloads, and PDFs.</summary>
    public Option<string> FileRoot { get; set; }
}

/// <summary>The timeouts, framing limits, and identity of a managed MCP client.</summary>
public sealed class McpClientOptions
{
    /// <summary>The revision this client asks for, which the pinned server negotiates.</summary>
    public const string PreferredProtocolVersion = "2025-06-18";

    /// <summary>Gets or sets the bound on one request; 125 seconds is the default.</summary>
    public TimeSpan? RequestTimeout { get; set; }

    /// <summary>Gets or sets the bound on the initialize handshake; 20 seconds is the default.</summary>
    public TimeSpan? InitializeTimeout { get; set; }

    /// <summary>Gets or sets how long the server may take to exit before it is signalled; 5 seconds is the default.</summary>
    public TimeSpan? ShutdownTimeout { get; set; }

    /// <summary>Gets or sets the most bytes one outgoing message may take; 1 MiB is the default.</summary>
    public int? MaxLineBytes { get; set; }

    /// <summary>
    /// Gets or sets the most bytes one incoming message may take; 64 MiB is the
    /// default. A server line past it fails the connection instead of being
    /// buffered.
    /// </summary>
    public int? MaxResponseLineBytes { get; set; }

    /// <summary>Gets or sets the implementation name sent in initialize.</summary>
    public string? ClientName { get; set; }

    /// <summary>Gets or sets the implementation version sent in initialize.</summary>
    public string? ClientVersion { get; set; }

    /// <summary>
    /// Gets or sets the revision to request. <see langword="null"/> selects
    /// <see cref="PreferredProtocolVersion"/>, and the SDK's own negotiation is
    /// retried once when the server refuses it.
    /// </summary>
    public string? ProtocolVersion { get; set; }

    /// <summary>Gets or sets a sink for the SDK's own diagnostics.</summary>
    public Action<string, JsonElement>? DiagnosticSink { get; set; }

    /// <summary>The version this package reports when the caller sets none.</summary>
    /// <remarks>
    /// Three parts, not four: the assembly identity carries a revision that a
    /// release number does not, and an MCP server reads this string as the
    /// client's release.
    /// </remarks>
    /// <returns>The major, minor, and build number of the assembly.</returns>
    private static string PackageVersion()
    {
        Version? version = typeof(McpClientOptions).Assembly.GetName().Version;
        return version is null ? "0.0.0" : $"{version.Major}.{version.Minor}.{version.Build}";
    }

    /// <summary>Returns a copy with every unset setting replaced by its default.</summary>
    /// <returns>The effective settings.</returns>
    internal McpClientOptions WithDefaults()
    {
        McpClientOptions effective = new()
        {
            RequestTimeout = RequestTimeout ?? TimeSpan.FromSeconds(125),
            InitializeTimeout = InitializeTimeout ?? TimeSpan.FromSeconds(20),
            ShutdownTimeout = ShutdownTimeout ?? TimeSpan.FromSeconds(5),
            MaxLineBytes = MaxLineBytes ?? 1 << 20,
            MaxResponseLineBytes = MaxResponseLineBytes ?? 64 << 20,
            ClientName = string.IsNullOrEmpty(ClientName) ? "flashbrowse-dotnet" : ClientName,
            ClientVersion = ClientVersion ?? PackageVersion(),
            ProtocolVersion = string.IsNullOrEmpty(ProtocolVersion) ? PreferredProtocolVersion : ProtocolVersion,
            DiagnosticSink = DiagnosticSink,
        };
        if (effective.MaxResponseLineBytes < effective.MaxLineBytes)
        {
            effective.MaxResponseLineBytes = effective.MaxLineBytes;
        }
        return effective;
    }
}
