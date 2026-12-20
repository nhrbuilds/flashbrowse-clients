using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Flashbrowse;

/// <summary>The JSON record a <c>--session-id</c> leaves behind.</summary>
internal sealed class SessionRecord
{
    /// <summary>Gets or sets the record's schema version.</summary>
    [JsonPropertyName("schema")]
    public int Schema { get; set; }

    /// <summary>Gets or sets the engine whose browser the record names.</summary>
    [JsonPropertyName("engine")]
    public string Engine { get; set; } = string.Empty;

    /// <summary>Gets or sets the browser's process id, or 0 when the session is attached to a running browser.</summary>
    [JsonPropertyName("pid")]
    public int Pid { get; set; }

    /// <summary>Gets or sets the browser's DevTools endpoint, for an attached session.</summary>
    [JsonPropertyName("browser_ws_url")]
    public string BrowserWsUrl { get; set; } = string.Empty;

    /// <summary>Gets or sets the target the session drives, for an attached session.</summary>
    [JsonPropertyName("target_id")]
    public string TargetId { get; set; } = string.Empty;
}

/// <summary>
/// The persistent session bookkeeping the client keeps beside the CLI's own:
/// record paths, an exclusive open lock, and the tab an attached session points
/// at.
/// </summary>
internal static class Sessions
{
    /// <summary>The newest record shape this client reads.</summary>
    internal const int SupportedSchema = 4;

    /// <summary>How long a lock file may go un-restamped before it is treated as abandoned.</summary>
    internal static readonly TimeSpan LockStale = TimeSpan.FromSeconds(30);

    /// <summary>How often a held lock is restamped.</summary>
    internal static readonly TimeSpan LockHeartbeat = TimeSpan.FromSeconds(5);

    /// <summary>The bound on the DevTools request that closes an attached session's tab.</summary>
    internal static readonly TimeSpan AttachedCloseTimeout = TimeSpan.FromSeconds(5);

    private static readonly ConcurrentDictionary<string, string> Reservations = new(StringComparer.Ordinal);

    /// <summary>Gets or sets the check that decides whether a record names a running session; tests replace it.</summary>
    internal static Func<SessionRecord?, bool> RecordLive { get; set; } = record =>
    {
        if (record is null || record.Pid <= 0 || !ProcessAlive(record.Pid))
        {
            return false;
        }
        string engine = string.Equals(record.Engine, "firefox", StringComparison.Ordinal) ? "firefox" : "chrome";
        return PidBelongsToBrowser(record.Pid, engine);
    };

    /// <summary>Returns the directory the CLI keeps session records in.</summary>
    /// <param name="environment">The environment to read.</param>
    /// <param name="osName">The pin's name for the operating system.</param>
    /// <returns>The record directory.</returns>
    internal static string Root(ClientEnvironment environment, string osName) =>
        Path.Combine(Resolver.LocalDataRoot(osName, environment), "flashbrowse");

    /// <summary>
    /// Returns the record path for a session id, or <see langword="null"/> when
    /// the id is not one the CLI accepts and therefore one this client does not
    /// manage.
    /// </summary>
    /// <param name="sessionId">The session id.</param>
    /// <param name="environment">The environment to read.</param>
    /// <param name="osName">The pin's name for the operating system.</param>
    /// <param name="workingDirectory">The base a relative environment path is resolved against.</param>
    /// <returns>The record path, or <see langword="null"/>.</returns>
    internal static string? PersistentPath(
        string sessionId,
        ClientEnvironment environment,
        string osName,
        string? workingDirectory)
    {
        if (!ValidId(sessionId))
        {
            return null;
        }
        string root = Root(environment, osName);
        if (!Path.IsPathRooted(root))
        {
            root = Path.Combine(
                workingDirectory ?? Directory.GetCurrentDirectory(),
                root);
        }
        return Path.GetFullPath(Path.Combine(root, "sessions", sessionId + ".json"));
    }

    /// <summary>Reports whether the CLI would manage an id: 1 to 64 ASCII letters, digits, underscores, or hyphens.</summary>
    /// <param name="sessionId">The session id.</param>
    /// <returns><see langword="true"/> when the id is one the CLI manages.</returns>
    internal static bool ValidId(string sessionId)
    {
        if (string.IsNullOrEmpty(sessionId) || sessionId.Length > 64)
        {
            return false;
        }
        foreach (char character in sessionId)
        {
            bool allowed = character is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '-';
            if (!allowed)
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>Reads a session record, or <see langword="null"/> when there is none.</summary>
    /// <param name="path">The record's path.</param>
    /// <returns>The record, or <see langword="null"/>.</returns>
    /// <exception cref="SessionException">The record exists but cannot be read.</exception>
    internal static SessionRecord? ReadRecord(string path)
    {
        string contents;
        try
        {
            contents = File.ReadAllText(path);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new SessionException($"could not read the persistent session file {path}: {error.Message}");
        }
        try
        {
            return JsonSerializer.Deserialize<SessionRecord>(contents);
        }
        catch (JsonException)
        {
            throw new SessionException(
                $"could not read the persistent session file {path}. Remove it to continue.");
        }
    }

    /// <summary>Reports whether a record file exists.</summary>
    /// <param name="path">The record's path.</param>
    /// <returns><see langword="true"/> when the file exists.</returns>
    internal static bool RecordExists(string path) => File.Exists(path);

    /// <summary>Records what this process is doing with a session id.</summary>
    /// <param name="path">The record's path.</param>
    /// <param name="state">The state to record.</param>
    internal static void Reserve(string path, string state) => Reservations[path] = state;

    /// <summary>Forgets what this process was doing with a session id.</summary>
    /// <param name="path">The record's path.</param>
    internal static void Release(string path) => Reservations.TryRemove(path, out _);

    /// <summary>Returns what this process is doing with a session id.</summary>
    /// <param name="path">The record's path.</param>
    /// <returns>The state, or <see langword="null"/> when this process holds nothing.</returns>
    internal static string? Reservation(string path) =>
        Reservations.TryGetValue(path, out string? state) ? state : null;

    /// <summary>Reports whether a pid exists and could be signalled.</summary>
    /// <param name="pid">The process id.</param>
    /// <returns><see langword="true"/> when the process is running.</returns>
    internal static bool ProcessAlive(int pid)
    {
        if (pid <= 0)
        {
            return false;
        }
        try
        {
            using Process process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Returns the process's start time as <c>/proc</c> reports it, which tells a live process from a recycled pid.</summary>
    /// <param name="pid">The process id.</param>
    /// <returns>The start time, or an empty string when the platform cannot report one.</returns>
    internal static string ProcessStartTime(int pid)
    {
        if (!OperatingSystem.IsLinux() || pid <= 0)
        {
            return string.Empty;
        }
        try
        {
            string stat = File.ReadAllText($"/proc/{pid.ToString(CultureInfo.InvariantCulture)}/stat");
            int end = stat.LastIndexOf(')');
            if (end < 0)
            {
                return string.Empty;
            }
            string[] fields = stat[(end + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length < 20)
            {
                return string.Empty;
            }
            return long.TryParse(fields[19], NumberStyles.Integer, CultureInfo.InvariantCulture, out _)
                ? fields[19]
                : string.Empty;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return string.Empty;
        }
    }

    /// <summary>Reports whether a live pid is the browser a record names, so a recycled pid is not mistaken for a session.</summary>
    /// <param name="pid">The process id.</param>
    /// <param name="engine">The engine the record names.</param>
    /// <returns><see langword="true"/> when the pid belongs to that engine's browser.</returns>
    internal static bool PidBelongsToBrowser(int pid, string engine)
    {
        string? command = CommandOfProcess(pid);
        if (command is null)
        {
            // A platform with no portable process-name probe: a live pid is the
            // best evidence available, and the native CLI answers the same way.
            return OperatingSystem.IsWindows();
        }
        return CommandMatchesEngine(command, engine);
    }

    /// <summary>Reports whether a process command line names the engine's browser.</summary>
    /// <param name="command">The command line.</param>
    /// <param name="engine">The engine's name.</param>
    /// <returns><see langword="true"/> when it matches.</returns>
    internal static bool CommandMatchesEngine(string command, string engine)
    {
        string lowered = command.ToLowerInvariant();
        return string.Equals(engine, "firefox", StringComparison.Ordinal)
            ? lowered.Contains("firefox", StringComparison.Ordinal)
            : lowered.Contains("chrome", StringComparison.Ordinal) || lowered.Contains("chromium", StringComparison.Ordinal);
    }

    /// <summary>Closes the tab of an attached session over Chrome's DevTools HTTP endpoint.</summary>
    /// <param name="path">The record's path.</param>
    /// <param name="timeout">The bound on the request.</param>
    /// <returns>A task that completes when the tab is closed.</returns>
    /// <exception cref="SessionException">The endpoint answered with a failure, or not at all.</exception>
    internal static async Task CloseAttachedTargetAsync(string path, TimeSpan timeout)
    {
        SessionRecord? record = ReadRecord(path);
        if (record is null || record.Schema > SupportedSchema || record.Pid != 0)
        {
            return;
        }
        if (record.Engine.Length > 0 &&
            !string.Equals(record.Engine, "chrome", StringComparison.Ordinal) &&
            !string.Equals(record.Engine, "chromium", StringComparison.Ordinal))
        {
            return;
        }
        if (record.BrowserWsUrl.Length == 0 || record.TargetId.Length == 0)
        {
            throw new SessionException(
                "the persistent session is attached to a browser, but its target details are missing");
        }
        string? baseUrl = DevtoolsHttpBase(record.BrowserWsUrl);
        if (baseUrl is null)
        {
            return;
        }
        using HttpClient client = new() { Timeout = timeout <= TimeSpan.Zero ? AttachedCloseTimeout : timeout };
        HttpResponseMessage response;
        try
        {
            response = await client.GetAsync(new Uri(baseUrl + "/json/close/" + Uri.EscapeDataString(record.TargetId)))
                .ConfigureAwait(false);
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or UriFormatException)
        {
            throw new SessionException(
                $"could not connect to the attached browser to close its tab: {error.Message}");
        }
        using (response)
        {
            string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound ||
                body.Contains("no target with given id", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            if (response.StatusCode != HttpStatusCode.OK)
            {
                throw new SessionException($"could not close attached browser tab: HTTP {(int)response.StatusCode}");
            }
        }
    }

    /// <summary>Returns the loopback HTTP endpoint that serves the same browser, when the websocket URL names one.</summary>
    /// <param name="wsUrl">The browser's websocket URL.</param>
    /// <returns>The HTTP base URL, or <see langword="null"/>.</returns>
    internal static string? DevtoolsHttpBase(string wsUrl)
    {
        if (!Uri.TryCreate(wsUrl, UriKind.Absolute, out Uri? parsed) || parsed.Scheme != "ws")
        {
            return null;
        }
        string host = parsed.Host;
        if (host.Length > 1 && host[0] == '[' && host[^1] == ']')
        {
            host = host[1..^1];
        }
        if (host is not ("127.0.0.1" or "localhost" or "::1"))
        {
            return null;
        }
        string port = parsed.Port > 0 ? parsed.Port.ToString(CultureInfo.InvariantCulture) : "80";
        return "http://" + (host.Contains(':', StringComparison.Ordinal) ? "[" + host + "]" : host) + ":" + port;
    }

    /// <summary>Returns a process's command line, or <see langword="null"/> when the platform cannot report it.</summary>
    /// <param name="pid">The process id.</param>
    /// <returns>The command line.</returns>
    private static string? CommandOfProcess(int pid)
    {
        if (OperatingSystem.IsLinux())
        {
            try
            {
                return File.ReadAllText($"/proc/{pid.ToString(CultureInfo.InvariantCulture)}/cmdline")
                    .Replace("\0", " ", StringComparison.Ordinal);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
        if (OperatingSystem.IsMacOS())
        {
            try
            {
                using Process ps = Process.Start(new ProcessStartInfo("ps")
                {
                    ArgumentList = { "-p", pid.ToString(CultureInfo.InvariantCulture), "-o", "comm=" },
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                })!;
                string output = ps.StandardOutput.ReadToEnd();
                ps.WaitForExit();
                return output;
            }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                return null;
            }
        }
        return null;
    }
}

/// <summary>An exclusive open lock for one session id.</summary>
internal sealed class SessionLock : IDisposable
{
    private readonly string _path;

    private readonly string _token;

    private readonly Timer _heartbeat;

    private int _released;

    /// <summary>Initializes a new instance of the <see cref="SessionLock"/> class.</summary>
    /// <param name="path">The lock file's path.</param>
    /// <param name="token">This holder's token.</param>
    private SessionLock(string path, string token)
    {
        _path = path;
        _token = token;
        _heartbeat = new Timer(_ => Restamp(), null, Sessions.LockHeartbeat, Sessions.LockHeartbeat);
    }

    /// <summary>Gets the lock file's path.</summary>
    internal string LockPath => _path;

    /// <summary>Takes the lock for a session id, stealing one whose owner is gone.</summary>
    /// <param name="sessionPath">The session record's path.</param>
    /// <returns>The held lock.</returns>
    /// <exception cref="SessionException">Another live process holds the lock.</exception>
    internal static SessionLock Acquire(string sessionPath)
    {
        string lockPath = sessionPath + ".open.lock";
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(lockPath)!);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new SessionException($"could not create the session lock directory: {error.Message}");
        }
        string startTime = Sessions.ProcessStartTime(Environment.ProcessId);
        for (int attempt = 0; attempt < 8; attempt++)
        {
            string token = Guid.NewGuid().ToString("N");
            try
            {
                using (FileStream handle = new(lockPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    byte[] payload = JsonSerializer.SerializeToUtf8Bytes(new LockRecord
                    {
                        Pid = Environment.ProcessId,
                        Token = token,
                        StartTime = startTime,
                    });
                    handle.Write(payload, 0, payload.Length);
                }
                return new SessionLock(lockPath, token);
            }
            catch (IOException) when (File.Exists(lockPath))
            {
                LockRecord? existing = ReadLock(lockPath);
                bool held = existing is not null
                    ? LockHeld(lockPath, existing)
                    : FalseIfStale(lockPath);
                if (held)
                {
                    throw new SessionException("a persistent session with this ID is opening in another process");
                }
                string stale = lockPath + ".stale-" + Guid.NewGuid().ToString("N");
                try
                {
                    File.Move(lockPath, stale, overwrite: true);
                }
                catch (FileNotFoundException)
                {
                    continue;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    throw new SessionException($"could not steal the stale session lock {lockPath}: {error.Message}");
                }
                try
                {
                    File.Delete(stale);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // A leftover renamed file is harmless: the lock path is free.
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                throw new SessionException($"could not create the session lock {lockPath}: {error.Message}");
            }
        }
        throw new SessionException("a persistent session with this ID is opening in another process");
    }

    /// <summary>Releases the lock, but only while this holder still owns it.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _released, 1) != 0)
        {
            return;
        }
        _heartbeat.Dispose();
        LockRecord? record = ReadLock(_path);
        if (record is not null && string.Equals(record.Token, _token, StringComparison.Ordinal))
        {
            try
            {
                File.Delete(_path);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // The lock file expires on its own once it stops being restamped.
            }
        }
    }

    /// <summary>Restampes the lock so a holder that is still working is never stolen.</summary>
    private void Restamp()
    {
        LockRecord? record = ReadLock(_path);
        if (record is null || !string.Equals(record.Token, _token, StringComparison.Ordinal))
        {
            return;
        }
        try
        {
            File.SetLastWriteTimeUtc(_path, DateTime.UtcNow);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The lock is gone, so the next acquire treats it as free.
        }
    }

    /// <summary>Reports whether a lock file is still fresh, when its record cannot be read yet.</summary>
    /// <param name="lockPath">The lock file's path.</param>
    /// <returns><see langword="true"/> when the lock is too new to steal.</returns>
    private static bool FalseIfStale(string lockPath)
    {
        try
        {
            return DateTime.UtcNow - File.GetLastWriteTimeUtc(lockPath) < Sessions.LockStale;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Reports whether a lock's owner is still alive.</summary>
    /// <param name="lockPath">The lock file's path.</param>
    /// <param name="record">The lock's record.</param>
    /// <returns><see langword="true"/> when the lock is held.</returns>
    private static bool LockHeld(string lockPath, LockRecord record)
    {
        if (!Sessions.ProcessAlive(record.Pid))
        {
            return false;
        }
        string actual = Sessions.ProcessStartTime(record.Pid);
        if (record.StartTime.Length > 0 && actual.Length > 0)
        {
            return string.Equals(record.StartTime, actual, StringComparison.Ordinal);
        }
        return FalseIfStale(lockPath);
    }

    /// <summary>Reads a lock file, or reports that it is not readable yet.</summary>
    /// <param name="lockPath">The lock file's path.</param>
    /// <returns>The record, or <see langword="null"/>.</returns>
    private static LockRecord? ReadLock(string lockPath)
    {
        try
        {
            string contents = File.ReadAllText(lockPath);
            LockRecord? record = JsonSerializer.Deserialize<LockRecord>(contents);
            return record is not null && record.Pid > 0 ? record : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            // A new lock file is visible before its owner finishes writing it.
            return null;
        }
    }

    /// <summary>The lock file's payload.</summary>
    private sealed class LockRecord
    {
        /// <summary>Gets or sets the holder's process id.</summary>
        [JsonPropertyName("pid")]
        public int Pid { get; set; }

        /// <summary>Gets or sets the holder's token.</summary>
        [JsonPropertyName("token")]
        public string Token { get; set; } = string.Empty;

        /// <summary>Gets or sets the holder's start time, which tells it from a recycled pid.</summary>
        [JsonPropertyName("startTime")]
        public string StartTime { get; set; } = string.Empty;
    }
}
