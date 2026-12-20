using NUnit.Framework;

namespace Flashbrowse.Tests;

/// <summary>Cases C11 to C14: running the CLI and reporting what happened.</summary>
[TestFixture]
public sealed class ConformanceProcessTests
{
    /// <summary>C11: stdout is returned untouched.</summary>
    [Test]
    public async Task C11StdoutIsReturnedUntouched()
    {
        FlashbrowseClient client = Support.FakeClient(Support.IsolatedEnvironment(), Support.RecorderPath(), "raw");

        string output = await client.RunAsync(new[] { "--version" });

        Assert.That(output, Is.EqualTo("flashbrowse 1.13.0 \n\n"));
    }

    /// <summary>C12: a failing command raises a typed error with its exit code and stderr.</summary>
    [Test]
    public void C12AFailingCommandReportsItsExitCode()
    {
        string record = Support.RecorderPath();
        FlashbrowseClient client = Support.FakeClient(Support.IsolatedEnvironment(), record, "fail");

        FlashbrowseException error = Assert.ThrowsAsync<FlashbrowseException>(
            async () => await client.RunAsync(new[] { "--version" }))!;

        Assert.That(error.ExitCode, Is.EqualTo(3));
        Assert.That(error.StderrTail, Does.Contain("boom"));
        Assert.That(error.Command, Is.EqualTo(new[] { "--version" }));
    }

    /// <summary>C13: output past the limit stops the child.</summary>
    [Test]
    public void C13OutputPastTheLimitStopsTheChild()
    {
        Dictionary<string, string> environment = Support.IsolatedEnvironment();
        environment["FLASHBROWSE_FAKE_BYTES"] = (8 << 20).ToString(System.Globalization.CultureInfo.InvariantCulture);
        FlashbrowseClient client = Support.FakeClient(environment, Support.RecorderPath(), "flood");
        DateTime started = DateTime.UtcNow;

        Assert.ThrowsAsync<OutputLimitException>(async () => await client.RunAsync(
            new[] { "--version" },
            new RunOptions { MaxOutputBytes = 4096 }));

        Assert.That(DateTime.UtcNow - started, Is.LessThan(TimeSpan.FromSeconds(20)), "the child was drained");
    }

    /// <summary>C14: a timeout ends the process.</summary>
    [Test]
    public void C14ATimeoutEndsTheProcess()
    {
        string record = Support.RecorderPath();
        FlashbrowseClient client = Support.FakeClient(Support.IsolatedEnvironment(), record, "hang");

        Assert.ThrowsAsync<CommandTimeoutException>(async () => await client.RunAsync(
            new[] { "--version" },
            new RunOptions { Timeout = TimeSpan.FromMilliseconds(500) }));

        var entries = Support.Invocations(record);
        Assert.That(entries, Is.Not.Empty, "the fake recorded no invocation");
        int pid = entries[0]["pid"]!.GetValue<int>();
        Assert.That(Support.WaitGone(pid, TimeSpan.FromSeconds(5)), Is.True, $"pid {pid} still runs");
    }
}
