using System.Text.Json;
using System.Text.Json.Nodes;
using NUnit.Framework;

namespace Flashbrowse.Tests;

/// <summary>
/// The published release, driven end to end: resolution, verification, the CLI,
/// and the MCP server.
/// </summary>
/// <remarks>
/// These cases need the native binary (<c>FLASHBROWSE_TEST_BINARY</c>) and, for
/// the download cases, the network (<c>FLASHBROWSE_INTEGRATION_DOWNLOAD=1</c>).
/// A missing binary is a skip, and a failure when
/// <c>FLASHBROWSE_REQUIRE_TEST_DEPS=1</c> asks for it.
/// </remarks>
[TestFixture]
public sealed class IntegrationTests
{
    /// <summary>The pinned release can be downloaded, verified, and run.</summary>
    [Test]
    public async Task ThePinnedReleaseDownloadsVerifiesAndRuns()
    {
        RequireDownload();
        string cache = Path.Combine(Support.NewDirectory(), "cache");
        FlashbrowseClient client = new(new FlashbrowseOptions { CacheDirectory = cache, DownloadTimeout = TimeSpan.FromMinutes(2) });

        string installed = await client.EnsureBinaryAsync(cancellationToken: TestContext.CurrentContext.CancellationToken);

        Pin pin = client.Pin;
        Asset asset = pin.AssetFor(HostPlatform.Current.OsName, HostPlatform.Current.ArchName)!;
        Assert.That(Resolver.FileDigest(installed), Is.EqualTo(asset.BinarySha256), "the installed binary is not the pin");
        Assert.That(await client.RunAsync(new[] { "--version" }), Is.EqualTo($"flashbrowse {pin.Version}\n"));
    }

    /// <summary>A verified copy is reused without asking the release channel again.</summary>
    [Test]
    public async Task AVerifiedCopyIsReused()
    {
        RequireDownload();
        string cache = Path.Combine(Support.NewDirectory(), "cache");
        FlashbrowseClient seeding = new(new FlashbrowseOptions
        {
            CacheDirectory = cache,
            DownloadTimeout = TimeSpan.FromMinutes(2),
        });
        await seeding.EnsureBinaryAsync(cancellationToken: TestContext.CurrentContext.CancellationToken);

        FlashbrowseClient reused = new(new FlashbrowseOptions
        {
            CacheDirectory = cache,
            DownloadBaseUrl = "http://127.0.0.1:1",
            DownloadTimeout = TimeSpan.FromSeconds(1),
        });

        Assert.That(
            await reused.ResolveBinaryAsync(cancellationToken: TestContext.CurrentContext.CancellationToken),
            Is.EqualTo(await seeding.ResolveBinaryAsync(cancellationToken: TestContext.CurrentContext.CancellationToken)));
    }

    /// <summary>The binary under test is the pinned release, digest for digest.</summary>
    [Test]
    public void TheBinaryIsThePinnedRelease()
    {
        string binary = Support.RequireBinary();
        Pin pin = Pin.Load();
        Asset asset = pin.AssetFor(HostPlatform.Current.OsName, HostPlatform.Current.ArchName)!;

        Assert.That(Resolver.FileDigest(binary), Is.EqualTo(asset.BinarySha256));
    }

    /// <summary>The binary reports the pinned version.</summary>
    [Test]
    public async Task TheBinaryReportsThePinnedVersion()
    {
        FlashbrowseClient client = new(new FlashbrowseOptions { BinaryPath = Support.RequireBinary() });

        string output = await client.RunAsync(new[] { "--version" });

        Assert.That(output, Is.EqualTo($"flashbrowse {Pin.Load().Version}\n"));
    }

    /// <summary>Doctor answers with its checks.</summary>
    [Test]
    public async Task DoctorReportsItsChecks()
    {
        FlashbrowseClient client = new(new FlashbrowseOptions { BinaryPath = Support.RequireBinary() });

        string output = await client.DoctorAsync(new DoctorOptions { Json = true });

        JsonNode report = JsonNode.Parse(output)!;
        JsonArray checks = (report["checks"] ?? report["results"])?.AsArray()
            ?? throw new AssertionException($"doctor returned no checks: {output}");
        Assert.That(checks, Is.Not.Empty);
        foreach (JsonNode? check in checks)
        {
            Assert.That(check!["check"], Is.Not.Null, "a check has no name");
            Assert.That(check["level"], Is.Not.Null, "a check has no level");
            Assert.That(check["ok"], Is.Not.Null, "a check says nothing about whether it passed");
        }
    }

    /// <summary>Stats answers with a report over the recorded metrics.</summary>
    [Test]
    public async Task StatsAnswers()
    {
        FlashbrowseClient client = new(new FlashbrowseOptions { BinaryPath = Support.RequireBinary() });

        string output = await client.StatsAsync(new StatsOptions { Limit = 5, Json = true });

        Assert.That(JsonNode.Parse(output), Is.Not.Null);
    }

    /// <summary>The MCP server negotiates the pinned revision and reports itself.</summary>
    [Test]
    public async Task TheMcpServerNegotiatesTheRevision()
    {
        FlashbrowseClient client = new(new FlashbrowseOptions { BinaryPath = Support.RequireBinary() });
        await using FlashbrowseMcpClient mcp = await client.StartMcpClientAsync(
            null, null, TestContext.CurrentContext.CancellationToken);

        Assert.That(mcp.ProtocolVersion, Is.EqualTo(McpClientOptions.PreferredProtocolVersion));
        Assert.That(mcp.ServerName, Is.EqualTo("flashbrowse"));
        Assert.That(mcp.ServerVersion, Is.EqualTo(Pin.Load().Version));
    }

    /// <summary>The MCP server lists the 25 tools the spec publishes.</summary>
    [Test]
    public async Task TheMcpServerListsThePublishedTools()
    {
        FlashbrowseClient client = new(new FlashbrowseOptions { BinaryPath = Support.RequireBinary() });
        await using FlashbrowseMcpClient mcp = await client.StartMcpClientAsync(
            null, null, TestContext.CurrentContext.CancellationToken);

        IReadOnlyList<ModelContextProtocol.Protocol.Tool> tools = await mcp.ListToolsAsync(
            TestContext.CurrentContext.CancellationToken);
        JsonArray published = JsonNode.Parse(File.ReadAllText(
            Path.Combine(Support.RepoRoot(), "spec", "tool-surface.json")))!["tools"]!.AsArray();

        Assert.That(tools.Select(tool => tool.Name), Is.EqualTo(
            published.Select(tool => tool!["name"]!.GetValue<string>())));
    }

    /// <summary>Closing the MCP client stops the server.</summary>
    [Test]
    public async Task ClosingStopsTheRealServer()
    {
        FlashbrowseClient client = new(new FlashbrowseOptions { BinaryPath = Support.RequireBinary() });
        FlashbrowseMcpClient mcp = await client.StartMcpClientAsync(
            null, null, TestContext.CurrentContext.CancellationToken);
        int pid = mcp.Pid;

        await mcp.CloseAsync();

        Assert.That(Support.WaitGone(pid, TimeSpan.FromSeconds(10)), Is.True);
    }

    /// <summary>Asks for the binary, and fails rather than skipping when one is required.</summary>
    private static void RequireDownload()
    {
        if (Environment.GetEnvironmentVariable("FLASHBROWSE_INTEGRATION_DOWNLOAD") != "1")
        {
            if (Environment.GetEnvironmentVariable("FLASHBROWSE_REQUIRE_TEST_DEPS") == "1")
            {
                Assert.Fail("set FLASHBROWSE_INTEGRATION_DOWNLOAD=1 so the download cases run");
            }
            Assert.Ignore("set FLASHBROWSE_INTEGRATION_DOWNLOAD=1 to run the download cases");
        }
    }
}
