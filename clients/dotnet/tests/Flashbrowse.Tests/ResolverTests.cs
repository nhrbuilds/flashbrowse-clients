using System.IO.Compression;
using NUnit.Framework;

namespace Flashbrowse.Tests;

/// <summary>
/// Finding, verifying, and installing the native executable.
/// </summary>
[TestFixture]
public sealed class ResolverTests
{
    /// <summary>A zip archive is extracted, and its executable is verified and installed.</summary>
    [Test]
    public async Task AZipArchiveIsExtracted()
    {
        byte[] executable = File.ReadAllBytes(Support.FakePath());
        byte[] archive = Zip(("flashbrowse", executable), ("README.md", "# flashbrowse\n"u8.ToArray()));
        Pin pin = PinWith(archive, executable, "zip");
        Asset asset = pin.Assets[0];
        string cacheRoot = Path.Combine(Support.NewDirectory(), "cache");
        FlashbrowseClient client = new(new FlashbrowseOptions
        {
            Environment = Support.IsolatedEnvironment(),
            Pin = pin,
            CacheDirectory = cacheRoot,
            DownloadBaseUrl = Support.ServeFile(asset.Name, archive),
        });

        string installed = await client.EnsureBinaryAsync();

        Assert.That(installed, Is.EqualTo(Support.CachedExecutable(cacheRoot, pin, asset)));
        Assert.That(Resolver.FileDigest(installed), Is.EqualTo(asset.BinarySha256));
    }

    /// <summary>A zip without the executable is refused, naming the file.</summary>
    [Test]
    public void AZipWithoutTheExecutableIsRefused()
    {
        byte[] archive = Zip(("other", "nothing"u8.ToArray()));
        Pin pin = PinWith(archive, new byte[] { 1, 2, 3 }, "zip");
        FlashbrowseClient client = new(new FlashbrowseOptions
        {
            Environment = Support.IsolatedEnvironment(),
            Pin = pin,
            CacheDirectory = Path.Combine(Support.NewDirectory(), "cache"),
            DownloadBaseUrl = Support.ServeFile(pin.Assets[0].Name, archive),
        });

        VerificationException error = Assert.ThrowsAsync<VerificationException>(
            async () => await client.EnsureBinaryAsync())!;

        Assert.That(error.Message, Does.Contain("flashbrowse"));
    }

    /// <summary>A tarball without the executable is refused.</summary>
    [Test]
    public void ATarballWithoutTheExecutableIsRefused()
    {
        byte[] archive = Support.Archive("x"u8.ToArray(), "other");
        Pin pin = PinWith(archive, "x"u8.ToArray(), "tar.gz");
        pin.Assets[0].Executable = "flashbrowse";
        FlashbrowseClient client = new(new FlashbrowseOptions
        {
            Environment = Support.IsolatedEnvironment(),
            Pin = pin,
            CacheDirectory = Path.Combine(Support.NewDirectory(), "cache"),
            DownloadBaseUrl = Support.ServeFile(pin.Assets[0].Name, archive),
        });

        VerificationException error = Assert.ThrowsAsync<VerificationException>(
            async () => await client.EnsureBinaryAsync())!;

        Assert.That(error.Message, Does.Contain("flashbrowse"));
    }

    /// <summary>An executable nested in a directory inside the archive is found.</summary>
    [Test]
    public async Task ANestedExecutableIsFound()
    {
        byte[] executable = File.ReadAllBytes(Support.FakePath());
        byte[] archive = Support.Archive(executable, "bin/flashbrowse");
        Pin pin = PinWith(archive, executable, "tar.gz");
        string cacheRoot = Path.Combine(Support.NewDirectory(), "cache");
        FlashbrowseClient client = new(new FlashbrowseOptions
        {
            Environment = Support.IsolatedEnvironment(),
            Pin = pin,
            CacheDirectory = cacheRoot,
            DownloadBaseUrl = Support.ServeFile(pin.Assets[0].Name, archive),
        });

        Assert.That(await client.EnsureBinaryAsync(), Does.EndWith("flashbrowse"));
    }

    /// <summary>An archive that is not the format it claims is refused.</summary>
    [Test]
    public void AnUnreadableArchiveIsRefused()
    {
        byte[] archive = "not a tarball"u8.ToArray();
        Pin pin = PinWith(archive, "x"u8.ToArray(), "tar.gz");
        FlashbrowseClient client = new(new FlashbrowseOptions
        {
            Environment = Support.IsolatedEnvironment(),
            Pin = pin,
            CacheDirectory = Path.Combine(Support.NewDirectory(), "cache"),
            DownloadBaseUrl = Support.ServeFile(pin.Assets[0].Name, archive),
        });

        Assert.ThrowsAsync<VerificationException>(async () => await client.EnsureBinaryAsync());
    }

    /// <summary>A download the server does not have is reported with the status.</summary>
    [Test]
    public void AMissingDownloadIsReportedWithItsStatus()
    {
        Pin pin = PinWith("0123456789"u8.ToArray(), "x"u8.ToArray(), "tar.gz");
        FlashbrowseClient client = new(new FlashbrowseOptions
        {
            Environment = Support.IsolatedEnvironment(),
            Pin = pin,
            CacheDirectory = Path.Combine(Support.NewDirectory(), "cache"),
            DownloadBaseUrl = Support.ServeFile("different-name.tar.gz", "body"u8.ToArray()),
        });

        BinaryNotFoundException error = Assert.ThrowsAsync<BinaryNotFoundException>(
            async () => await client.EnsureBinaryAsync())!;

        Assert.That(error.Message, Does.Contain("404"));
    }

    /// <summary>An unreachable download host is reported rather than retried.</summary>
    [Test]
    public void AnUnreachableDownloadHostIsReported()
    {
        Pin pin = PinWith("0123456789"u8.ToArray(), "x"u8.ToArray(), "tar.gz");
        FlashbrowseClient client = new(new FlashbrowseOptions
        {
            Environment = Support.IsolatedEnvironment(),
            Pin = pin,
            CacheDirectory = Path.Combine(Support.NewDirectory(), "cache"),
            DownloadBaseUrl = "http://127.0.0.1:1",
            DownloadTimeout = TimeSpan.FromSeconds(2),
        });

        Assert.ThrowsAsync<BinaryNotFoundException>(async () => await client.EnsureBinaryAsync());
    }

    /// <summary>A corrupted cache entry is removed before the download that replaces it.</summary>
    [Test]
    public void ACorruptedCacheEntryIsRemovedWhenTheDownloadFails()
    {
        byte[] executable = File.ReadAllBytes(Support.FakePath());
        byte[] archive = Support.Archive(executable, "flashbrowse");
        Pin pin = PinWith(archive, executable, "tar.gz");
        Asset asset = pin.Assets[0];
        string cacheRoot = Path.Combine(Support.NewDirectory(), "cache");
        string cached = Support.CachedExecutable(cacheRoot, pin, asset);
        Directory.CreateDirectory(Path.GetDirectoryName(cached)!);
        File.WriteAllText(cached, "tampered");
        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        environment["PATH"] = Support.NewDirectory();
        FlashbrowseClient client = new(new FlashbrowseOptions
        {
            Environment = environment,
            Pin = pin,
            CacheDirectory = cacheRoot,
            DownloadBaseUrl = Support.ServeFile("nothing.tar.gz", "body"u8.ToArray()),
        });

        Assert.ThrowsAsync<BinaryNotFoundException>(async () => await client.ResolveBinaryAsync());
        Assert.That(File.Exists(cached), Is.False, "the corrupted entry survived");
    }

    /// <summary>A managed copy that lost its execute bits is made runnable again.</summary>
    [Test]
    public async Task AManagedCopyIsMadeRunnable()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Ignore("Unix file modes decide executability");
            return;
        }
        byte[] executable = File.ReadAllBytes(Support.FakePath());
        byte[] archive = Support.Archive(executable, "flashbrowse");
        Pin pin = PinWith(archive, executable, "tar.gz");
        Asset asset = pin.Assets[0];
        string cacheRoot = Path.Combine(Support.NewDirectory(), "cache");
        string cached = Support.CachedExecutable(cacheRoot, pin, asset);
        Support.InstallFake(Path.GetDirectoryName(cached)!, asset.Executable);
        File.SetUnixFileMode(cached, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        FlashbrowseClient client = new(new FlashbrowseOptions
        {
            Environment = Support.IsolatedEnvironment(),
            Pin = pin,
            CacheDirectory = cacheRoot,
        });

        string resolved = await client.ResolveBinaryAsync();

        Assert.That(resolved, Is.EqualTo(cached));
        Assert.That(
            File.GetUnixFileMode(resolved) & UnixFileMode.UserExecute,
            Is.EqualTo(UnixFileMode.UserExecute));
    }

    /// <summary>The cache directory comes from <c>FLASHBROWSE_DOTNET_CACHE</c>.</summary>
    [Test]
    public void TheCacheDirectoryComesFromTheEnvironment()
    {
        string cacheDirectory = Path.Combine(Support.NewDirectory(), "managed");
        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        environment["FLASHBROWSE_DOTNET_CACHE"] = cacheDirectory;
        FlashbrowseClient client = new(new FlashbrowseOptions { Environment = environment });

        Assert.That(client.Resolver.CacheRoot(), Is.EqualTo(cacheDirectory));
    }

    /// <summary>The cache directory falls back to the platform's local data directory.</summary>
    [Test]
    public void TheCacheDirectoryFallsBackToTheLocalDataRoot()
    {
        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        FlashbrowseClient client = new(new FlashbrowseOptions { Environment = environment });

        Assert.That(
            client.Resolver.CacheRoot(),
            Is.EqualTo(Path.Combine(environment["XDG_CACHE_HOME"], "flashbrowse-dotnet")));
    }

    /// <summary>The download base URL comes from <c>FLASHBROWSE_DOWNLOAD_BASE_URL</c>.</summary>
    [Test]
    public async Task TheDownloadBaseUrlComesFromTheEnvironment()
    {
        byte[] executable = File.ReadAllBytes(Support.FakePath());
        byte[] archive = Support.Archive(executable, "flashbrowse");
        Pin pin = PinWith(archive, executable, "tar.gz");
        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        environment["FLASHBROWSE_DOWNLOAD_BASE_URL"] = Support.ServeFile(pin.Assets[0].Name, archive);
        FlashbrowseClient client = new(new FlashbrowseOptions
        {
            Environment = environment,
            Pin = pin,
            CacheDirectory = Path.Combine(Support.NewDirectory(), "cache"),
        });

        Assert.That(await client.EnsureBinaryAsync(), Does.EndWith("flashbrowse"));
    }

    /// <summary>A configured path without a directory is resolved on the client's own PATH.</summary>
    [Test]
    public async Task ABareConfiguredNameIsResolvedOnTheClientsPath()
    {
        string directory = Support.NewDirectory();
        string installed = Support.InstallFake(directory, "flashbrowse");
        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        environment["PATH"] = directory;
        FlashbrowseClient client = new(new FlashbrowseOptions
        {
            BinaryPath = "flashbrowse",
            Environment = environment,
        });

        Assert.That(await client.ResolveBinaryAsync(), Is.EqualTo(Path.GetFullPath(installed)));
    }

    /// <summary>A bare configured name off the client's PATH is refused, naming it.</summary>
    [Test]
    public void ABareConfiguredNameOffTheClientsPathIsRefused()
    {
        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        environment["PATH"] = Support.NewDirectory();
        FlashbrowseClient client = new(new FlashbrowseOptions
        {
            BinaryPath = "flashbrowse",
            Environment = environment,
        });

        BinaryNotFoundException error = Assert.ThrowsAsync<BinaryNotFoundException>(
            async () => await client.ResolveBinaryAsync())!;

        Assert.That(error.BinaryPath, Is.EqualTo("flashbrowse"));
    }

    /// <summary>A relative configured path is resolved against the working directory.</summary>
    [Test]
    public async Task ARelativeConfiguredPathIsResolvedAgainstTheWorkingDirectory()
    {
        string directory = Support.NewDirectory();
        string executable = Support.InstallFake(directory, "flashbrowse");
        FlashbrowseClient client = new(new FlashbrowseOptions
        {
            BinaryPath = "./flashbrowse",
            WorkingDirectory = directory,
            Environment = Support.IsolatedEnvironment(),
        });

        Assert.That(await client.ResolveBinaryAsync(), Is.EqualTo(Path.GetFullPath(executable)));
    }

    /// <summary>A path entry that names a directory is skipped.</summary>
    [Test]
    public async Task APathEntryThatIsADirectoryIsSkipped()
    {
        string empty = Support.NewDirectory();
        Directory.CreateDirectory(Path.Combine(empty, "flashbrowse"));
        string real = Support.InstallFake(Support.NewDirectory(), "flashbrowse");
        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        environment["PATH"] = empty + Path.PathSeparator + Path.GetDirectoryName(real);
        FlashbrowseClient client = new(new FlashbrowseOptions { Environment = environment });

        Assert.That(await client.ResolveBinaryAsync(), Is.EqualTo(real));
    }

    /// <summary>An empty path entry is ignored rather than read as this directory.</summary>
    [Test]
    public async Task AnEmptyPathEntryIsIgnored()
    {
        string real = Support.InstallFake(Support.NewDirectory(), "flashbrowse");
        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        environment["PATH"] = Path.PathSeparator + Path.GetDirectoryName(real);
        FlashbrowseClient client = new(new FlashbrowseOptions { Environment = environment });

        Assert.That(await client.ResolveBinaryAsync(), Is.EqualTo(real));
    }

    /// <summary>A platform the pin publishes nothing for is refused, naming both halves.</summary>
    [Test]
    public void AnUnpublishedPlatformIsRefused()
    {
        FlashbrowseClient client = new(new FlashbrowseOptions { Environment = Support.IsolatedEnvironment() });
        client.Resolver.Platform = new HostPlatform("linux", "riscv64", () => ("2.39", true));

        BinaryNotFoundException error = Assert.ThrowsAsync<BinaryNotFoundException>(
            async () => await client.EnsureBinaryAsync())!;

        Assert.That(error.Message, Does.Contain("linux"));
        Assert.That(error.Message, Does.Contain("riscv64"));
        Assert.That(error.BinaryPath, Is.EqualTo("flashbrowse"));
    }

    /// <summary>A Linux archive with no glibc on the host is refused.</summary>
    [Test]
    public void AMissingHostGlibcIsRefused()
    {
        byte[] executable = File.ReadAllBytes(Support.FakePath());
        byte[] archive = Support.Archive(executable, "flashbrowse");
        Pin pin = PinWith(archive, executable, "tar.gz", minGlibc: "2.39");
        FlashbrowseClient client = new(new FlashbrowseOptions
        {
            Environment = Support.IsolatedEnvironment(),
            Pin = pin,
            CacheDirectory = Path.Combine(Support.NewDirectory(), "cache"),
            DownloadBaseUrl = "http://127.0.0.1:1",
            DownloadTimeout = TimeSpan.FromSeconds(1),
        });
        client.Resolver.Glibc = () => (string.Empty, false);

        BinaryNotFoundException error = Assert.ThrowsAsync<BinaryNotFoundException>(
            async () => await client.EnsureBinaryAsync())!;

        Assert.That(error.Message, Does.Contain("2.39"));
        Assert.That(error.Message, Does.Contain("reports none"));
    }

    /// <summary>A new enough glibc lets the install proceed.</summary>
    [Test]
    public async Task ANewEnoughGlibcIsAccepted()
    {
        byte[] executable = File.ReadAllBytes(Support.FakePath());
        byte[] archive = Support.Archive(executable, "flashbrowse");
        Pin pin = PinWith(archive, executable, "tar.gz", minGlibc: "2.17");
        FlashbrowseClient client = new(new FlashbrowseOptions
        {
            Environment = Support.IsolatedEnvironment(),
            Pin = pin,
            CacheDirectory = Path.Combine(Support.NewDirectory(), "cache"),
            DownloadBaseUrl = Support.ServeFile(pin.Assets[0].Name, archive),
        });
        client.Resolver.Glibc = () => ("2.39", true);

        Assert.That(await client.EnsureBinaryAsync(), Does.EndWith("flashbrowse"));
    }

    /// <summary>The install root is the cache, the tag, and the platform.</summary>
    [Test]
    public void TheInstallRootFollowsTheTagAndPlatform()
    {
        Pin pin = Support.TestPin(new byte[] { 1 }, new byte[] { 1 });
        string cacheRoot = Path.Combine(Support.NewDirectory(), "cache");
        FlashbrowseClient client = new(new FlashbrowseOptions
        {
            Environment = Support.IsolatedEnvironment(),
            Pin = pin,
            CacheDirectory = cacheRoot,
        });
        Asset asset = pin.Assets[0];

        Assert.That(
            client.Resolver.InstallRoot(asset),
            Is.EqualTo(Path.Combine(cacheRoot, pin.Tag, asset.Os + "-" + asset.Arch)));
    }

    /// <summary>A pin with no assets is refused when it is parsed.</summary>
    [Test]
    public void APinWithNoAssetsIsRefused()
    {
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => Pin.Parse("{\"schema\":1,\"tag\":\"v1.0.0\",\"version\":\"1.0.0\",\"assets\":[]}"u8.ToArray()))!;

        Assert.That(error.Message, Does.Contain("assets"));
    }

    /// <summary>A pin without a tag is refused when it is parsed.</summary>
    [Test]
    public void APinWithoutATagIsRefused()
    {
        Assert.Throws<InvalidOperationException>(
            () => Pin.Parse("{\"schema\":1,\"assets\":[{\"name\":\"a\"}]}"u8.ToArray()));
    }

    /// <summary>A pin that is not JSON is refused, naming the format.</summary>
    [Test]
    public void APinThatIsNotJsonIsRefused()
    {
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => Pin.Parse("{not json"u8.ToArray()))!;

        Assert.That(error.Message, Does.Contain("not valid JSON"));
    }

    /// <summary>The bundled pin is the release this package drives.</summary>
    [Test]
    public void TheBundledPinIsThePinnedRelease()
    {
        Pin pin = Pin.Load();

        // The tag is read from the bundled pin rather than written here, so a
        // re-pin does not need a test edit; what this case guards is that the
        // package ships a pin that parses and names this repository.
        Assert.That(pin.Tag, Does.StartWith("v"));
        Assert.That(pin.Version, Is.EqualTo(pin.Tag.TrimStart('v')));
        Assert.That(pin.Repository, Is.EqualTo("nhrbuilds/flashbrowse"));
        Assert.That(pin.Assets, Has.Count.EqualTo(5));
    }

    /// <summary>An archive is downloaded from the release, or from a mirror's base URL.</summary>
    [Test]
    public void TheArchiveUrlFollowsTheMirror()
    {
        Pin pin = Pin.Load();
        Asset asset = pin.AssetFor("linux", "x86_64")!;

        Assert.That(
            pin.ArchiveUrl(asset, null),
            Is.EqualTo($"https://github.com/nhrbuilds/flashbrowse/releases/download/{pin.Tag}/{asset.Name}"));
        Assert.That(pin.ArchiveUrl(asset, "https://mirror.invalid/base/"), Is.EqualTo($"https://mirror.invalid/base/{asset.Name}"));
    }

    /// <summary>The pin names one archive per platform, and none for a machine it never publishes one for.</summary>
    [Test]
    public void ThePinServesOnlyPublishedPlatforms()
    {
        Pin pin = Pin.Load();

        Assert.That(pin.AssetFor("linux", "x86_64")!.Executable, Is.EqualTo("flashbrowse"));
        Assert.That(pin.AssetFor("windows", "x86_64")!.Executable, Is.EqualTo("flashbrowse.exe"));
        Assert.That(pin.AssetFor("linux", "riscv64"), Is.Null);
        Assert.That(pin.AssetFor("freebsd", "x86_64"), Is.Null);
    }

    /// <summary>Builds a pin for one archive of the current platform.</summary>
    /// <param name="archive">The archive's bytes.</param>
    /// <param name="executable">The executable's bytes.</param>
    /// <param name="format">The archive format.</param>
    /// <param name="minGlibc">The oldest glibc the executable needs.</param>
    /// <returns>The pin.</returns>
    private static Pin PinWith(byte[] archive, byte[] executable, string format, string? minGlibc = null)
    {
        Pin pin = Support.TestPin(archive, executable, minGlibc);
        pin.Assets[0].Format = format;
        pin.Assets[0].Name = format == "zip" ? "flashbrowse-fixture.zip" : "flashbrowse-fixture.tar.gz";
        return pin;
    }

    /// <summary>A caller's cancellation is a cancellation, not a download failure.</summary>
    [Test]
    public void ACancelledDownloadIsACancellation()
    {
        byte[] executable = File.ReadAllBytes(Support.FakePath());
        byte[] archive = Support.Archive(executable, "flashbrowse");
        Pin pin = PinWith(archive, executable, "tar.gz");
        Asset asset = pin.Assets[0];
        // A server that accepts the connection and answers nothing: the only
        // thing that can end the request is the caller's own token.
        using System.Net.Sockets.TcpListener silent = new(System.Net.IPAddress.Loopback, 0);
        silent.Start();
        int port = ((System.Net.IPEndPoint)silent.LocalEndpoint).Port;
        List<System.Net.Sockets.TcpClient> held = new();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                System.Net.Sockets.TcpClient client;
                try
                {
                    client = await silent.AcceptTcpClientAsync().ConfigureAwait(false);
                }
                catch (Exception error) when (error is ObjectDisposedException or System.Net.Sockets.SocketException)
                {
                    return;
                }
                lock (held)
                {
                    held.Add(client);
                }
            }
        });
        Resolver resolver = new(new FlashbrowseOptions
        {
            Environment = Support.IsolatedEnvironment(),
            Pin = pin,
            CacheDirectory = Path.Combine(Support.NewDirectory(), "cache"),
            DownloadBaseUrl = $"http://127.0.0.1:{port}",
        });
        using CancellationTokenSource cancel = new(TimeSpan.FromMilliseconds(250));
        try
        {
            Exception cancelled = Assert.CatchAsync(
                async () => await resolver.DownloadAsync(asset, cancel.Token))!;
            Assert.That(cancelled, Is.InstanceOf<OperationCanceledException>(), cancelled.GetType().Name);
            Assert.That(cancelled, Is.Not.InstanceOf<FlashbrowseException>());
        }
        finally
        {
            lock (held)
            {
                foreach (System.Net.Sockets.TcpClient client in held)
                {
                    client.Dispose();
                }
            }
        }
    }

    /// <summary>Builds a zip archive holding the given members.</summary>
    /// <param name="members">The members, as a name and its bytes.</param>
    /// <returns>The archive's bytes.</returns>
    private static byte[] Zip(params (string Name, byte[] Contents)[] members)
    {
        using MemoryStream buffer = new();
        using (ZipArchive archive = new(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string name, byte[] contents) in members)
            {
                using Stream entry = archive.CreateEntry(name).Open();
                entry.Write(contents, 0, contents.Length);
            }
        }
        return buffer.ToArray();
    }
}
