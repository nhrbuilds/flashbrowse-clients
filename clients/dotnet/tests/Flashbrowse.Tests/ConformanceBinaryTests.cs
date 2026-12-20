using System.Text.Json.Nodes;
using NUnit.Framework;

namespace Flashbrowse.Tests;

/// <summary>Cases C01 to C10: finding, verifying, and installing the native executable.</summary>
[TestFixture]
public sealed class ConformanceBinaryTests
{
    /// <summary>C01: an explicitly configured executable wins.</summary>
    [Test]
    public async Task C01AnExplicitlyConfiguredExecutableWins()
    {
        string record = Support.RecorderPath();
        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        string competitor = Path.Combine(Support.NewDirectory(), HostPlatform.ExecutableName(HostPlatform.Current.OsName));
        Support.InstallFake(Path.GetDirectoryName(competitor)!, Path.GetFileName(competitor));
        environment["PATH"] = Path.GetDirectoryName(competitor) + Path.PathSeparator + environment["PATH"];

        FlashbrowseOptions options = Support.FakeOptions(environment, record);
        options.CacheDirectory = Path.Combine(Support.NewDirectory(), "cache");
        options.DownloadBaseUrl = "http://127.0.0.1:1";
        options.DownloadTimeout = TimeSpan.FromSeconds(1);
        FlashbrowseClient client = new(options);

        string output = await client.RunAsync(new[] { "--version" });

        Assert.That(output, Is.EqualTo("[\"--version\"]"));
        Assert.That(Support.LastArgv(record), Is.EqualTo(new[] { "--version" }));
    }

    /// <summary>C02: FLASHBROWSE_BIN is the environment fallback.</summary>
    [Test]
    public async Task C02TheEnvironmentVariableIsTheFallback()
    {
        string record = Support.RecorderPath();
        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        string first = Support.InstallFake(
            Support.NewDirectory(), HostPlatform.ExecutableName(HostPlatform.Current.OsName));
        string second = Support.InstallFake(
            Support.NewDirectory(), HostPlatform.ExecutableName(HostPlatform.Current.OsName));

        Dictionary<string, string> withVariable = new(environment, StringComparer.Ordinal)
        {
            ["FLASHBROWSE_BIN"] = first,
            ["FLASHBROWSE_FAKE_RECORD"] = record,
            ["FLASHBROWSE_FAKE_MODE"] = "record",
        };
        await new FlashbrowseClient(new FlashbrowseOptions { Environment = withVariable })
            .RunAsync(new[] { "--version" });
        Assert.That(Support.Invocations(record), Has.Count.EqualTo(1), "FLASHBROWSE_BIN did not run");

        await new FlashbrowseClient(new FlashbrowseOptions { BinaryPath = second, Environment = withVariable })
            .RunAsync(new[] { "--version" });
        Assert.That(Support.Invocations(record), Has.Count.EqualTo(2), "the explicit path did not win");

        JsonObject run = Support.Invocations(record)[^1];
        Assert.That(run["pid"], Is.Not.Null);
    }

    /// <summary>C03: PATH is searched for the real executable.</summary>
    [Test]
    public async Task C03PathIsSearchedForTheRealExecutable()
    {
        string name = HostPlatform.ExecutableName(HostPlatform.Current.OsName);
        string skipped = Support.NewDirectory();
        string blocked = Path.Combine(skipped, name);
        File.WriteAllText(blocked, "#!/bin/sh\nexit 1\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(blocked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        }
        string real = Support.InstallFake(Support.NewDirectory(), name);

        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        environment["PATH"] = skipped + Path.PathSeparator + Path.GetDirectoryName(real);
        environment["FLASHBROWSE_FAKE_MODE"] = "record";
        FlashbrowseClient client = new(new FlashbrowseOptions { Environment = environment });

        string resolved = await client.ResolveBinaryAsync();

        Assert.That(resolved, Is.EqualTo(real));
    }

    /// <summary>C04: an npm JavaScript shim is refused.</summary>
    [Test]
    public void C04AJavaScriptShimIsRefused()
    {
        string directory = Support.NewDirectory();
        string shim = Path.Combine(directory, HostPlatform.ExecutableName(HostPlatform.Current.OsName));
        File.WriteAllText(shim, "#!/usr/bin/env node\nconsole.log('shim')\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                shim,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        environment["PATH"] = directory;
        FlashbrowseClient client = new(new FlashbrowseOptions { Environment = environment });

        BinaryNotFoundException error = Assert.ThrowsAsync<BinaryNotFoundException>(
            async () => await client.ResolveBinaryAsync())!;

        Assert.That(error.Message, Does.Contain("shim"));
        Assert.That(error.Message, Does.Contain("FLASHBROWSE_BIN"));
    }

    /// <summary>C05: the managed cache is reused when it verifies.</summary>
    [Test]
    public async Task C05AVerifiedCacheIsReusedWithoutADownload()
    {
        string record = Support.RecorderPath();
        byte[] executable = File.ReadAllBytes(Support.FakePath());
        byte[] archive = Support.Archive(executable, HostPlatform.ExecutableName(HostPlatform.Current.OsName));
        Pin pin = Support.TestPin(archive, executable);
        Asset asset = pin.AssetFor(HostPlatform.Current.OsName, HostPlatform.Current.ArchName)!;
        string cacheRoot = Path.Combine(Support.NewDirectory(), "cache");
        string cached = Support.CachedExecutable(cacheRoot, pin, asset);
        Support.InstallFake(Path.GetDirectoryName(cached)!, asset.Executable);

        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        environment["FLASHBROWSE_FAKE_RECORD"] = record;
        environment["FLASHBROWSE_FAKE_MODE"] = "record";
        FlashbrowseClient client = new(new FlashbrowseOptions
        {
            Environment = environment,
            Pin = pin,
            CacheDirectory = cacheRoot,
            DownloadBaseUrl = "http://127.0.0.1:1",
            DownloadTimeout = TimeSpan.FromSeconds(1),
        });

        string output = await client.RunAsync(new[] { "--version" });

        Assert.That(output, Is.EqualTo("[\"--version\"]"));
        Assert.That(Support.LastArgv(record), Is.EqualTo(new[] { "--version" }));
    }

    /// <summary>C06: a corrupted cache is replaced, never run.</summary>
    [Test]
    public async Task C06ACorruptedCacheIsReplaced()
    {
        byte[] executable = File.ReadAllBytes(Support.FakePath());
        byte[] archive = Support.Archive(executable, HostPlatform.ExecutableName(HostPlatform.Current.OsName));
        Pin pin = Support.TestPin(archive, executable);
        Asset asset = pin.AssetFor(HostPlatform.Current.OsName, HostPlatform.Current.ArchName)!;
        string cacheRoot = Path.Combine(Support.NewDirectory(), "cache");
        string cached = Support.CachedExecutable(cacheRoot, pin, asset);
        Directory.CreateDirectory(Path.GetDirectoryName(cached)!);
        File.WriteAllText(cached, "#!/bin/sh\necho tampered\n");

        string baseUrl = Support.ServeFile(asset.Name, archive);
        FlashbrowseClient client = new(new FlashbrowseOptions
        {
            Environment = Support.IsolatedEnvironment(),
            Pin = pin,
            CacheDirectory = cacheRoot,
            DownloadBaseUrl = baseUrl,
        });

        string resolved = await client.ResolveBinaryAsync();

        Assert.That(resolved, Is.EqualTo(cached));
        Assert.That(Resolver.FileDigest(resolved), Is.EqualTo(asset.BinarySha256), "the tampered bytes were kept");
    }

    /// <summary>C07: an archive with the wrong digest is refused.</summary>
    [Test]
    public void C07AnArchiveWithTheWrongDigestIsRefused()
    {
        byte[] executable = File.ReadAllBytes(Support.FakePath());
        byte[] archive = Support.Archive(executable, HostPlatform.ExecutableName(HostPlatform.Current.OsName));
        Pin pin = Support.TestPin(archive, executable);
        Asset asset = pin.AssetFor(HostPlatform.Current.OsName, HostPlatform.Current.ArchName)!;
        byte[] corrupted = (byte[])archive.Clone();
        corrupted[^1] ^= 0xff;
        string baseUrl = Support.ServeFile(asset.Name, corrupted);
        string cacheRoot = Path.Combine(Support.NewDirectory(), "cache");
        FlashbrowseClient client = new(new FlashbrowseOptions
        {
            Environment = Support.IsolatedEnvironment(),
            Pin = pin,
            CacheDirectory = cacheRoot,
            DownloadBaseUrl = baseUrl,
        });

        Assert.ThrowsAsync<VerificationException>(async () => await client.EnsureBinaryAsync());
        Assert.That(
            Directory.Exists(cacheRoot) ? Directory.GetFiles(cacheRoot, asset.Executable, SearchOption.AllDirectories) : Array.Empty<string>(),
            Is.Empty,
            "a refused archive left an executable behind");
    }

    /// <summary>C08: an archive of the wrong length is refused before extraction.</summary>
    [Test]
    public void C08AnArchiveOfTheWrongLengthIsRefused()
    {
        byte[] executable = File.ReadAllBytes(Support.FakePath());
        byte[] archive = Support.Archive(executable, HostPlatform.ExecutableName(HostPlatform.Current.OsName));
        Pin pin = Support.TestPin(archive, executable);
        Asset asset = pin.AssetFor(HostPlatform.Current.OsName, HostPlatform.Current.ArchName)!;
        string baseUrl = Support.ServeFile(asset.Name, archive[..(archive.Length - 10)]);
        string cacheRoot = Path.Combine(Support.NewDirectory(), "cache");
        FlashbrowseClient client = new(new FlashbrowseOptions
        {
            Environment = Support.IsolatedEnvironment(),
            Pin = pin,
            CacheDirectory = cacheRoot,
            DownloadBaseUrl = baseUrl,
        });

        Assert.ThrowsAsync<VerificationException>(async () => await client.EnsureBinaryAsync());
        Assert.That(
            Directory.Exists(cacheRoot) ? Directory.GetFiles(cacheRoot, asset.Executable, SearchOption.AllDirectories) : Array.Empty<string>(),
            Is.Empty,
            "a truncated archive was extracted");
    }

    /// <summary>C09: an unsupported platform is named.</summary>
    [Test]
    public void C09AnUnsupportedPlatformIsNamed()
    {
        FlashbrowseClient client = new(new FlashbrowseOptions { Environment = Support.IsolatedEnvironment() });
        client.Resolver.Platform = new HostPlatform("solaris", "sparc", () => (string.Empty, false));

        BinaryNotFoundException error = Assert.ThrowsAsync<BinaryNotFoundException>(
            async () => await client.EnsureBinaryAsync())!;

        Assert.That(error.Message, Does.Contain("solaris"));
        Assert.That(error.Message, Does.Contain("sparc"));
    }

    /// <summary>C10: an old glibc is refused with both versions.</summary>
    [Test]
    public void C10AnOldGlibcIsRefusedWithBothVersions()
    {
        byte[] executable = File.ReadAllBytes(Support.FakePath());
        byte[] archive = Support.Archive(executable, HostPlatform.ExecutableName(HostPlatform.Current.OsName));
        Pin pin = Support.TestPin(archive, executable, minGlibc: "2.39");
        FlashbrowseClient client = new(new FlashbrowseOptions
        {
            Environment = Support.IsolatedEnvironment(),
            Pin = pin,
            DownloadBaseUrl = "http://127.0.0.1:1",
            DownloadTimeout = TimeSpan.FromSeconds(1),
        });
        client.Resolver.Glibc = () => ("2.17", true);

        BinaryNotFoundException error = Assert.ThrowsAsync<BinaryNotFoundException>(
            async () => await client.EnsureBinaryAsync())!;

        Assert.That(error.Message, Does.Contain("2.39"));
        Assert.That(error.Message, Does.Contain("2.17"));
    }
}
