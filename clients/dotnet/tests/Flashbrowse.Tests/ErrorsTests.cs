using System.Text.Json;
using NUnit.Framework;

namespace Flashbrowse.Tests;

/// <summary>The exception surface: which type is thrown, and what it carries.</summary>
[TestFixture]
public sealed class ErrorsTests
{
    /// <summary>A failed command carries its command, binary, exit code, and stderr.</summary>
    [Test]
    public void ACommandFailureCarriesItsContext()
    {
        string record = Support.RecorderPath();
        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        environment["FLASHBROWSE_FAKE_STDERR"] = "boom: the page did not load";
        environment["FLASHBROWSE_FAKE_EXIT"] = "3";
        FlashbrowseClient client = Support.FakeClient(environment, record, "fail");

        FlashbrowseException error = Assert.ThrowsAsync<FlashbrowseException>(
            async () => await client.RunAsync(new[] { "--version" }))!;

        Assert.That(error, Is.TypeOf<FlashbrowseException>(), "a plain failure is the base type");
        Assert.That(error.Message, Does.Contain("3"));
        Assert.That(error.Command, Is.EqualTo(new[] { "--version" }));
        Assert.That(error.BinaryPath, Is.EqualTo(Support.FakePath()));
        Assert.That(error.ExitCode, Is.EqualTo(3));
        Assert.That(error.Signal, Is.Null);
        Assert.That(error.StderrTail, Does.Contain("the page did not load"));
    }

    /// <summary>A timeout is its own type, and reports the signal that ended the child.</summary>
    [Test]
    public void ATimeoutCarriesTheSignal()
    {
        FlashbrowseClient client = Support.FakeClient(Support.IsolatedEnvironment(), Support.RecorderPath(), "hang");

        CommandTimeoutException error = Assert.ThrowsAsync<CommandTimeoutException>(
            async () => await client.RunAsync(
                new[] { "--version" },
                new RunOptions { Timeout = TimeSpan.FromMilliseconds(300) }))!;

        Assert.That(error.Message, Does.Contain("did not finish"));
        Assert.That(error.Command, Is.EqualTo(new[] { "--version" }));
        if (!OperatingSystem.IsWindows())
        {
            Assert.That(error.Signal, Is.AnyOf(9, 15), "the signal that ended the child is reported");
        }
    }

    /// <summary>An output limit is its own type, and names the limit.</summary>
    [Test]
    public void AnOutputLimitNamesTheLimit()
    {
        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        environment["FLASHBROWSE_FAKE_BYTES"] = "65536";
        FlashbrowseClient client = Support.FakeClient(environment, Support.RecorderPath(), "spew");

        OutputLimitException error = Assert.ThrowsAsync<OutputLimitException>(
            async () => await client.RunAsync(new[] { "--version" }, new RunOptions { MaxOutputBytes = 1024 }))!;

        Assert.That(error.Message, Does.Contain("1024"));
        Assert.That(error.ExitCode, Is.Zero);
    }

    /// <summary>A refused shim is a binary failure that names the executable.</summary>
    [Test]
    public void ARefusedShimIsABinaryFailure()
    {
        string directory = Support.NewDirectory();
        string shim = Path.Combine(directory, HostPlatform.ExecutableName(HostPlatform.Current.OsName));
        File.WriteAllText(shim, "#!/usr/bin/env node\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(shim, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        environment["PATH"] = directory;
        FlashbrowseClient client = new(new FlashbrowseOptions { Environment = environment });

        BinaryNotFoundException error = Assert.ThrowsAsync<BinaryNotFoundException>(
            async () => await client.ResolveBinaryAsync())!;

        Assert.That(error, Is.TypeOf<BinaryNotFoundException>());
        Assert.That(error.BinaryPath, Is.EqualTo("flashbrowse"));
        Assert.That(error.Message, Does.Contain("npm"));
    }

    /// <summary>A verification failure names both digests, and is a binary failure.</summary>
    [Test]
    public void AVerificationFailureNamesBothDigests()
    {
        byte[] executable = File.ReadAllBytes(Support.FakePath());
        byte[] archive = Support.Archive(executable, "flashbrowse");
        Pin pin = Support.TestPin(archive, executable);
        byte[] corrupted = (byte[])archive.Clone();
        corrupted[^1] ^= 0xff;
        FlashbrowseClient client = new(new FlashbrowseOptions
        {
            Environment = Support.IsolatedEnvironment(),
            Pin = pin,
            CacheDirectory = Path.Combine(Support.NewDirectory(), "cache"),
            DownloadBaseUrl = Support.ServeFile(pin.Assets[0].Name, corrupted),
        });

        VerificationException error = Assert.ThrowsAsync<VerificationException>(
            async () => await client.EnsureBinaryAsync())!;

        Assert.That(error, Is.InstanceOf<BinaryNotFoundException>(), "a verification failure is a binary failure");
        Assert.That(error.Message, Does.Contain(Support.Digest(corrupted)));
        Assert.That(error.Message, Does.Contain(pin.Assets[0].Sha256));
    }

    /// <summary>An MCP JSON-RPC failure carries the server's code, method, and data.</summary>
    [Test]
    public async Task AnMcpFailureCarriesItsPayload()
    {
        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        FlashbrowseClient owner = Support.FakeClient(environment, Support.RecorderPath());
        await using FlashbrowseMcpClient client = await owner.StartMcpClientAsync();

        McpClientException error = Assert.ThrowsAsync<McpClientException>(
            async () => await client.CallToolAsync("fail"))!;

        Assert.That(error, Is.TypeOf<McpClientException>());
        Assert.That(error.Method, Is.EqualTo("tools/call"));
        Assert.That(error.Code, Is.EqualTo(-32602));
        Assert.That(error.ErrorData, Is.Not.Null, "the server's data is carried");
        Assert.That(error.ErrorData!.Value.ValueKind, Is.EqualTo(JsonValueKind.Object));
        Assert.That(error.ErrorData.Value.GetProperty("reason").GetString(), Is.EqualTo("deliberate"));
    }

    /// <summary>Every failure type derives from the one base, so one catch covers all.</summary>
    [Test]
    public void EveryFailureDerivesFromTheBase()
    {
        FlashbrowseException[] failures =
        {
            new FlashbrowseException("a"),
            new BinaryNotFoundException("b"),
            new VerificationException("c"),
            new CommandTimeoutException("d"),
            new OutputLimitException("e"),
            new SessionException("f"),
            new DependencyException("g"),
            new McpClientException("h"),
            new McpTimeoutException("i", "tools/call"),
        };

        foreach (FlashbrowseException failure in failures)
        {
            Assert.That(failure, Is.InstanceOf<FlashbrowseException>(), failure.GetType().Name);
            Assert.That(failure.Message, Is.Not.Empty);
        }
    }

    /// <summary>The MCP timeout is both an MCP failure and a timeout-shaped failure.</summary>
    [Test]
    public void TheMcpTimeoutIsAnMcpFailure()
    {
        McpTimeoutException error = new("the request timed out", "tools/list");

        Assert.That(error, Is.InstanceOf<McpClientException>());
        Assert.That(error.Method, Is.EqualTo("tools/list"));
        Assert.That(error.Code, Is.Null);
        Assert.That(error.ErrorData, Is.Null);
    }

    /// <summary>A child that cannot be started keeps the reason as its inner failure.</summary>
    [Test]
    public void AnUnstartableChildKeepsItsReason()
    {
        string missing = Path.Combine(Support.NewDirectory(), "gone");
        FlashbrowseClient client = new(new FlashbrowseOptions
        {
            BinaryPath = missing,
            Environment = Support.IsolatedEnvironment(),
        });

        FlashbrowseException error = Assert.ThrowsAsync<FlashbrowseException>(
            async () => await client.RunAsync(new[] { "open", "example.com" }))!;

        Assert.That(error.InnerException, Is.Not.Null);
        Assert.That(error.ExitCode, Is.Zero);
        Assert.That(error.Command, Is.EqualTo(new[] { "open", "example.com" }));
        Assert.That(error.Message, Does.Contain(missing));
    }

    /// <summary>An update without a check is refused with the reason and the command.</summary>
    [Test]
    public void AnUpdateWithoutACheckIsRefusedWithItsCommand()
    {
        FlashbrowseClient client = Support.FakeClient(Support.IsolatedEnvironment(), Support.RecorderPath());

        FlashbrowseException error = Assert.ThrowsAsync<FlashbrowseException>(
            async () => await client.UpdateAsync())!;

        Assert.That(error.Message, Does.Contain("--check").Or.Contain("Check"));
        Assert.That(error.Command, Is.EqualTo(new[] { "update" }));
        Assert.That(error.BinaryPath, Is.Not.Null);
    }

    /// <summary>A session failure names the id and what was wrong with it.</summary>
    [Test]
    public void ASessionFailureNamesTheSession()
    {
        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        FlashbrowseClient client = Support.FakeClient(environment, Support.RecorderPath());
        string path = Sessions.PersistentPath(
            "demo", ClientEnvironment.For(environment), HostPlatform.Current.OsName, null)!;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{not a record");

        SessionException error = Assert.ThrowsAsync<SessionException>(
            async () => await client.OpenAsync("example.com", new OpenOptions { SessionId = "demo" }))!;

        Assert.That(error.Message, Does.Contain("demo.json"));
        Assert.That(error.Message, Does.Contain("Remove it"));
    }
}
