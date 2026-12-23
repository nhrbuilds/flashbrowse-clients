using NUnit.Framework;

namespace Flashbrowse.Tests;

/// <summary>
/// Running a command: exit codes, streams, limits, termination, and the child
/// process object.
/// </summary>
[TestFixture]
public sealed class ProcessSurfaceTests
{
    /// <summary>A child's exit code is reported exactly, whatever it is.</summary>
    /// <param name="code">The code the child exits with.</param>
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(64)]
    [TestCase(126)]
    [TestCase(127)]
    [TestCase(130)]
    [TestCase(137)]
    public void AnExitCodeIsReportedExactly(int code)
    {
        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        environment["FLASHBROWSE_FAKE_EXIT"] = code.ToString(System.Globalization.CultureInfo.InvariantCulture);
        FlashbrowseClient client = Support.FakeClient(environment, Support.RecorderPath(), "exit");

        FlashbrowseException error = Assert.ThrowsAsync<FlashbrowseException>(
            async () => await client.RunAsync(new[] { "--version" }))!;

        Assert.That(error.ExitCode, Is.EqualTo(code));
        Assert.That(error.Message, Does.Contain(code.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }

    /// <summary>An empty standard output is returned as an empty string, not as null.</summary>
    [Test]
    public async Task EmptyOutputIsAnEmptyString()
    {
        FlashbrowseClient client = Support.FakeClient(Support.IsolatedEnvironment(), Support.RecorderPath(), "exit");

        Assert.That(await client.RunAsync(new[] { "--version" }), Is.Empty);
    }

    /// <summary>UTF-8 output is decoded exactly, including characters outside the basic plane.</summary>
    [Test]
    public async Task UnicodeOutputIsDecoded()
    {
        FlashbrowseClient client = Support.FakeClient(Support.IsolatedEnvironment(), Support.RecorderPath(), "unicode");

        Assert.That(await client.RunAsync(new[] { "--version" }), Is.EqualTo("h\u00e9llo \u4e16\u754c \ud83d\ude00\n"));
    }

    /// <summary>Output exactly at the limit is returned whole.</summary>
    [Test]
    public async Task OutputExactlyAtTheLimitIsAccepted()
    {
        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        environment["FLASHBROWSE_FAKE_BYTES"] = "4096";
        FlashbrowseClient client = Support.FakeClient(environment, Support.RecorderPath(), "spew");

        string output = await client.RunAsync(new[] { "--version" }, new RunOptions { MaxOutputBytes = 4096 });

        Assert.That(output, Has.Length.EqualTo(4096));
    }

    /// <summary>One byte past the limit stops the child instead of being truncated.</summary>
    [Test]
    public void OneBytePastTheLimitIsStopped()
    {
        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        environment["FLASHBROWSE_FAKE_BYTES"] = "4097";
        FlashbrowseClient client = Support.FakeClient(environment, Support.RecorderPath(), "spew");

        OutputLimitException error = Assert.ThrowsAsync<OutputLimitException>(
            async () => await client.RunAsync(new[] { "--version" }, new RunOptions { MaxOutputBytes = 4096 }))!;

        Assert.That(error.Message, Does.Contain("4096"));
    }

    /// <summary>Standard error is reported, never mixed into the returned output.</summary>
    [Test]
    public async Task StderrIsReportedAndNotReturned()
    {
        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        environment["FLASHBROWSE_FAKE_STDERR"] = "a warning";
        environment["FLASHBROWSE_FAKE_EXIT"] = "0";
        FlashbrowseClient client = Support.FakeClient(environment, Support.RecorderPath(), "fail");

        Assert.That(await client.RunAsync(new[] { "--version" }), Is.Empty);
    }

    /// <summary>A long standard error is cut to a tail, and the cut is marked.</summary>
    [Test]
    public void AFloodOfStderrIsCutToATail()
    {
        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        environment["FLASHBROWSE_FAKE_BYTES"] = "262144";
        FlashbrowseClient client = Support.FakeClient(environment, Support.RecorderPath(), "stderrflood");

        FlashbrowseException error = Assert.ThrowsAsync<FlashbrowseException>(
            async () => await client.RunAsync(new[] { "--version" }))!;

        Assert.That(error.StderrTail, Does.StartWith("[stderr excerpt truncated]"));
        Assert.That(error.StderrTail!.Length, Is.LessThan(5000));
    }

    /// <summary>Arguments with spaces, unicode, and leading dashes reach the child unchanged.</summary>
    [Test]
    public async Task ArgumentsReachTheChildUnchanged()
    {
        string record = Support.RecorderPath();
        FlashbrowseClient client = Support.FakeClient(Support.IsolatedEnvironment(), record);
        string[] arguments = { "open", "https://example.com/a b", "--section=-odd", "--out", "caf\u00e9.txt" };

        await client.RunAsync(arguments);

        Assert.That(Support.LastArgv(record), Is.EqualTo(arguments));
    }

    /// <summary>A child that ignores <c>SIGTERM</c> is killed after the grace period.</summary>
    [Test]
    public void AChildThatIgnoresTerminationIsKilled()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Ignore("Windows has no signals to ignore");
            return;
        }
        string record = Support.RecorderPath();
        FlashbrowseClient client = Support.FakeClient(Support.IsolatedEnvironment(), record, "ignoreterm");
        DateTime started = DateTime.UtcNow;

        CommandTimeoutException error = Assert.ThrowsAsync<CommandTimeoutException>(
            async () => await client.RunAsync(
                new[] { "--version" },
                new RunOptions { Timeout = TimeSpan.FromMilliseconds(400) }))!;

        Assert.That(DateTime.UtcNow - started, Is.LessThan(TimeSpan.FromSeconds(10)), "the child outlived the kill");
        Assert.That(error.Signal, Is.EqualTo(9), "the kill is not reported");
        int pid = Support.Invocations(record)[0]["pid"]!.GetValue<int>();
        Assert.That(Support.WaitGone(pid, TimeSpan.FromSeconds(5)), Is.True);
    }

    /// <summary>Cancelling the token ends the child and surfaces the cancellation.</summary>
    [Test]
    public void CancellingEndsTheChild()
    {
        string record = Support.RecorderPath();
        FlashbrowseClient client = Support.FakeClient(Support.IsolatedEnvironment(), record, "hang");
        using CancellationTokenSource cancellation = new(TimeSpan.FromMilliseconds(300));

        Assert.ThrowsAsync<OperationCanceledException>(
            async () => await client.RunAsync(new[] { "--version" }, null, cancellation.Token));

        int pid = Support.Invocations(record)[0]["pid"]!.GetValue<int>();
        Assert.That(Support.WaitGone(pid, TimeSpan.FromSeconds(5)), Is.True);
    }

    /// <summary>With no timeout, a child that finishes is waited for.</summary>
    [Test]
    public async Task NoTimeoutWaitsForTheChild()
    {
        FlashbrowseClient client = Support.FakeClient(Support.IsolatedEnvironment(), Support.RecorderPath());

        Assert.That(await client.RunAsync(new[] { "--version" }), Is.EqualTo("[\"--version\"]"));
    }

    /// <summary>A negative output limit is refused before anything is spawned.</summary>
    [Test]
    public void ANegativeOutputLimitIsRefused()
    {
        string record = Support.RecorderPath();
        FlashbrowseClient client = Support.FakeClient(Support.IsolatedEnvironment(), record);

        Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            async () => await client.RunAsync(new[] { "--version" }, new RunOptions { MaxOutputBytes = -1 }));
        Assert.That(Support.Invocations(record), Is.Empty);
    }

    /// <summary>A spawned child carries pipes, a pid, and a null exit code while it runs.</summary>
    [Test]
    public async Task ASpawnedChildHasPipesAndAPid()
    {
        FlashbrowseClient client = Support.FakeClient(Support.IsolatedEnvironment(), Support.RecorderPath(), "hang");
        await using ChildProcess child = await client.SpawnAsync(new[] { "--version" });

        Assert.That(child.Pid, Is.GreaterThan(0));
        Assert.That(child.StandardInput, Is.Not.Null);
        Assert.That(child.StandardOutput, Is.Not.Null);
        Assert.That(child.StandardError, Is.Not.Null);
        Assert.That(child.ExitCode, Is.Null);
        Assert.That(child.ExecutablePath, Is.EqualTo(Support.FakePath()));

        child.Kill();
        await child.WaitForExitAsync();
    }

    /// <summary>A spawned child's standard output can be read as it is written.</summary>
    [Test]
    public async Task ASpawnedChildsOutputIsReadable()
    {
        FlashbrowseClient client = Support.FakeClient(Support.IsolatedEnvironment(), Support.RecorderPath(), "unicode");
        await using ChildProcess child = await client.SpawnAsync(new[] { "--version" });

        using StreamReader reader = new(child.StandardOutput!);
        string? line = await reader.ReadLineAsync();
        await child.WaitForExitAsync();

        Assert.That(line, Is.EqualTo("h\u00e9llo \u4e16\u754c \ud83d\ude00"));
        Assert.That(child.ExitCode, Is.EqualTo(0));
    }

    /// <summary>The child's exit code is what a wait reports.</summary>
    [Test]
    public async Task WaitForExitReturnsTheExitCode()
    {
        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        environment["FLASHBROWSE_FAKE_EXIT"] = "64";
        FlashbrowseClient client = Support.FakeClient(environment, Support.RecorderPath(), "exit");
        await using ChildProcess child = await client.SpawnAsync(new[] { "--version" });

        Assert.That(await child.WaitForExitAsync(), Is.EqualTo(64));
    }

    /// <summary>Terminating a child asks it to stop, and it stops.</summary>
    [Test]
    public async Task TerminateStopsTheChild()
    {
        FlashbrowseClient client = Support.FakeClient(Support.IsolatedEnvironment(), Support.RecorderPath(), "hang");
        await using ChildProcess child = await client.SpawnAsync(new[] { "--version" });

        child.Terminate();

        // The child's own exit is the evidence: a pid probe can read a reused
        // id as still running once the machine has spawned many processes.
        Assert.That(
            child.WaitForExitAsync().Wait(TimeSpan.FromSeconds(10)),
            Is.True,
            $"the child outlived SIGTERM: {Support.Describe(child.Pid)}");
    }

    /// <summary>Killing a child ends it immediately.</summary>
    [Test]
    public async Task KillEndsTheChild()
    {
        FlashbrowseClient client = Support.FakeClient(Support.IsolatedEnvironment(), Support.RecorderPath(), "hang");
        await using ChildProcess child = await client.SpawnAsync(new[] { "--version" });

        child.Kill();

        Assert.That(
            child.WaitForExitAsync().Wait(TimeSpan.FromSeconds(10)),
            Is.True,
            $"the child outlived SIGKILL: {Support.Describe(child.Pid)}");
    }

    /// <summary>An inheriting child has no pipes and reaches the same executable.</summary>
    [Test]
    public async Task AnInheritingChildHasNoPipes()
    {
        string record = Support.RecorderPath();
        // The "exit" mode prints nothing: an inheriting child writes to this
        // process's own stdout, so a talking fake would land in the test log.
        FlashbrowseClient client = Support.FakeClient(Support.IsolatedEnvironment(), record, "exit");
        await using ChildProcess child = await client.SpawnAsync(
            new[] { "--engine", "firefox", "open", "example.com" },
            new SpawnOptions { Inherit = true });

        Assert.That(child.Inherited, Is.True);
        Assert.That(child.StandardOutput, Is.Null);
        Assert.That(child.StandardInput, Is.Null);
        await child.WaitForExitAsync();
        Assert.That(Support.LastArgv(record).Take(2), Is.EqualTo(new[] { "--engine", "firefox" }));
    }

    /// <summary>Disposing a spawned child releases it without killing it twice.</summary>
    [Test]
    public async Task DisposingASpawnedChildReleasesIt()
    {
        FlashbrowseClient client = Support.FakeClient(Support.IsolatedEnvironment(), Support.RecorderPath(), "exit");
        ChildProcess child = await client.SpawnAsync(new[] { "--version" });
        int code = await child.WaitForExitAsync();

        await child.DisposeAsync();

        Assert.That(code, Is.EqualTo(0));
    }

    /// <summary>A missing executable is reported with the command that could not start.</summary>
    [Test]
    public void AMissingExecutableIsReported()
    {
        string missing = Path.Combine(Support.NewDirectory(), "not-there");
        FlashbrowseClient client = new(new FlashbrowseOptions
        {
            BinaryPath = missing,
            Environment = Support.IsolatedEnvironment(),
        });

        FlashbrowseException error = Assert.ThrowsAsync<FlashbrowseException>(
            async () => await client.RunAsync(new[] { "--version" }))!;

        Assert.That(error.BinaryPath, Is.EqualTo(missing));
        Assert.That(error.Command, Is.EqualTo(new[] { "--version" }));
        Assert.That(error.InnerException, Is.Not.Null);
    }

    /// <summary>A bare configured name is found on the client's own PATH.</summary>
    [Test]
    public async Task ABareConfiguredNameUsesTheClientsPath()
    {
        string directory = Support.NewDirectory();
        Support.InstallFake(directory, "flashbrowse");
        string record = Support.RecorderPath();
        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        environment["PATH"] = directory;
        environment["FLASHBROWSE_FAKE_RECORD"] = record;
        FlashbrowseClient client = new(new FlashbrowseOptions { BinaryPath = "flashbrowse", Environment = environment });

        await client.RunAsync(new[] { "--version" });

        Assert.That(Support.Invocations(record), Has.Count.EqualTo(1), "the client's PATH did not name it");
    }

    /// <summary>A bare configured name is never taken from this process's PATH instead.</summary>
    [Test]
    public void ABareConfiguredNameIsNotTakenFromTheProcessPath()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Ignore("the fixture's name resolution differs on Windows");
        }
        string processOnly = Support.NewDirectory();
        Support.InstallFake(processOnly, "flashbrowse-parent-only");
        string clientDirectory = Support.NewDirectory();
        string? saved = Environment.GetEnvironmentVariable("PATH");
        try
        {
            Environment.SetEnvironmentVariable(
                "PATH", processOnly + Path.PathSeparator + (saved ?? string.Empty));
            Dictionary<string, string> environment = Support.IsolatedEnvironment();
            environment["PATH"] = clientDirectory;
            FlashbrowseClient client = new(new FlashbrowseOptions
            {
                BinaryPath = "flashbrowse-parent-only",
                Environment = environment,
            });

            BinaryNotFoundException error = Assert.ThrowsAsync<BinaryNotFoundException>(
                async () => await client.RunAsync(new[] { "--version" }))!;

            Assert.That(error.Message, Does.Contain("PATH"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", saved);
        }
    }

    /// <summary>A file that cannot be executed is reported rather than run.</summary>
    [Test]
    public void ANonExecutableFileIsReported()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Ignore("Unix file modes decide executability");
            return;
        }
        string directory = Support.NewDirectory();
        string candidate = Path.Combine(directory, "flashbrowse");
        File.WriteAllText(candidate, "#!/bin/sh\nexit 0\n");
        File.SetUnixFileMode(candidate, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        FlashbrowseClient client = new(new FlashbrowseOptions
        {
            BinaryPath = candidate,
            Environment = Support.IsolatedEnvironment(),
        });

        Assert.ThrowsAsync<FlashbrowseException>(async () => await client.RunAsync(new[] { "--version" }));
    }

    /// <summary>The working directory of a command is the client's, and a call can override it.</summary>
    [Test]
    public async Task TheWorkingDirectoryIsReported()
    {
        string record = Support.RecorderPath();
        string first = Support.NewDirectory();
        string second = Support.NewDirectory();
        FlashbrowseOptions options = Support.FakeOptions(Support.IsolatedEnvironment(), record);
        options.WorkingDirectory = first;
        FlashbrowseClient client = new(options);

        await client.RunAsync(new[] { "--version" });
        await client.RunAsync(new[] { "--version" }, new RunOptions { WorkingDirectory = second });

        Assert.That(Support.Invocations(record)[0]["cwd"]!.GetValue<string>(), Is.EqualTo(first));
        Assert.That(Support.Invocations(record)[1]["cwd"]!.GetValue<string>(), Is.EqualTo(second));
    }

    /// <summary>A call's environment overrides the client's for that call only.</summary>
    [Test]
    public async Task ACallsEnvironmentOverridesTheClients()
    {
        string record = Support.RecorderPath();
        string first = Path.Combine(Support.NewDirectory(), "first.jsonl");
        string second = Path.Combine(Support.NewDirectory(), "second.jsonl");
        FlashbrowseOptions options = Support.FakeOptions(Support.IsolatedEnvironment(), first);
        FlashbrowseClient client = new(options);

        await client.RunAsync(new[] { "--version" });
        await client.RunAsync(
            new[] { "--version" },
            new RunOptions { Environment = new Dictionary<string, string> { ["FLASHBROWSE_FAKE_RECORD"] = second } });

        Assert.That(Support.Invocations(first), Has.Count.EqualTo(1));
        Assert.That(Support.Invocations(second), Has.Count.EqualTo(1));
    }
}
