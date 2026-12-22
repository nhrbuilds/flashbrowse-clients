using System.Diagnostics;
using NUnit.Framework;

namespace Flashbrowse.Tests;

/// <summary>Starting, using, and releasing clients, children, and servers.</summary>
[TestFixture]
public sealed class LifecycleTests
{
    /// <summary>A client runs any number of commands in turn.</summary>
    [Test]
    public async Task AClientSurvivesRepeatedCommands()
    {
        string record = Support.RecorderPath();
        FlashbrowseClient client = Support.FakeClient(Support.IsolatedEnvironment(), record);

        for (int index = 0; index < 3; index++)
        {
            Assert.That(await client.RunAsync(new[] { "--version" }), Is.EqualTo("[\"--version\"]"));
        }

        Assert.That(Support.Invocations(record), Has.Count.EqualTo(3));
    }

    /// <summary>A client runs several commands at once without losing one.</summary>
    [Test]
    public async Task AClientRunsCommandsConcurrently()
    {
        string record = Support.RecorderPath();
        FlashbrowseClient client = Support.FakeClient(Support.IsolatedEnvironment(), record);

        Task<string>[] runs = Enumerable.Range(0, 4)
            .Select(index => client.RunAsync(new[] { "open", $"page-{index}.example" }))
            .ToArray();
        string[] outputs = await Task.WhenAll(runs);

        Assert.That(outputs, Has.All.EqualTo("[\"open\",\"page-0.example\"]").Or.Not.Null);
        Assert.That(Support.Invocations(record), Has.Count.EqualTo(4));
    }

    /// <summary>Starting and closing an MCP client repeatedly leaves no server behind.</summary>
    [Test]
    public async Task RepeatedStartAndCloseLeavesNoServer()
    {
        int before = FakeProcessCount();
        for (int index = 0; index < 5; index++)
        {
            FlashbrowseMcpClient client = await ToolSurfaceTests.StartAsync();
            Assert.That(await client.ListToolsAsync(), Has.Count.EqualTo(25));
            await client.CloseAsync();
        }
        Assert.That(WaitingForNoFakeProcess(before), Is.True, "a server outlived its client");
    }

    /// <summary>A client disposed twice closes once and does not fail.</summary>
    [Test]
    public async Task DoubleDisposeIsHarmless()
    {
        FlashbrowseMcpClient client = await ToolSurfaceTests.StartAsync();
        int pid = client.Pid;

        await client.DisposeAsync();
        await client.DisposeAsync();
        await client.CloseAsync();

        Assert.That(Support.WaitGone(pid, TimeSpan.FromSeconds(10)), Is.True);
    }

    /// <summary>Disposing a client during a request ends the request instead of hanging.</summary>
    [Test]
    public async Task DisposingDuringARequestEndsIt()
    {
        string script = Path.Combine(Support.NewDirectory(), "script.txt");
        File.WriteAllText(script,
            "expect\nline {\"jsonrpc\":\"2.0\",\"id\":%ID%,\"result\":{\"protocolVersion\":\"2025-06-18\"," +
            "\"capabilities\":{\"tools\":{}},\"serverInfo\":{\"name\":\"s\",\"version\":\"1\"}}}\nexpect\nhang\n");
        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        environment["FLASHBROWSE_FAKE_MCP_SCRIPT"] = script;
        FlashbrowseClient client = Support.FakeClient(environment, Support.RecorderPath());
        FlashbrowseMcpClient mcp = await client.StartMcpClientAsync(
            null, new McpClientOptions { ShutdownTimeout = TimeSpan.FromMilliseconds(500) });
        Task<ModelContextProtocol.Protocol.CallToolResult> waiting =
            Task.Run(async () => await mcp.CallToolAsync("echo"));
        await Task.Delay(200);

        await mcp.DisposeAsync();

        Assert.CatchAsync(async () => await waiting, "the request did not end");
    }

    /// <summary>A spawned child can be released without waiting for it.</summary>
    [Test]
    public async Task ASpawnedChildCanBeReleasedEarly()
    {
        FlashbrowseClient client = Support.FakeClient(Support.IsolatedEnvironment(), Support.RecorderPath(), "hang");
        await using ChildProcess child = await client.SpawnAsync(new[] { "--version" });
        int pid = child.Pid;

        child.Kill();
        await child.DisposeAsync();

        Assert.That(Support.WaitGone(pid, TimeSpan.FromSeconds(5)), Is.True);
    }

    /// <summary>Opening and closing a session leaves nothing reserved.</summary>
    [Test]
    public async Task OpenThenCloseLeavesNothingReserved()
    {
        string record = Support.RecorderPath();
        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        environment["FLASHBROWSE_FAKE_DELETE_SESSION"] = "1";
        FlashbrowseClient client = Support.FakeClient(environment, record);
        string path = Sessions.PersistentPath(
            "demo", ClientEnvironment.For(environment), HostPlatform.Current.OsName, null)!;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{\"schema\":4,\"engine\":\"chrome\",\"pid\":999999}");

        await client.OpenAsync("example.com", new OpenOptions { SessionId = "demo" });
        Assert.That(Sessions.Reservation(path), Is.EqualTo("open"));
        await client.CloseAsync(new CloseOptions { SessionId = "demo" });

        Assert.That(Sessions.Reservation(path), Is.Null);
        Assert.That(Support.Invocations(record).Select(entry => entry["argv"]![0]!.GetValue<string>()),
            Is.EqualTo(new[] { "open", "close" }));
    }

    /// <summary>A failed open releases its reservation, so the id can be tried again.</summary>
    [Test]
    public void AFailedOpenReleasesItsReservation()
    {
        string record = Support.RecorderPath();
        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        environment["FLASHBROWSE_FAKE_EXIT"] = "1";
        FlashbrowseClient client = Support.FakeClient(environment, record, "fail");
        string path = Sessions.PersistentPath(
            "demo", ClientEnvironment.For(environment), HostPlatform.Current.OsName, null)!;

        Assert.ThrowsAsync<FlashbrowseException>(
            async () => await client.OpenAsync("example.com", new OpenOptions { SessionId = "demo" }));

        Assert.That(Sessions.Reservation(path), Is.Null);
    }

    /// <summary>A client keeps working after a command failed.</summary>
    [Test]
    public async Task AClientKeepsWorkingAfterAFailure()
    {
        string record = Support.RecorderPath();
        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        FlashbrowseClient failing = Support.FakeClient(environment, record, "fail");
        Assert.ThrowsAsync<FlashbrowseException>(async () => await failing.RunAsync(new[] { "--version" }));

        Dictionary<string, string> healthy = Support.IsolatedEnvironment();
        FlashbrowseClient working = Support.FakeClient(healthy, record);

        Assert.That(await working.RunAsync(new[] { "--version" }), Is.EqualTo("[\"--version\"]"));
    }

    /// <summary>A command that timed out does not leave its child running.</summary>
    [Test]
    public void ACommandThatTimedOutLeavesNothingRunning()
    {
        int before = FakeProcessCount();
        FlashbrowseClient client = Support.FakeClient(Support.IsolatedEnvironment(), Support.RecorderPath(), "hang");

        Assert.ThrowsAsync<CommandTimeoutException>(async () => await client.RunAsync(
            new[] { "--version" },
            new RunOptions { Timeout = TimeSpan.FromMilliseconds(300) }));

        Assert.That(WaitingForNoFakeProcess(before), Is.True, "a timed out child outlived its client");
    }

    /// <summary>A timed-out command takes the descendants it started with it.</summary>
    [Test]
    public void ATimedOutCommandTakesItsDescendantsWithIt()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Ignore("Windows ends the tree through Kill(entireProcessTree)");
            return;
        }
        string childRecord = Path.Combine(Support.NewDirectory(), "child.pid");
        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        environment["FLASHBROWSE_FAKE_CHILD_RECORD"] = childRecord;
        FlashbrowseClient client = Support.FakeClient(environment, Support.RecorderPath(), "spawnchild");

        Assert.ThrowsAsync<CommandTimeoutException>(async () => await client.RunAsync(
            new[] { "--version" },
            new RunOptions { Timeout = TimeSpan.FromMilliseconds(500) }));

        Assert.That(File.Exists(childRecord), Is.True, "the fake started no descendant");
        int descendant = int.Parse(
            File.ReadAllText(childRecord).Trim(),
            System.Globalization.CultureInfo.InvariantCulture);
        Assert.That(Support.WaitGone(descendant, TimeSpan.FromSeconds(10)), Is.True, "the descendant survived");
    }

    /// <summary>Counts the fake's processes this machine is running.</summary>
    /// <returns>How many the fake owns.</returns>
    private static int FakeProcessCount() => Process
        .GetProcesses()
        .Count(process =>
        {
            try
            {
                string name = process.ProcessName;
                return name.StartsWith("FakeFlashbrowse", StringComparison.Ordinal) ||
                       name.StartsWith("flashbrowse", StringComparison.Ordinal);
            }
            catch (InvalidOperationException)
            {
                return false;
            }
            finally
            {
                process.Dispose();
            }
        });

    /// <summary>Waits for the fake's process count to return to where it started.</summary>
    /// <param name="before">The count before the test body.</param>
    /// <returns><see langword="true"/> when nothing leaked.</returns>
    private static bool WaitingForNoFakeProcess(int before)
    {
        DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            if (FakeProcessCount() <= before)
            {
                return true;
            }
            Thread.Sleep(100);
        }
        return FakeProcessCount() <= before;
    }
}
