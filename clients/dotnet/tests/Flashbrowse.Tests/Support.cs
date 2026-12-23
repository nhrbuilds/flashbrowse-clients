using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Flashbrowse.Tests;

/// <summary>
/// The fakes and helpers every conformance case shares.
/// </summary>
internal static class Support
{
    /// <summary>Returns the flashbrowse-clients checkout these clients live in.</summary>
    /// <returns>The repository root.</returns>
    internal static string RepoRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "spec", "conformance.json")))
            {
                return directory.FullName;
            }
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException($"could not find spec/conformance.json above {AppContext.BaseDirectory}");
    }

    /// <summary>Returns the fake flashbrowse executable the cases drive.</summary>
    /// <returns>The executable's path.</returns>
    internal static string FakePath() => FixturePath(0);

    /// <summary>Returns the built <c>flashbrowse-dotnet</c> command.</summary>
    /// <returns>The command's path.</returns>
    internal static string ToolPath() => FixturePath(1);

    /// <summary>Returns an environment with its own home and cache, and this process's PATH.</summary>
    /// <returns>The environment overlay.</returns>
    internal static Dictionary<string, string> IsolatedEnvironment()
    {
        string baseDirectory = NewDirectory();
        string home = Path.Combine(baseDirectory, "home");
        string cache = Path.Combine(baseDirectory, "cache");
        Directory.CreateDirectory(home);
        Directory.CreateDirectory(cache);
        string path = Environment.GetEnvironmentVariable("PATH") ?? "/usr/bin:/bin";
        Dictionary<string, string> environment = new(StringComparer.Ordinal)
        {
            ["PATH"] = path,
            ["HOME"] = home,
            ["USERPROFILE"] = home,
            ["XDG_CACHE_HOME"] = cache,
        };
        // The fake is a .NET executable, and a command's environment is
        // replaced entirely, so it needs the runtime root this test host runs
        // on: a machine whose SDK is not in the global install directory has no
        // other way to find it.
        string? dotnetRoot = DotnetRoot();
        if (dotnetRoot is not null)
        {
            environment["DOTNET_ROOT"] = dotnetRoot;
        }
        return environment;
    }

    /// <summary>Returns the .NET installation this test host runs on.</summary>
    /// <returns>The runtime root, or <see langword="null"/> when it cannot be told.</returns>
    private static string? DotnetRoot()
    {
        DirectoryInfo? runtime = new DirectoryInfo(System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory());
        DirectoryInfo? root = runtime.Parent?.Parent?.Parent;
        return root is not null && Directory.Exists(Path.Combine(root.FullName, "shared"))
            ? root.FullName
            : null;
    }

    /// <summary>Returns an options object pointed at the fake executable.</summary>
    /// <param name="environment">The environment overlay.</param>
    /// <param name="record">Where the fake records its invocations.</param>
    /// <param name="mode">The fake's behaviour.</param>
    /// <returns>The options.</returns>
    internal static FlashbrowseOptions FakeOptions(
        Dictionary<string, string> environment,
        string record,
        string mode = "record")
    {
        Dictionary<string, string> overlay = new(environment, StringComparer.Ordinal)
        {
            ["FLASHBROWSE_FAKE_RECORD"] = record,
            ["FLASHBROWSE_FAKE_MODE"] = mode,
        };
        return new FlashbrowseOptions { BinaryPath = FakePath(), Environment = overlay };
    }

    /// <summary>Returns a client pointed at the fake executable.</summary>
    /// <param name="environment">The environment overlay.</param>
    /// <param name="record">Where the fake records its invocations.</param>
    /// <param name="mode">The fake's behaviour.</param>
    /// <returns>The client.</returns>
    internal static FlashbrowseClient FakeClient(
        Dictionary<string, string> environment,
        string record,
        string mode = "record") => new(FakeOptions(environment, record, mode));

    /// <summary>Returns a path the fake appends its invocations to.</summary>
    /// <returns>The recorder path.</returns>
    internal static string RecorderPath() => Path.Combine(NewDirectory(), "records.jsonl");

    /// <summary>Returns a fresh directory.</summary>
    /// <returns>The directory's path.</returns>
    internal static string NewDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), "flashbrowse-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>Reads everything the fake recorded.</summary>
    /// <param name="path">The recorder path.</param>
    /// <returns>One entry per invocation.</returns>
    internal static List<JsonObject> Invocations(string path)
    {
        List<JsonObject> entries = new();
        string directory = Path.GetDirectoryName(path) ?? ".";
        string name = Path.GetFileName(path);
        List<string> files = Directory.Exists(directory)
            ? Directory.GetFiles(directory, name + ".*").OrderBy(file => file, StringComparer.Ordinal).ToList()
            : new List<string>();
        if (File.Exists(path))
        {
            files.Insert(0, path);
        }
        foreach (string file in files)
        {
            entries.AddRange(Parse(file));
        }
        return entries;
    }

    /// <summary>Parses one record file.</summary>
    /// <param name="path">The file.</param>
    /// <returns>One entry per recorded invocation.</returns>
    private static List<JsonObject> Parse(string path)
    {
        List<JsonObject> entries = new();
        foreach (string line in File.ReadAllLines(path))
        {
            if (line.Length == 0)
            {
                continue;
            }
            if (JsonNode.Parse(line) is JsonObject entry)
            {
                entries.Add(entry);
            }
        }
        return entries;
    }

    /// <summary>Returns the arguments of the most recent invocation.</summary>
    /// <param name="path">The recorder path.</param>
    /// <returns>The argv, without the executable's path.</returns>
    internal static List<string> LastArgv(string path)
    {
        List<JsonObject> entries = Invocations(path);
        if (entries.Count == 0)
        {
            throw new InvalidOperationException($"the fake recorded no invocation in {path}");
        }
        return entries[^1]["argv"]!.AsArray().Select(node => node!.GetValue<string>()).ToList();
    }

    /// <summary>Installs a runnable copy of the fake under a name, with the sidecars its runtime needs.</summary>
    /// <param name="directory">Where to install it.</param>
    /// <param name="name">The executable's file name.</param>
    /// <returns>The installed executable's path.</returns>
    internal static string InstallFake(string directory, string name)
    {
        Directory.CreateDirectory(directory);
        string source = FakePath();
        string root = Path.GetDirectoryName(source)!;
        string destination = Path.Combine(directory, name);
        File.Copy(source, destination, overwrite: true);
        foreach (string sidecar in Directory.GetFiles(root, "FakeFlashbrowse.*"))
        {
            File.Copy(sidecar, Path.Combine(directory, Path.GetFileName(sidecar)), overwrite: true);
        }
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                destination,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
        return destination;
    }

    /// <summary>Builds a tar.gz shaped like a published archive, holding one executable.</summary>
    /// <param name="executable">The executable's bytes.</param>
    /// <param name="name">The file name inside the archive.</param>
    /// <returns>The archive's bytes.</returns>
    internal static byte[] Archive(byte[] executable, string name)
    {
        using MemoryStream buffer = new();
        using (GZipStream gzip = new(buffer, CompressionLevel.Optimal, leaveOpen: true))
        using (TarWriter writer = new(gzip, TarEntryFormat.Pax, leaveOpen: true))
        {
            PaxTarEntry readme = new(TarEntryType.RegularFile, "README.md")
            {
                DataStream = new MemoryStream("# flashbrowse\n"u8.ToArray()),
                Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
            };
            writer.WriteEntry(readme);
            PaxTarEntry entry = new(TarEntryType.RegularFile, name)
            {
                DataStream = new MemoryStream(executable),
                Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
            };
            writer.WriteEntry(entry);
        }
        return buffer.ToArray();
    }

    /// <summary>Builds a pin describing one archive for this platform.</summary>
    /// <param name="archive">The archive's bytes.</param>
    /// <param name="executable">The executable inside it.</param>
    /// <param name="minGlibc">The oldest glibc the executable needs, or <see langword="null"/>.</param>
    /// <returns>The pin.</returns>
    internal static Pin TestPin(byte[] archive, byte[] executable, string? minGlibc = null) => new()
    {
        Schema = 1,
        Repository = "nhrbuilds/flashbrowse",
        Tag = "v0.0.1",
        Version = "0.0.1",
        ReleaseUrl = "https://example.invalid/v0.0.1",
        Assets = new[]
        {
            new Asset
            {
                Name = "flashbrowse-fixture.tar.gz",
                Os = HostPlatform.Current.OsName,
                Arch = HostPlatform.Current.ArchName,
                Format = "tar.gz",
                Executable = HostPlatform.Current.OsName == "windows" ? "flashbrowse.exe" : "flashbrowse",
                Size = archive.Length,
                Sha256 = Digest(archive),
                BinarySha256 = Digest(executable),
                MinGlibc = minGlibc,
            },
        },
    };

    /// <summary>Returns the SHA-256 digest of some bytes, as lowercase hexadecimal.</summary>
    /// <param name="data">The bytes.</param>
    /// <returns>The digest.</returns>
    internal static string Digest(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    /// <summary>Returns where a managed copy of an asset lives under a cache root.</summary>
    /// <param name="cacheRoot">The cache root.</param>
    /// <param name="pin">The pin.</param>
    /// <param name="asset">The asset.</param>
    /// <returns>The executable's path.</returns>
    internal static string CachedExecutable(string cacheRoot, Pin pin, Asset asset) =>
        Path.Combine(cacheRoot, pin.Tag, asset.Os + "-" + asset.Arch, asset.Executable);

    /// <summary>Serves one file over loopback HTTP, and returns its base URL.</summary>
    /// <param name="fileName">The name the file is served under.</param>
    /// <param name="contents">The file's bytes.</param>
    /// <returns>The base URL.</returns>
    internal static string ServeFile(string fileName, byte[] contents)
    {
        TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Task.Run(async () =>
        {
            while (true)
            {
                TcpClient client;
                try
                {
                    client = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
                catch (SocketException)
                {
                    return;
                }
                _ = Task.Run(() => AnswerAsync(client, fileName, contents));
            }
        });
        return $"http://127.0.0.1:{port}";
    }

    /// <summary>Starts a loopback server that records the path of every request and answers 200.</summary>
    /// <returns>The server, which the caller disposes.</returns>
    internal static RecordingServer StartRecordingServer() => new();

    /// <summary>Returns whether a process is still running.</summary>
    /// <param name="pid">The process id.</param>
    /// <returns><see langword="true"/> while it runs.</returns>
    internal static bool IsRunning(int pid)
    {
        try
        {
            using Process process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Describes a process's state, for a failure that says it outlived a signal.</summary>
    /// <param name="pid">The process id.</param>
    /// <returns>The fields that decide whether a signal should have ended it.</returns>
    internal static string Describe(int pid)
    {
        string path = $"/proc/{pid}/status";
        if (!File.Exists(path))
        {
            return $"{pid}: not in /proc";
        }
        try
        {
            IEnumerable<string> fields = File.ReadAllLines(path).Where(line =>
                line.StartsWith("Name:", StringComparison.Ordinal) ||
                line.StartsWith("State:", StringComparison.Ordinal) ||
                line.StartsWith("PPid:", StringComparison.Ordinal) ||
                line.StartsWith("SigIgn:", StringComparison.Ordinal) ||
                line.StartsWith("SigCgt:", StringComparison.Ordinal));
            return $"{pid}: " + string.Join(" | ", fields);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return $"{pid}: unreadable ({error.Message})";
        }
    }

    /// <summary>Waits for a process to be gone.</summary>
    /// <param name="pid">The process id.</param>
    /// <param name="within">The most time to wait.</param>
    /// <returns><see langword="true"/> when it is gone.</returns>
    internal static bool WaitGone(int pid, TimeSpan within)
    {
        DateTime deadline = DateTime.UtcNow + within;
        while (DateTime.UtcNow < deadline)
        {
            if (!IsRunning(pid))
            {
                return true;
            }
            Thread.Sleep(20);
        }
        return !IsRunning(pid);
    }

    /// <summary>Returns the id of a process that has already exited.</summary>
    /// <returns>The dead pid.</returns>
    internal static int DeadPid()
    {
        using Process process = Process.Start(new ProcessStartInfo(FakePath())
        {
            ArgumentList = { "--version" },
            RedirectStandardOutput = true,
            UseShellExecute = false,
        })!;
        process.WaitForExit();
        return process.Id;
    }

    /// <summary>Returns the native binary the spec cases check against, or reports why it cannot.</summary>
    /// <returns>The binary's path.</returns>
    internal static string RequireBinary()
    {
        string? candidate = Environment.GetEnvironmentVariable("FLASHBROWSE_TEST_BINARY");
        if (!string.IsNullOrEmpty(candidate) && File.Exists(candidate))
        {
            return candidate;
        }
        string? path = Environment.GetEnvironmentVariable("PATH");
        string name = HostPlatform.ExecutableName(HostPlatform.Current.OsName);
        foreach (string directory in (path ?? string.Empty).Split(Path.PathSeparator))
        {
            string candidateOnPath = Path.Combine(directory, name);
            if (File.Exists(candidateOnPath))
            {
                return candidateOnPath;
            }
        }
        if (Environment.GetEnvironmentVariable("FLASHBROWSE_REQUIRE_TEST_DEPS") == "1")
        {
            NUnit.Framework.Assert.Fail(
                "no flashbrowse binary available: set FLASHBROWSE_TEST_BINARY or put one on PATH");
        }
        NUnit.Framework.Assert.Ignore("no flashbrowse binary available (set FLASHBROWSE_TEST_BINARY)");
        return string.Empty;
    }

    /// <summary>Answers one loopback HTTP request with the served file.</summary>
    /// <param name="client">The connection.</param>
    /// <param name="fileName">The served file's name.</param>
    /// <param name="contents">The file's bytes.</param>
    /// <returns>A task that completes when the connection is closed.</returns>
    private static async Task AnswerAsync(TcpClient client, string fileName, byte[] contents)
    {
        using (client)
        using (NetworkStream stream = client.GetStream())
        {
            byte[] buffer = new byte[4096];
            StringBuilder request = new();
            while (!request.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
            {
                int read = await stream.ReadAsync(buffer).ConfigureAwait(false);
                if (read == 0)
                {
                    return;
                }
                request.Append(Encoding.ASCII.GetString(buffer, 0, read));
            }
            string firstLine = request.ToString().Split("\r\n")[0];
            string[] parts = firstLine.Split(' ');
            bool matches = parts.Length > 1 &&
                           parts[1].TrimStart('/').Length > 0 &&
                           string.Equals(parts[1].TrimStart('/'), fileName, StringComparison.Ordinal);
            byte[] body = matches ? contents : "not found"u8.ToArray();
            byte[] head = Encoding.ASCII.GetBytes(
                (matches ? "HTTP/1.1 200 OK\r\n" : "HTTP/1.1 404 Not Found\r\n") +
                $"Content-Length: {body.Length}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(head).ConfigureAwait(false);
            await stream.WriteAsync(body).ConfigureAwait(false);
            await stream.FlushAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Reads one of the fixture paths the test project writes beside itself.</summary>
    /// <param name="index">0 for the fake, 1 for the console command.</param>
    /// <returns>The path.</returns>
    private static string FixturePath(int index)
    {
        string file = Path.Combine(AppContext.BaseDirectory, "fixtures.txt");
        string[] lines = File.ReadAllLines(file);
        string path = lines[index].Trim();
        if (OperatingSystem.IsWindows() && !path.EndsWith(".exe", StringComparison.Ordinal))
        {
            path += ".exe";
        }
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"the fixture {path} was not built", path);
        }
        return path;
    }
}

/// <summary>A loopback HTTP server that records the path of every request and answers 200.</summary>
internal sealed class RecordingServer : IDisposable
{
    private readonly TcpListener _listener;

    private readonly List<string> _paths = new();

    private readonly Task _loop;

    private readonly int _status;

    private readonly string _body;

    /// <summary>Initializes a new instance of the <see cref="RecordingServer"/> class.</summary>
    /// <param name="status">The status every answer carries.</param>
    /// <param name="body">The body every answer carries.</param>
    internal RecordingServer(int status = 200, string body = "ok")
    {
        _status = status;
        _body = body;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        _loop = Task.Run(AcceptAsync);
    }

    /// <summary>Gets the server's port.</summary>
    internal int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>Gets the paths the server has answered.</summary>
    /// <returns>The request paths, oldest first.</returns>
    internal IReadOnlyList<string> Paths
    {
        get
        {
            lock (_paths)
            {
                return _paths.ToList();
            }
        }
    }

    /// <summary>Stops the server.</summary>
    public void Dispose()
    {
        _listener.Stop();
        try
        {
            _loop.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
            // The listener was stopped under the loop.
        }
    }

    /// <summary>Accepts connections until the listener stops.</summary>
    /// <returns>A task that completes when the listener stops.</returns>
    private async Task AcceptAsync()
    {
        while (true)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false);
            }
            catch (Exception error) when (error is ObjectDisposedException or SocketException or InvalidOperationException)
            {
                return;
            }
            _ = Task.Run(() => AnswerAsync(client));
        }
    }

    /// <summary>Answers one connection.</summary>
    /// <param name="client">The connection.</param>
    /// <returns>A task that completes when the connection is closed.</returns>
    private async Task AnswerAsync(TcpClient client)
    {
        using (client)
        using (NetworkStream stream = client.GetStream())
        {
            byte[] buffer = new byte[4096];
            StringBuilder request = new();
            while (!request.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
            {
                int read = await stream.ReadAsync(buffer).ConfigureAwait(false);
                if (read == 0)
                {
                    return;
                }
                request.Append(Encoding.ASCII.GetString(buffer, 0, read));
            }
            string[] parts = request.ToString().Split("\r\n")[0].Split(' ');
            if (parts.Length > 1)
            {
                lock (_paths)
                {
                    _paths.Add(parts[1]);
                }
            }
            byte[] body = Encoding.UTF8.GetBytes(_body);
            byte[] head = Encoding.ASCII.GetBytes(
                $"HTTP/1.1 {_status} {( _status == 200 ? "OK" : "Error")}\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(head).ConfigureAwait(false);
            await stream.WriteAsync(body).ConfigureAwait(false);
            await stream.FlushAsync().ConfigureAwait(false);
        }
    }
}
