using NUnit.Framework;

namespace Flashbrowse.Tests;

/// <summary>Cases C22 to C27: persistent session records, locks, and attached tabs.</summary>
[TestFixture]
public sealed class ConformanceSessionTests
{
    /// <summary>C22: an unusable session id is passed through, not managed.</summary>
    [Test]
    public async Task C22AnUnusableSessionIdIsPassedThrough()
    {
        string record = Support.RecorderPath();
        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        FlashbrowseClient client = Support.FakeClient(environment, record);

        await client.OpenAsync("example.com", new OpenOptions { SessionId = "not a session id" });

        List<string> argv = Support.LastArgv(record);
        int index = argv.IndexOf("--session-id");
        Assert.That(index, Is.GreaterThanOrEqualTo(0), "the session id was dropped");
        Assert.That(argv[index + 1], Is.EqualTo("not a session id"));
        string sessions = Path.Combine(environment["XDG_CACHE_HOME"], "flashbrowse", "sessions");
        Assert.That(
            Directory.Exists(sessions) ? Directory.GetFiles(sessions, "*.open.lock") : Array.Empty<string>(),
            Is.Empty,
            "an unusable session id was locked");
    }

    /// <summary>C23: a live session refuses a second open.</summary>
    [Test]
    public void C23ALiveSessionRefusesASecondOpen()
    {
        string record = Support.RecorderPath();
        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        FlashbrowseClient client = Support.FakeClient(environment, record);
        string sessionPath = SessionPath(client, "demo");
        Directory.CreateDirectory(Path.GetDirectoryName(sessionPath)!);
        File.WriteAllText(sessionPath, "{\"schema\":4,\"engine\":\"chrome\",\"pid\":4242}");
        Func<SessionRecord?, bool> previous = Sessions.RecordLive;
        Sessions.RecordLive = _ => true;
        try
        {
            Assert.ThrowsAsync<SessionException>(
                async () => await client.OpenAsync("example.com", new OpenOptions { SessionId = "demo" }));
            Assert.That(Support.Invocations(record), Is.Empty, "a taken session still spawned the binary");
        }
        finally
        {
            Sessions.RecordLive = previous;
        }
    }

    /// <summary>C24: a lock left by a dead process is stolen.</summary>
    [Test]
    public async Task C24ALockLeftByADeadProcessIsStolen()
    {
        string record = Support.RecorderPath();
        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        FlashbrowseClient client = Support.FakeClient(environment, record);
        string sessionPath = SessionPath(client, "demo");
        Directory.CreateDirectory(Path.GetDirectoryName(sessionPath)!);
        string lockPath = sessionPath + ".open.lock";
        File.WriteAllText(lockPath, $"{{\"pid\":{Support.DeadPid()},\"token\":\"stale\"}}");

        await client.OpenAsync("example.com", new OpenOptions { SessionId = "demo" });

        List<string> argv = Support.LastArgv(record);
        Assert.That(argv.Take(2), Is.EqualTo(new[] { "open", "example.com" }));
        Assert.That(File.Exists(lockPath), Is.False, "the stolen lock was left behind");
    }

    /// <summary>C25: an unreadable record is an error, not an absent session.</summary>
    [Test]
    public void C25AnUnreadableRecordIsAnError()
    {
        string record = Support.RecorderPath();
        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        FlashbrowseClient client = Support.FakeClient(environment, record);
        string sessionPath = SessionPath(client, "demo");
        Directory.CreateDirectory(Path.GetDirectoryName(sessionPath)!);
        File.WriteAllText(sessionPath, "{not json");

        SessionException error = Assert.ThrowsAsync<SessionException>(
            async () => await client.OpenAsync("example.com", new OpenOptions { SessionId = "demo" }))!;

        Assert.That(error.Message, Does.Contain(sessionPath));
        Assert.That(Support.Invocations(record), Is.Empty, "an unreadable record still spawned the binary");
    }

    /// <summary>C26: close removes the record, releases the lock, and closes an attached tab.</summary>
    [Test]
    public async Task C26CloseRemovesTheRecordAndClosesAnAttachedTab()
    {
        using RecordingServer server = Support.StartRecordingServer();
        string record = Support.RecorderPath();
        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        environment["FLASHBROWSE_FAKE_DELETE_SESSION"] = "1";
        FlashbrowseClient client = Support.FakeClient(environment, record);
        string sessionPath = SessionPath(client, "demo");
        Directory.CreateDirectory(Path.GetDirectoryName(sessionPath)!);
        File.WriteAllText(
            sessionPath,
            $"{{\"schema\":4,\"engine\":\"chrome\",\"pid\":0," +
            $"\"browser_ws_url\":\"ws://127.0.0.1:{server.Port}/devtools/browser/abc\",\"target_id\":\"T1\"}}");

        await client.CloseAsync(new CloseOptions { SessionId = "demo" });

        Assert.That(server.Paths, Does.Contain("/json/close/T1"), "the attached tab was never closed");
        Assert.That(Support.LastArgv(record), Is.EqualTo(new[] { "close", "--session-id", "demo" }));
        Assert.That(File.Exists(sessionPath + ".open.lock"), Is.False, "the session lock was left behind");
        Assert.That(Sessions.Reservation(sessionPath), Is.Null, "the session is still reserved");
    }

    /// <summary>C27: session records live where the CLI puts them.</summary>
    [Test]
    public void C27RecordsLiveWhereTheCliPutsThem()
    {
        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        ClientEnvironment clientEnvironment = ClientEnvironment.For(environment);
        string expected = Path.Combine(environment["XDG_CACHE_HOME"], "flashbrowse", "sessions", "demo.json");

        Assert.That(
            Sessions.PersistentPath("demo", clientEnvironment, "linux", "/"),
            Is.EqualTo(expected));
        Assert.That(
            Sessions.PersistentPath("bad id", clientEnvironment, "linux", "/"),
            Is.Null,
            "an unusable id still produced a path");

        string localAppData = Path.Combine(Support.NewDirectory(), "AppData", "Local");
        Dictionary<string, string> windows = new(StringComparer.Ordinal) { ["LOCALAPPDATA"] = localAppData };
        Assert.That(
            Sessions.PersistentPath("demo", ClientEnvironment.For(windows), "windows", null),
            Is.EqualTo(Path.Combine(localAppData, "flashbrowse", "sessions", "demo.json")));
    }

    /// <summary>Returns the record path a client would use for a session id.</summary>
    /// <param name="client">The client.</param>
    /// <param name="sessionId">The session id.</param>
    /// <returns>The record path.</returns>
    private static string SessionPath(FlashbrowseClient client, string sessionId) =>
        Sessions.PersistentPath(
            sessionId,
            ClientEnvironment.For(client.Options.Environment),
            client.Resolver.Platform.OsName,
            null)!;
}
