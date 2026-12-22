using NUnit.Framework;

namespace Flashbrowse.Tests;

/// <summary>Session ids, record paths, locks, and attached tabs.</summary>
[TestFixture]
public sealed class SessionTests
{
    /// <summary>A usable id is one to 64 letters, digits, underscores, or hyphens.</summary>
    /// <param name="sessionId">The id.</param>
    [TestCase("a")]
    [TestCase("demo-1")]
    [TestCase("A_b-9")]
    [TestCase("0123456789012345678901234567890123456789012345678901234567890123")]
    public void AUsableIdIsAccepted(string sessionId)
    {
        Assert.That(Sessions.ValidId(sessionId), Is.True);
    }

    /// <summary>Anything else the CLI would not manage is refused.</summary>
    /// <param name="sessionId">The id.</param>
    [TestCase("")]
    [TestCase("has space")]
    [TestCase("with/slash")]
    [TestCase("with.dot")]
    [TestCase("01234567890123456789012345678901234567890123456789012345678901234")]
    public void AnUnusableIdIsRefused(string sessionId)
    {
        Assert.That(Sessions.ValidId(sessionId), Is.False);
    }

    /// <summary>An id the CLI does not manage has no record path.</summary>
    [Test]
    public void AnUnmanagedIdHasNoPath()
    {
        Assert.That(
            Sessions.PersistentPath("has space", ClientEnvironment.For(Support.IsolatedEnvironment()), "linux", "/"),
            Is.Null);
    }

    /// <summary>A record that is not there is not an error.</summary>
    [Test]
    public void AMissingRecordIsAbsent()
    {
        Assert.That(Sessions.ReadRecord(Path.Combine(Support.NewDirectory(), "demo.json")), Is.Null);
    }

    /// <summary>A record is read field by field.</summary>
    [Test]
    public void ARecordIsRead()
    {
        string path = Path.Combine(Support.NewDirectory(), "demo.json");
        File.WriteAllText(path, "{\"schema\":4,\"engine\":\"firefox\",\"pid\":17,\"browser_ws_url\":\"ws://h/p\",\"target_id\":\"T\"}");

        SessionRecord record = Sessions.ReadRecord(path)!;

        Assert.That(record.Schema, Is.EqualTo(4));
        Assert.That(record.Engine, Is.EqualTo("firefox"));
        Assert.That(record.Pid, Is.EqualTo(17));
        Assert.That(record.BrowserWsUrl, Is.EqualTo("ws://h/p"));
        Assert.That(record.TargetId, Is.EqualTo("T"));
    }

    /// <summary>A record that is not JSON is an error that names its path.</summary>
    [Test]
    public void ABadRecordNamesItsPath()
    {
        string path = Path.Combine(Support.NewDirectory(), "demo.json");
        File.WriteAllText(path, "{not json");

        SessionException error = Assert.Throws<SessionException>(() => Sessions.ReadRecord(path))!;

        Assert.That(error.Message, Does.Contain(path));
        Assert.That(error.Message, Does.Contain("Remove it"));
    }

    /// <summary>A second holder of the same session is refused while the first lives.</summary>
    [Test]
    public void ALiveLockRefusesASecondHolder()
    {
        string sessionPath = Path.Combine(Support.NewDirectory(), "demo.json");
        using SessionLock held = SessionLock.Acquire(sessionPath);

        SessionException error = Assert.Throws<SessionException>(() => SessionLock.Acquire(sessionPath))!;

        Assert.That(error.Message, Does.Contain("another process"));
    }

    /// <summary>Releasing a lock frees it for the next holder.</summary>
    [Test]
    public void AReleasedLockIsFree()
    {
        string sessionPath = Path.Combine(Support.NewDirectory(), "demo.json");
        using (SessionLock first = SessionLock.Acquire(sessionPath))
        {
            Assert.That(File.Exists(first.LockPath), Is.True);
        }

        Assert.That(File.Exists(sessionPath + ".open.lock"), Is.False);
        using SessionLock second = SessionLock.Acquire(sessionPath);
        Assert.That(File.Exists(second.LockPath), Is.True);
    }

    /// <summary>A lock whose owner is gone is stolen.</summary>
    [Test]
    public void ADeadLocksOwnerIsStolen()
    {
        string sessionPath = Path.Combine(Support.NewDirectory(), "demo.json");
        Directory.CreateDirectory(Path.GetDirectoryName(sessionPath)!);
        File.WriteAllText(sessionPath + ".open.lock", $"{{\"pid\":{Support.DeadPid()},\"token\":\"old\"}}");

        using SessionLock taken = SessionLock.Acquire(sessionPath);

        Assert.That(File.Exists(taken.LockPath), Is.True);
    }

    /// <summary>A lock file too new to judge and with no readable record is not stolen.</summary>
    [Test]
    public void AYoungUnreadableLockIsRespected()
    {
        string sessionPath = Path.Combine(Support.NewDirectory(), "demo.json");
        Directory.CreateDirectory(Path.GetDirectoryName(sessionPath)!);
        File.WriteAllText(sessionPath + ".open.lock", "{partial");

        Assert.Throws<SessionException>(() => SessionLock.Acquire(sessionPath));
    }

    /// <summary>An old unreadable lock is stolen rather than blocking for ever.</summary>
    [Test]
    public void AStaleUnreadableLockIsStolen()
    {
        string sessionPath = Path.Combine(Support.NewDirectory(), "demo.json");
        Directory.CreateDirectory(Path.GetDirectoryName(sessionPath)!);
        string lockPath = sessionPath + ".open.lock";
        File.WriteAllText(lockPath, "{partial");
        File.SetLastWriteTimeUtc(lockPath, DateTime.UtcNow - Sessions.LockStale - TimeSpan.FromMinutes(1));

        using SessionLock taken = SessionLock.Acquire(sessionPath);

        Assert.That(taken.LockPath, Is.EqualTo(lockPath));
    }

    /// <summary>A recycled pid does not count as the lock's owner.</summary>
    [Test]
    public void ARecycledPidIsStolen()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Ignore("the start time probe reads /proc");
            return;
        }
        string sessionPath = Path.Combine(Support.NewDirectory(), "demo.json");
        Directory.CreateDirectory(Path.GetDirectoryName(sessionPath)!);
        string lockPath = sessionPath + ".open.lock";
        File.WriteAllText(
            lockPath,
            $"{{\"pid\":{Environment.ProcessId},\"token\":\"old\",\"startTime\":\"1\"}}");
        File.SetLastWriteTimeUtc(lockPath, DateTime.UtcNow - Sessions.LockStale - TimeSpan.FromMinutes(1));

        using SessionLock taken = SessionLock.Acquire(sessionPath);

        Assert.That(taken.LockPath, Is.EqualTo(lockPath));
    }

    /// <summary>A reservation is visible to the process that took it, and gone once released.</summary>
    [Test]
    public void AReservationIsVisible()
    {
        string path = Path.Combine(Support.NewDirectory(), "demo.json");

        Sessions.Reserve(path, "opening");
        Assert.That(Sessions.Reservation(path), Is.EqualTo("opening"));
        Sessions.Release(path);
        Assert.That(Sessions.Reservation(path), Is.Null);
    }

    /// <summary>An attached tab is closed through the DevTools endpoint.</summary>
    [Test]
    public async Task AnAttachedTabIsClosed()
    {
        using RecordingServer server = Support.StartRecordingServer();
        string path = Path.Combine(Support.NewDirectory(), "demo.json");
        File.WriteAllText(
            path,
            $"{{\"schema\":4,\"engine\":\"chrome\",\"pid\":0," +
            $"\"browser_ws_url\":\"ws://127.0.0.1:{server.Port}/devtools/browser/x\",\"target_id\":\"T 1\"}}");

        await Sessions.CloseAttachedTargetAsync(path, TimeSpan.FromSeconds(2));

        Assert.That(server.Paths, Does.Contain("/json/close/T%201"));
    }

    /// <summary>An endpoint that cannot be reached is reported.</summary>
    [Test]
    public void AnUnreachableEndpointIsReported()
    {
        RecordingServer server = new();
        int port = server.Port;
        server.Dispose();
        string path = Path.Combine(Support.NewDirectory(), "demo.json");
        File.WriteAllText(
            path,
            "{\"schema\":4,\"engine\":\"chrome\",\"pid\":0," +
            $"\"browser_ws_url\":\"ws://127.0.0.1:{port}/devtools/browser/x\",\"target_id\":\"T1\"}}");

        SessionException error = Assert.ThrowsAsync<SessionException>(
            async () => await Sessions.CloseAttachedTargetAsync(path, TimeSpan.FromMilliseconds(500)))!;

        Assert.That(error.Message, Does.Contain("could not connect"));
    }

    /// <summary>A target the browser no longer has is not an error.</summary>
    [Test]
    public async Task AMissingTargetIsNotAnError()
    {
        using RecordingServer server = new(status: 404, body: "no target with given id");
        string path = Path.Combine(Support.NewDirectory(), "demo.json");
        File.WriteAllText(
            path,
            "{\"schema\":4,\"engine\":\"chrome\",\"pid\":0," +
            $"\"browser_ws_url\":\"ws://127.0.0.1:{server.Port}/devtools/browser/x\",\"target_id\":\"T1\"}}");

        await Sessions.CloseAttachedTargetAsync(path, TimeSpan.FromSeconds(2));
    }

    /// <summary>An endpoint that refuses the close is reported with its status.</summary>
    [Test]
    public void ARefusedCloseIsReported()
    {
        using RecordingServer server = new(status: 500, body: "boom");
        string path = Path.Combine(Support.NewDirectory(), "demo.json");
        File.WriteAllText(
            path,
            "{\"schema\":4,\"engine\":\"chrome\",\"pid\":0," +
            $"\"browser_ws_url\":\"ws://127.0.0.1:{server.Port}/devtools/browser/x\",\"target_id\":\"T1\"}}");

        SessionException error = Assert.ThrowsAsync<SessionException>(
            async () => await Sessions.CloseAttachedTargetAsync(path, TimeSpan.FromSeconds(2)))!;

        Assert.That(error.Message, Does.Contain("500"));
    }

    /// <summary>A managed session is not closed over DevTools.</summary>
    [Test]
    public async Task AManagedSessionIsNotClosedOverDevTools()
    {
        using RecordingServer server = Support.StartRecordingServer();
        string path = Path.Combine(Support.NewDirectory(), "demo.json");
        File.WriteAllText(
            path,
            $"{{\"schema\":4,\"engine\":\"chrome\",\"pid\":{Environment.ProcessId}," +
            $"\"browser_ws_url\":\"ws://127.0.0.1:{server.Port}/devtools/browser/x\",\"target_id\":\"T1\"}}");

        await Sessions.CloseAttachedTargetAsync(path, TimeSpan.FromSeconds(1));

        Assert.That(server.Paths, Is.Empty);
    }

    /// <summary>An attached Firefox session is left to the CLI.</summary>
    [Test]
    public async Task AnAttachedFirefoxSessionIsLeftToTheCli()
    {
        using RecordingServer server = Support.StartRecordingServer();
        string path = Path.Combine(Support.NewDirectory(), "demo.json");
        File.WriteAllText(
            path,
            $"{{\"schema\":4,\"engine\":\"firefox\",\"pid\":0," +
            $"\"browser_ws_url\":\"ws://127.0.0.1:{server.Port}/devtools/browser/x\",\"target_id\":\"T1\"}}");

        await Sessions.CloseAttachedTargetAsync(path, TimeSpan.FromSeconds(1));

        Assert.That(server.Paths, Is.Empty);
    }

    /// <summary>A record from a newer schema is not interpreted.</summary>
    [Test]
    public async Task ANewerRecordIsNotInterpreted()
    {
        using RecordingServer server = Support.StartRecordingServer();
        string path = Path.Combine(Support.NewDirectory(), "demo.json");
        File.WriteAllText(
            path,
            $"{{\"schema\":99,\"engine\":\"chrome\",\"pid\":0," +
            $"\"browser_ws_url\":\"ws://127.0.0.1:{server.Port}/devtools/browser/x\",\"target_id\":\"T1\"}}");

        await Sessions.CloseAttachedTargetAsync(path, TimeSpan.FromSeconds(1));

        Assert.That(server.Paths, Is.Empty);
    }

    /// <summary>An attached session without its target details is an error.</summary>
    [Test]
    public void AnAttachedSessionWithoutTargetDetailsIsAnError()
    {
        string path = Path.Combine(Support.NewDirectory(), "demo.json");
        File.WriteAllText(path, "{\"schema\":4,\"engine\":\"chrome\",\"pid\":0}");

        SessionException error = Assert.ThrowsAsync<SessionException>(
            async () => await Sessions.CloseAttachedTargetAsync(path, TimeSpan.FromSeconds(1)))!;

        Assert.That(error.Message, Does.Contain("target"));
    }

    /// <summary>A remote DevTools endpoint is not opened.</summary>
    [Test]
    public async Task ARemoteEndpointIsNotOpened()
    {
        string path = Path.Combine(Support.NewDirectory(), "demo.json");
        File.WriteAllText(
            path,
            "{\"schema\":4,\"engine\":\"chrome\",\"pid\":0," +
            "\"browser_ws_url\":\"ws://browser.example.invalid/devtools/browser/x\",\"target_id\":\"T1\"}");

        await Sessions.CloseAttachedTargetAsync(path, TimeSpan.FromSeconds(1));

        Assert.That(Sessions.DevtoolsHttpBase("ws://browser.example.invalid/x"), Is.Null);
    }

    /// <summary>A loopback websocket URL yields its HTTP base.</summary>
    /// <param name="wsUrl">The websocket URL.</param>
    /// <param name="expected">The expected base.</param>
    [TestCase("ws://127.0.0.1:9222/devtools/browser/x", "http://127.0.0.1:9222")]
    [TestCase("ws://localhost:9223/", "http://localhost:9223")]
    [TestCase("ws://[::1]:9224/x", "http://[::1]:9224")]
    [TestCase("ws://127.0.0.1/devtools", "http://127.0.0.1:80")]
    public void ALoopbackUrlYieldsItsBase(string wsUrl, string expected)
    {
        Assert.That(Sessions.DevtoolsHttpBase(wsUrl), Is.EqualTo(expected));
    }

    /// <summary>Anything that is not a loopback websocket URL yields nothing.</summary>
    /// <param name="wsUrl">The URL.</param>
    [TestCase("http://127.0.0.1:9222/x")]
    [TestCase("wss://127.0.0.1:9222/x")]
    [TestCase("not a url")]
    public void ANonLoopbackUrlYieldsNothing(string wsUrl)
    {
        Assert.That(Sessions.DevtoolsHttpBase(wsUrl), Is.Null);
    }

    /// <summary>A process answers for its own engine.</summary>
    /// <param name="command">The command line.</param>
    /// <param name="engine">The engine.</param>
    [TestCase("/opt/google/chrome/chrome --headless", "chrome")]
    [TestCase("/usr/bin/chromium-browser", "chrome")]
    [TestCase("/usr/lib/firefox/firefox", "firefox")]
    public void AProcessMatchesItsEngine(string command, string engine)
    {
        Assert.That(Sessions.CommandMatchesEngine(command, engine), Is.True);
    }

    /// <summary>A process of another engine does not match.</summary>
    [Test]
    public void AProcessOfAnotherEngineDoesNotMatch()
    {
        Assert.That(Sessions.CommandMatchesEngine("/usr/lib/firefox/firefox", "chrome"), Is.False);
        Assert.That(Sessions.CommandMatchesEngine("/opt/google/chrome/chrome", "firefox"), Is.False);
    }

    /// <summary>Closing a session with no record runs the command and leaves nothing reserved.</summary>
    [Test]
    public async Task ClosingWithoutARecordStillRuns()
    {
        string record = Support.RecorderPath();
        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        environment["FLASHBROWSE_FAKE_DELETE_SESSION"] = "1";
        FlashbrowseClient client = Support.FakeClient(environment, record);

        await client.CloseAsync(new CloseOptions { SessionId = "never-opened" });

        Assert.That(Support.LastArgv(record), Is.EqualTo(new[] { "close", "--session-id", "never-opened" }));
        Assert.That(
            Sessions.Reservation(Sessions.PersistentPath(
                "never-opened", ClientEnvironment.For(environment), HostPlatform.Current.OsName, null)!),
            Is.Null);
    }

    /// <summary>A record that cannot be read leaves the id usable instead of opening forever.</summary>
    [Test]
    public async Task AnUnreadableRecordLeavesTheIdUsable()
    {
        string record = Support.RecorderPath();
        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        environment["FLASHBROWSE_FAKE_DELETE_SESSION"] = "1";
        FlashbrowseClient client = Support.FakeClient(environment, record);
        string path = SessionPath(environment, "broken");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{not json");

        SessionException error = Assert.ThrowsAsync<SessionException>(
            async () => await client.OpenAsync("example.com", new OpenOptions { SessionId = "broken" }))!;
        Assert.That(error.Message, Does.Contain("Remove it"));
        Assert.That(Sessions.Reservation(path), Is.Null, "the failed open still holds the id");

        File.Delete(path);
        await client.CloseAsync(new CloseOptions { SessionId = "broken" });

        Assert.That(Sessions.Reservation(path), Is.Null);
        Assert.That(Support.LastArgv(record), Is.EqualTo(new[] { "close", "--session-id", "broken" }));
    }

    /// <summary>A lock another process holds leaves the id usable once the holder goes.</summary>
    [Test]
    public async Task AHeldLockLeavesTheIdUsable()
    {
        string record = Support.RecorderPath();
        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        environment["FLASHBROWSE_FAKE_DELETE_SESSION"] = "1";
        FlashbrowseClient client = Support.FakeClient(environment, record);
        string path = SessionPath(environment, "busy");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        SessionLock holder = SessionLock.Acquire(path);
        try
        {
            SessionException error = Assert.ThrowsAsync<SessionException>(
                async () => await client.OpenAsync("example.com", new OpenOptions { SessionId = "busy" }))!;
            Assert.That(error.Message, Does.Contain("another process"));
            Assert.That(Sessions.Reservation(path), Is.Null, "the refused open still holds the id");
        }
        finally
        {
            holder.Dispose();
        }

        await client.CloseAsync(new CloseOptions { SessionId = "busy" });

        Assert.That(Sessions.Reservation(path), Is.Null);
    }

    /// <summary>A close whose command fails leaves the id usable for the next attempt.</summary>
    [Test]
    public void AFailedCloseLeavesTheIdUsable()
    {
        string record = Support.RecorderPath();
        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        FlashbrowseClient client = Support.FakeClient(environment, record, "fail");
        string path = SessionPath(environment, "wedged");

        Assert.ThrowsAsync<FlashbrowseException>(
            async () => await client.CloseAsync(new CloseOptions { SessionId = "wedged" }));

        Assert.That(Sessions.Reservation(path), Is.Null, "the failed close still holds the id");
    }

    /// <summary>The record path for an id in an isolated environment.</summary>
    /// <param name="environment">The environment overlay.</param>
    /// <param name="sessionId">The id.</param>
    /// <returns>The record path.</returns>
    private static string SessionPath(Dictionary<string, string> environment, string sessionId) =>
        Sessions.PersistentPath(sessionId, ClientEnvironment.For(environment), HostPlatform.Current.OsName, null)!;

    /// <summary>A close in progress in this process refuses a second one.</summary>
    [Test]
    public void ACloseInProgressRefusesASecondOne()
    {
        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        FlashbrowseClient client = Support.FakeClient(environment, Support.RecorderPath());
        string path = Sessions.PersistentPath(
            "demo", ClientEnvironment.For(environment), HostPlatform.Current.OsName, null)!;
        Sessions.Reserve(path, "opening");
        try
        {
            Assert.ThrowsAsync<SessionException>(
                async () => await client.CloseAsync(new CloseOptions { SessionId = "demo" }));
        }
        finally
        {
            Sessions.Release(path);
        }
    }
}
