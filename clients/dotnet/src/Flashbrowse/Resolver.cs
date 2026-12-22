using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace Flashbrowse;

/// <summary>
/// The environment one client runs its commands in: this process's, then the
/// client's, then the call's.
/// </summary>
internal sealed class ClientEnvironment
{
    private readonly Dictionary<string, string> _values;

    /// <summary>Initializes a new instance of the <see cref="ClientEnvironment"/> class.</summary>
    /// <param name="values">The process's environment, keyed by name.</param>
    internal ClientEnvironment(Dictionary<string, string> values)
    {
        _values = values;
    }

    /// <summary>Reads one variable.</summary>
    /// <param name="name">The variable's name.</param>
    /// <returns>Its value, or <see langword="null"/> when it is unset.</returns>
    /// <remarks>
    /// Windows stores an environment block with its own casing, commonly
    /// <c>Path</c> for <c>PATH</c>, so a miss is retried without case there.
    /// </remarks>
    internal string? this[string name]
    {
        get
        {
            if (_values.TryGetValue(name, out string? value))
            {
                return value;
            }
            if (!OperatingSystem.IsWindows())
            {
                return null;
            }
            foreach (KeyValuePair<string, string> entry in _values)
            {
                if (string.Equals(entry.Key, name, StringComparison.OrdinalIgnoreCase))
                {
                    return entry.Value;
                }
            }
            return null;
        }
    }

    /// <summary>Builds the environment a client's commands run in.</summary>
    /// <param name="overlay">The client's own variables.</param>
    /// <returns>The environment.</returns>
    internal static ClientEnvironment For(IReadOnlyDictionary<string, string>? overlay)
    {
        Dictionary<string, string> values = new(StringComparer.Ordinal);
        foreach (System.Collections.DictionaryEntry entry in System.Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string name && entry.Value is string value)
            {
                values[name] = value;
            }
        }
        if (overlay is not null)
        {
            foreach (KeyValuePair<string, string> entry in overlay)
            {
                values[entry.Key] = entry.Value;
            }
        }
        return new ClientEnvironment(values);
    }

    /// <summary>Overlays more variables on this environment.</summary>
    /// <param name="overlay">The variables to apply, or <see langword="null"/>.</param>
    /// <returns>The environment a command runs in.</returns>
    internal ClientEnvironment With(IReadOnlyDictionary<string, string>? overlay)
    {
        if (overlay is null || overlay.Count == 0)
        {
            return this;
        }
        Dictionary<string, string> values = new(_values, StringComparer.Ordinal);
        foreach (KeyValuePair<string, string> entry in overlay)
        {
            values[entry.Key] = entry.Value;
        }
        return new ClientEnvironment(values);
    }

    /// <summary>Returns this environment as the sorted list a child process expects.</summary>
    /// <returns>Sorted <c>NAME=value</c> entries, so two runs agree on the order.</returns>
    internal IReadOnlyList<string> ToList()
    {
        List<string> names = new(_values.Keys);
        names.Sort(StringComparer.Ordinal);
        return names.Select(name => name + "=" + _values[name]).ToList();
    }
}

/// <summary>
/// Finds, verifies, and if necessary downloads the native executable.
/// </summary>
/// <remarks>
/// Resolution order, mirroring the npm wrapper with a download in place of the
/// per-platform packages:
/// <list type="number">
/// <item><description>the configured path, or <c>FLASHBROWSE_BIN</c>;</description></item>
/// <item><description>a managed copy in the cache, re-hashed against the pin;</description></item>
/// <item><description><c>flashbrowse</c> on <c>PATH</c>, skipping an npm JavaScript shim;</description></item>
/// <item><description>the pinned archive for this platform, downloaded, verified, extracted, and verified again.</description></item>
/// </list>
/// </remarks>
internal sealed class Resolver
{
    /// <summary>The most unsigned download this client will buffer.</summary>
    private const long MaxArchiveBytes = 64L << 20;

    private const int DownloadChunk = 256 << 10;

    private const string UserAgent = "flashbrowse-dotnet";

    private const string CacheEnvironmentName = "FLASHBROWSE_DOTNET_CACHE";

    private const string DownloadBaseEnvironmentName = "FLASHBROWSE_DOWNLOAD_BASE_URL";

    /// <summary>The first bytes of a package-manager wrapper, which must never be run.</summary>
    private static readonly byte[][] JavaScriptShims =
    {
        "#!/usr/bin/env node"u8.ToArray(),
        "#!/usr/bin/node"u8.ToArray(),
        "@echo off"u8.ToArray(),
        "@ECHO off"u8.ToArray(),
    };

    private readonly FlashbrowseOptions _options;

    /// <summary>Initializes a new instance of the <see cref="Resolver"/> class.</summary>
    /// <param name="options">The client's options.</param>
    internal Resolver(FlashbrowseOptions options)
    {
        _options = options;
        Platform = HostPlatform.Current;
        Glibc = () => Platform.Glibc;
        Pin = options.Pin ?? Flashbrowse.Pin.Load();
        Environment = ClientEnvironment.For(options.Environment);
    }

    /// <summary>Gets the platform this resolver serves; tests replace it to name an unsupported one.</summary>
    internal HostPlatform Platform { get; set; }

    /// <summary>Gets the native release this client drives.</summary>
    internal Pin Pin { get; }

    /// <summary>Gets the environment this client's commands run in.</summary>
    internal ClientEnvironment Environment { get; }

    /// <summary>Gets or sets the glibc probe, which tests replace.</summary>
    internal Func<(string Version, bool Found)> Glibc { get; set; } = static () => (string.Empty, false);

    /// <summary>Gets or sets the transport a download uses, which tests point at a loopback server.</summary>
    internal HttpMessageHandler? DownloadHandler { get; set; }

    /// <summary>Returns the executable a command would run, installing the pinned archive when nothing is installed.</summary>
    /// <param name="cancellationToken">Ends the resolution, including its download.</param>
    /// <returns>The path of the executable to run.</returns>
    internal async Task<string> ResolveAsync(CancellationToken cancellationToken)
    {
        string? configured = ConfiguredPath();
        if (!string.IsNullOrEmpty(configured))
        {
            bool namesAPath = Path.IsPathRooted(configured) ||
                              configured.Contains('/') ||
                              configured.Contains('\\');
            return namesAPath ? Path.GetFullPath(configured, WorkDirectory()) : ResolveBare(configured!);
        }
        string? cached = CachedBinary();
        if (cached is not null)
        {
            return cached;
        }
        string? found = FindOnPath();
        if (found is not null)
        {
            return found;
        }
        return await InstallAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Gets the base relative paths are resolved against.</summary>
    /// <returns>The client's working directory, or this process's.</returns>
    internal string WorkDirectory()
    {
        if (!string.IsNullOrEmpty(_options.WorkingDirectory))
        {
            return _options.WorkingDirectory!;
        }
        return System.IO.Directory.GetCurrentDirectory();
    }

    /// <summary>Returns the executable the caller named, if any.</summary>
    /// <returns>The configured path, the variable's value, or <see langword="null"/>.</returns>
    internal string? ConfiguredPath()
    {
        if (!string.IsNullOrEmpty(_options.BinaryPath))
        {
            return _options.BinaryPath;
        }
        string? fromEnvironment = Environment["FLASHBROWSE_BIN"];
        return string.IsNullOrEmpty(fromEnvironment) ? null : fromEnvironment;
    }

    /// <summary>Gets the directory that holds managed binaries.</summary>
    /// <returns>The cache root.</returns>
    internal string CacheRoot()
    {
        if (!string.IsNullOrEmpty(_options.CacheDirectory))
        {
            return _options.CacheDirectory!;
        }
        string? explicitCache = Environment[CacheEnvironmentName];
        if (!string.IsNullOrEmpty(explicitCache))
        {
            return explicitCache!;
        }
        return Path.Combine(LocalDataRoot(Platform.OsName, Environment), "flashbrowse-dotnet");
    }

    /// <summary>Gets the directory that holds the pinned executable for this platform.</summary>
    /// <param name="asset">The pinned archive.</param>
    /// <returns>The install root.</returns>
    internal string InstallRoot(Asset asset) => Path.Combine(CacheRoot(), Pin.Tag, asset.Os + "-" + asset.Arch);

    /// <summary>
    /// Returns the local application data root the pin's operating system uses:
    /// <c>%LOCALAPPDATA%</c> on Windows, <c>$XDG_CACHE_HOME</c> or
    /// <c>~/.cache</c> elsewhere.
    /// </summary>
    /// <param name="osName">The pin's name for the operating system.</param>
    /// <returns>The root directory.</returns>
    internal string LocalDataRoot(string osName) => LocalDataRoot(osName, Environment);

    /// <summary>Returns the local application data root for an environment.</summary>
    /// <param name="osName">The pin's name for the operating system.</param>
    /// <param name="environment">The environment to read.</param>
    /// <returns>The root directory.</returns>
    internal static string LocalDataRoot(string osName, ClientEnvironment environment)
    {
        if (string.Equals(osName, "windows", StringComparison.Ordinal))
        {
            string? localAppData = environment["LOCALAPPDATA"];
            if (!string.IsNullOrEmpty(localAppData))
            {
                return localAppData!;
            }
            return Path.Combine(HomeDirectory(environment), "AppData", "Local");
        }
        string? xdgCache = environment["XDG_CACHE_HOME"];
        if (!string.IsNullOrEmpty(xdgCache))
        {
            return xdgCache!;
        }
        return Path.Combine(HomeDirectory(environment), ".cache");
    }

    /// <summary>Returns the user's home directory, as a child's environment reports it.</summary>
    /// <param name="environment">The environment to read.</param>
    /// <returns>The home directory.</returns>
    internal static string HomeDirectory(ClientEnvironment environment)
    {
        string? home = environment["HOME"];
        if (!string.IsNullOrEmpty(home))
        {
            return home!;
        }
        string? profile = environment["USERPROFILE"];
        if (!string.IsNullOrEmpty(profile))
        {
            return profile!;
        }
        return System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile);
    }

    /// <summary>Returns the verified managed copy, removing one that does not match the pin.</summary>
    /// <returns>The cached executable, or <see langword="null"/> when there is none to run.</returns>
    /// <exception cref="DependencyException">A mismatched copy could not be replaced.</exception>
    internal string? CachedBinary()
    {
        Asset? asset = Pin.AssetFor(Platform.OsName, Platform.ArchName);
        if (asset is null)
        {
            return null;
        }
        string candidate = Path.Combine(InstallRoot(asset), asset.Executable);
        if (!File.Exists(candidate))
        {
            return null;
        }
        string digest = FileDigest(candidate);
        if (string.Equals(digest, asset.BinarySha256, StringComparison.Ordinal))
        {
            MakeExecutable(candidate);
            return candidate;
        }
        try
        {
            File.Delete(candidate);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new DependencyException(
                $"the cached flashbrowse executable {candidate} does not match the pin and could not be replaced: {error.Message}");
        }
        return null;
    }

    /// <summary>
    /// Finds a bare configured name on the client's own <c>PATH</c>.
    /// </summary>
    /// <remarks>
    /// <c>Process.Start</c> resolves a bare name against this process's
    /// environment, while every command runs in the client's. Left to the
    /// runtime, a name the client's environment does not name could still run,
    /// and one it does name could fail to start.
    /// </remarks>
    /// <param name="name">The configured executable name.</param>
    /// <returns>The absolute path to run.</returns>
    /// <exception cref="BinaryNotFoundException">The client's <c>PATH</c> does not hold it.</exception>
    internal string ResolveBare(string name)
    {
        string? found = FindExecutable(name);
        if (found is not null)
        {
            return found;
        }
        throw new BinaryNotFoundException(
            $"the configured flashbrowse executable \"{name}\" is not on the PATH the client's environment defines. " +
            "Set FlashbrowseOptions.BinaryPath or FLASHBROWSE_BIN to an absolute path, or name that directory in " +
            "FlashbrowseOptions.Environment[\"PATH\"]")
        {
            BinaryPath = name,
        };
    }

    /// <summary>Finds one executable name on the client's <c>PATH</c>.</summary>
    /// <param name="name">The name to look for.</param>
    /// <returns>Its absolute path, or <see langword="null"/>.</returns>
    internal string? FindExecutable(string name)
    {
        bool windows = string.Equals(Platform.OsName, "windows", StringComparison.Ordinal);
        List<string> names = new() { name };
        if (windows && Path.GetExtension(name).Length == 0)
        {
            names.AddRange(new[] { name + ".exe", name + ".bat", name + ".cmd" });
        }
        foreach (string directory in DirectoriesOnPath())
        {
            foreach (string candidateName in names)
            {
                string candidate = Path.Combine(directory, candidateName);
                if (!File.Exists(candidate))
                {
                    continue;
                }
                if (!windows && !CanExecute(candidate))
                {
                    continue;
                }
                return Path.GetFullPath(candidate);
            }
        }
        return null;
    }

    /// <summary>Returns every directory the client's <c>PATH</c> names, in order.</summary>
    /// <returns>The directories, with a relative entry resolved against the client's working directory.</returns>
    private IEnumerable<string> DirectoriesOnPath()
    {
        foreach (string raw in (Environment["PATH"] ?? string.Empty).Split(Path.PathSeparator))
        {
            if (raw.Length == 0)
            {
                continue;
            }
            yield return Path.IsPathRooted(raw) ? raw : Path.Combine(WorkDirectory(), raw);
        }
    }

    /// <summary>Looks for the real executable on <c>PATH</c>, refusing a JavaScript shim.</summary>
    /// <returns>The executable, or <see langword="null"/> when there is none.</returns>
    /// <exception cref="BinaryNotFoundException">The only candidate on <c>PATH</c> is a shim.</exception>
    internal string? FindOnPath()
    {
        bool windows = string.Equals(Platform.OsName, "windows", StringComparison.Ordinal);
        string[] names = windows
            ? new[] { "flashbrowse.exe", "flashbrowse.bat", "flashbrowse" }
            : new[] { "flashbrowse" };
        bool sawShim = false;
        foreach (string directory in DirectoriesOnPath())
        {
            foreach (string name in names)
            {
                string candidate = Path.Combine(directory, name);
                if (!File.Exists(candidate))
                {
                    continue;
                }
                if (!windows && !CanExecute(candidate))
                {
                    continue;
                }
                if (IsJavaScriptShim(candidate))
                {
                    sawShim = true;
                    continue;
                }
                return Path.GetFullPath(candidate);
            }
        }
        if (sawShim)
        {
            throw new BinaryNotFoundException(
                "the flashbrowse command on PATH is an npm JavaScript shim. Install the platform package, " +
                "or set FlashbrowseOptions.BinaryPath or FLASHBROWSE_BIN to the native executable")
            {
                BinaryPath = "flashbrowse",
            };
        }
        return null;
    }

    /// <summary>Downloads, verifies, extracts, and installs the pinned archive, and returns its executable.</summary>
    /// <param name="cancellationToken">Ends the download.</param>
    /// <returns>The installed executable's path.</returns>
    internal async Task<string> InstallAsync(CancellationToken cancellationToken)
    {
        Asset? asset = Pin.AssetFor(Platform.OsName, Platform.ArchName);
        if (asset is null)
        {
            throw new BinaryNotFoundException(
                $"the pinned release {Pin.Tag} publishes no archive for {Platform.OsName}/{Platform.ArchName}. " +
                "Set FlashbrowseOptions.BinaryPath or FLASHBROWSE_BIN to a flashbrowse executable.")
            {
                BinaryPath = HostPlatform.ExecutableName(Platform.OsName),
            };
        }
        CheckGlibc(asset);
        byte[] archive = await DownloadAsync(asset, cancellationToken).ConfigureAwait(false);
        byte[] executable = Extract(asset, archive);
        string digest = Convert.ToHexString(SHA256.HashData(executable)).ToLowerInvariant();
        if (!string.Equals(digest, asset.BinarySha256, StringComparison.Ordinal))
        {
            throw new VerificationException(
                $"the executable inside {asset.Name} hashes to {digest}, the pin says {asset.BinarySha256}")
            {
                BinaryPath = asset.Executable,
            };
        }
        return InstallBytes(asset, executable);
    }

    /// <summary>Refuses a Linux archive this host's glibc is too old for, naming both versions.</summary>
    /// <param name="asset">The pinned archive.</param>
    /// <exception cref="BinaryNotFoundException">The host's glibc is older than the archive requires.</exception>
    internal void CheckGlibc(Asset asset)
    {
        if (string.IsNullOrEmpty(asset.MinGlibc))
        {
            return;
        }
        (string version, bool found) = Glibc();
        if (!found)
        {
            throw new BinaryNotFoundException(
                $"the {asset.Name} archive links against glibc {asset.MinGlibc}, and this host reports none. " +
                "Set FlashbrowseOptions.BinaryPath or FLASHBROWSE_BIN to a compatible executable.")
            {
                BinaryPath = asset.Executable,
            };
        }
        if (HostPlatform.TryParseGlibcVersion(asset.MinGlibc!, out int required) &&
            HostPlatform.TryParseGlibcVersion(version, out int actual) &&
            actual < required)
        {
            throw new BinaryNotFoundException(
                $"the bundled flashbrowse binary requires glibc {asset.MinGlibc} or newer; this host has {version} " +
                "(detected). Set FlashbrowseOptions.BinaryPath or FLASHBROWSE_BIN to a compatible executable.")
            {
                BinaryPath = asset.Executable,
                StderrTail = $"The bundled Linux binary requires glibc {asset.MinGlibc} or newer.",
            };
        }
    }

    /// <summary>Fetches an archive, checking its length and digest while it streams.</summary>
    /// <param name="asset">The pinned archive.</param>
    /// <param name="cancellationToken">Ends the download.</param>
    /// <returns>The archive's bytes, which are known to match the pin.</returns>
    internal async Task<byte[]> DownloadAsync(Asset asset, CancellationToken cancellationToken)
    {
        string? baseUrl = _options.DownloadBaseUrl;
        if (string.IsNullOrEmpty(baseUrl))
        {
            baseUrl = Environment[DownloadBaseEnvironmentName];
        }
        string url = Pin.ArchiveUrl(asset, baseUrl);
        HttpMessageHandler? injected = DownloadHandler;
        using HttpMessageHandler? owned = injected is null ? new SocketsHttpHandler() : null;
        using HttpClient client = new(injected ?? owned!, disposeHandler: false)
        {
            Timeout = _options.DownloadTimeout ?? RunOptions.Defaults.DownloadTimeout,
        };
        using HttpRequestMessage request = new(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd(UserAgent);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));
        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The caller's own cancellation is not a download failure: the
            // documented type for it is OperationCanceledException.
            throw;
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or IOException)
        {
            throw new BinaryNotFoundException($"could not download {asset.Name} from {url}: {error.Message}", error);
        }
        using (response)
        {
            if (response.StatusCode != HttpStatusCode.OK)
            {
                throw new BinaryNotFoundException(
                    $"could not download {asset.Name}: HTTP {(int)response.StatusCode} from {url}");
            }
            if (response.Content.Headers.ContentLength is long length && length > asset.Size)
            {
                throw new VerificationException($"{asset.Name} is {length} bytes, the pin says {asset.Size}")
                {
                    BinaryPath = asset.Executable,
                };
            }
            MemoryStream buffer = new();
            using IncrementalHash digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using Stream body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            byte[] chunk = new byte[DownloadChunk];
            long received = 0;
            while (true)
            {
                int read = await body.ReadAsync(chunk, cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }
                received += read;
                if (received > asset.Size || received > MaxArchiveBytes)
                {
                    throw new VerificationException($"{asset.Name} sent more than the pinned {asset.Size} bytes")
                    {
                        BinaryPath = asset.Executable,
                    };
                }
                digest.AppendData(chunk, 0, read);
                buffer.Write(chunk, 0, read);
            }
            if (received != asset.Size)
            {
                throw new VerificationException($"{asset.Name} arrived with {received} bytes, the pin says {asset.Size}")
                {
                    BinaryPath = asset.Executable,
                };
            }
            string actual = Convert.ToHexString(digest.GetHashAndReset()).ToLowerInvariant();
            if (!string.Equals(actual, asset.Sha256, StringComparison.Ordinal))
            {
                throw new VerificationException($"{asset.Name} hashes to {actual}, the pin says {asset.Sha256}")
                {
                    BinaryPath = asset.Executable,
                };
            }
            return buffer.ToArray();
        }
    }

    /// <summary>Returns the executable inside an archive.</summary>
    /// <param name="asset">The pinned archive.</param>
    /// <param name="archive">The archive's bytes.</param>
    /// <returns>The executable's bytes.</returns>
    internal static byte[] Extract(Asset asset, byte[] archive)
    {
        if (string.Equals(asset.Format, "zip", StringComparison.Ordinal))
        {
            try
            {
                using ZipArchive bundle = new(new MemoryStream(archive), ZipArchiveMode.Read);
                foreach (ZipArchiveEntry member in bundle.Entries)
                {
                    if (!string.Equals(Path.GetFileName(member.FullName), asset.Executable, StringComparison.Ordinal))
                    {
                        continue;
                    }
                    using Stream source = member.Open();
                    return ReadAll(source);
                }
            }
            catch (InvalidDataException error)
            {
                throw new VerificationException($"{asset.Name} is not a readable zip archive: {error.Message}");
            }
        }
        else
        {
            try
            {
                using GZipStream bundle = new(new MemoryStream(archive), CompressionMode.Decompress);
                using TarReader members = new(bundle, leaveOpen: false);
                while (members.GetNextEntry(copyData: false) is { } entry)
                {
                    if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile))
                    {
                        continue;
                    }
                    if (!string.Equals(Path.GetFileName(entry.Name), asset.Executable, StringComparison.Ordinal))
                    {
                        continue;
                    }
                    return ReadAll(entry.DataStream ?? Stream.Null);
                }
            }
            catch (InvalidDataException error)
            {
                throw new VerificationException($"{asset.Name} is not a readable tar.gz archive: {error.Message}");
            }
        }
        throw new VerificationException($"{asset.Name} carries no file named {asset.Executable}")
        {
            BinaryPath = asset.Executable,
        };
    }

    /// <summary>Writes a verified executable into the cache, atomically, and returns its path.</summary>
    /// <param name="asset">The pinned archive.</param>
    /// <param name="contents">The executable's bytes.</param>
    /// <returns>The installed executable's path.</returns>
    internal string InstallBytes(Asset asset, byte[] contents)
    {
        string directory = InstallRoot(asset);
        try
        {
            Directory.CreateDirectory(directory);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new DependencyException($"could not create the flashbrowse cache directory {directory}: {error.Message}");
        }
        string destination = Path.Combine(directory, asset.Executable);
        string temporary = Path.Combine(directory, ".flashbrowse-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (FileStream stream = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(contents, 0, contents.Length);
                stream.Flush(flushToDisk: true);
            }
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(
                    temporary,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                    UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }
            File.Move(temporary, destination, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            TryDelete(temporary);
            throw new DependencyException($"could not install the flashbrowse executable {destination}: {error.Message}");
        }
        return destination;
    }

    /// <summary>Gives a managed copy the execute bit it needs, where the platform has one.</summary>
    /// <param name="candidate">The executable's path.</param>
    internal static void MakeExecutable(string candidate)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        try
        {
            UnixFileMode mode = File.GetUnixFileMode(candidate);
            const UnixFileMode execute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
            if ((mode & execute) != execute)
            {
                File.SetUnixFileMode(candidate, mode | execute);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A copy that cannot be marked runnable fails when it is started,
            // which reports the reason better than this could.
        }
    }

    /// <summary>Returns the SHA-256 digest of a file, read in chunks.</summary>
    /// <param name="path">The file to hash.</param>
    /// <returns>The digest as lowercase hexadecimal.</returns>
    internal static string FileDigest(string path)
    {
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, DownloadChunk);
        using IncrementalHash digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[DownloadChunk];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            digest.AppendData(buffer, 0, read);
        }
        return Convert.ToHexString(digest.GetHashAndReset()).ToLowerInvariant();
    }

    /// <summary>Reports whether a file starts with a package-manager wrapper's preamble.</summary>
    /// <param name="candidate">The candidate's path.</param>
    /// <returns><see langword="true"/> when the file is a JavaScript shim.</returns>
    private static bool IsJavaScriptShim(string candidate)
    {
        try
        {
            using FileStream stream = new(candidate, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            byte[] prefix = new byte[256];
            int read = 0;
            while (read < prefix.Length)
            {
                int chunk = stream.Read(prefix, read, prefix.Length - read);
                if (chunk == 0)
                {
                    break;
                }
                read += chunk;
            }
            ReadOnlySpan<byte> head = prefix.AsSpan(0, read);
            foreach (byte[] shim in JavaScriptShims)
            {
                if (head.StartsWith(shim))
                {
                    return true;
                }
            }
            return false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Reports whether a file carries any execute bit.</summary>
    /// <param name="candidate">The file's path.</param>
    /// <returns><see langword="true"/> when it is executable.</returns>
    private static bool CanExecute(string candidate)
    {
        if (OperatingSystem.IsWindows())
        {
            return true;
        }
        try
        {
            UnixFileMode mode = File.GetUnixFileMode(candidate);
            return (mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Reads a stream to its end.</summary>
    /// <param name="source">The stream to read.</param>
    /// <returns>What it held.</returns>
    private static byte[] ReadAll(Stream source)
    {
        using MemoryStream buffer = new();
        source.CopyTo(buffer);
        return buffer.ToArray();
    }

    /// <summary>Deletes a file, ignoring the absence of one.</summary>
    /// <param name="path">The file to delete.</param>
    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The temporary file is inside the client's own cache directory and
            // a later install replaces it.
        }
    }
}
