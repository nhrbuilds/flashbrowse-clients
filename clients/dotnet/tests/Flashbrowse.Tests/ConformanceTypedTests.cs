using NUnit.Framework;

namespace Flashbrowse.Tests;

/// <summary>Cases C15 to C21: the typed methods and the arguments they render.</summary>
[TestFixture]
public sealed class ConformanceTypedTests
{
    /// <summary>C15: global flags precede the command word.</summary>
    [Test]
    public async Task C15GlobalFlagsPrecedeTheCommandWord()
    {
        string record = Support.RecorderPath();
        FlashbrowseOptions options = Support.FakeOptions(Support.IsolatedEnvironment(), record);
        options.Engine = Engine.Firefox;
        FlashbrowseClient client = new(options);

        await client.RunAsync(new[] { "open", "example.com" });

        List<string> argv = Support.LastArgv(record);
        Assert.That(argv.Take(3), Is.EqualTo(new[] { "--engine", "firefox", "open" }));
    }

    /// <summary>C16: values that could read as flags are joined.</summary>
    [Test]
    public async Task C16ValuesThatReadAsFlagsAreJoined()
    {
        string record = Support.RecorderPath();
        FlashbrowseClient client = Support.FakeClient(Support.IsolatedEnvironment(), record);

        await client.OpenAsync("example.com", new OpenOptions
        {
            Out = string.Empty,
            Section = "-odd",
        });

        List<string> argv = Support.LastArgv(record);
        Assert.That(argv, Does.Contain("--out="), "an empty value was not joined");
        Assert.That(argv, Does.Contain("--section=-odd"), "a value that reads as a flag was not joined");
    }

    /// <summary>C17: optional booleans are always explicit.</summary>
    [Test]
    public async Task C17OptionalBooleansAreAlwaysExplicit()
    {
        string record = Support.RecorderPath();
        FlashbrowseOptions options = Support.FakeOptions(Support.IsolatedEnvironment(), record);
        options.NoSandbox = true;
        options.AllowFile = false;
        options.AllowLinkLocal = false;

        await new FlashbrowseClient(options).RunAsync(new[] { "--version" });

        List<string> argv = Support.LastArgv(record);
        Assert.That(argv, Does.Contain("--no-sandbox=true"));
        Assert.That(argv, Does.Contain("--allow-file=false"));
        Assert.That(argv, Does.Contain("--allow-link-local=false"));

        await Support.FakeClient(Support.IsolatedEnvironment(), record).RunAsync(new[] { "--version" });

        Assert.That(
            Support.LastArgv(record).Where(argument => argument.StartsWith("--no-sandbox", StringComparison.Ordinal) ||
                                                       argument.StartsWith("--allow-file", StringComparison.Ordinal) ||
                                                       argument.StartsWith("--allow-link-local", StringComparison.Ordinal)),
            Is.Empty,
            "an unset boolean was rendered");
    }

    /// <summary>C18: open renders its arguments in the documented order.</summary>
    [Test]
    public async Task C18OpenRendersItsArgumentsInOrder()
    {
        string record = Support.RecorderPath();
        FlashbrowseClient client = Support.FakeClient(Support.IsolatedEnvironment(), record);

        await client.OpenAsync("example.com", new OpenOptions
        {
            SessionId = "demo",
            CdpUrl = "ws://127.0.0.1:9222/devtools/browser/x",
            BidiUrl = "ws://127.0.0.1:9223",
            UserDataDir = "/tmp/profile",
            Geometry = true,
            MaxDepth = 3,
            Target = 5,
            Out = "/tmp/tree.txt",
            AutoOutlineTokens = 100,
            Section = "s2",
            Outline = true,
        });

        Assert.That(Support.LastArgv(record), Is.EqualTo(new[]
        {
            "open", "example.com",
            "--session-id", "demo",
            "--cdp-url", "ws://127.0.0.1:9222/devtools/browser/x",
            "--bidi-url", "ws://127.0.0.1:9223",
            "--user-data-dir", "/tmp/profile",
            "--geometry", "--max-depth", "3", "--target", "5", "--out", "/tmp/tree.txt",
            "--auto-outline-tokens", "100", "--section", "s2", "--outline",
        }));
    }

    /// <summary>C19: act takes the action id positionally and only outline flags.</summary>
    [Test]
    public async Task C19ActTakesTheActionIdPositionally()
    {
        string record = Support.RecorderPath();
        FlashbrowseClient client = Support.FakeClient(Support.IsolatedEnvironment(), record);

        await client.ActAsync(7, new ActOptions
        {
            SessionId = "demo",
            Action = BrowserAction.Fill,
            Value = "text",
            AutoOutlineTokens = 100,
            Section = "s2",
            Outline = true,
        });

        List<string> argv = Support.LastArgv(record);
        Assert.That(argv, Is.EqualTo(new[]
        {
            "act", "7", "--session-id", "demo", "--action", "fill", "--value", "text",
            "--auto-outline-tokens", "100", "--section", "s2", "--outline",
        }));
        foreach (string forbidden in new[] { "--geometry", "--max-depth", "--target", "--out" })
        {
            Assert.That(argv, Does.Not.Contain(forbidden), "act rendered a flag it does not accept");
        }
    }

    /// <summary>C20: update only checks under a package manager.</summary>
    [Test]
    public async Task C20UpdateOnlyChecks()
    {
        string record = Support.RecorderPath();
        FlashbrowseClient client = Support.FakeClient(Support.IsolatedEnvironment(), record);

        Assert.ThrowsAsync<FlashbrowseException>(async () => await client.UpdateAsync());
        Assert.That(Support.Invocations(record), Is.Empty, "update without check spawned the binary");

        await client.UpdateAsync(new UpdateOptions { Check = true });
        Assert.That(Support.LastArgv(record), Is.EqualTo(new[] { "update", "--check" }));
    }

    /// <summary>C21: an invalid choice is refused before spawning.</summary>
    [Test]
    public void C21AnInvalidChoiceIsRefusedBeforeSpawning()
    {
        string record = Support.RecorderPath();
        FlashbrowseOptions options = Support.FakeOptions(Support.IsolatedEnvironment(), record);
        options.Engine = (Engine)99;
        FlashbrowseClient client = new(options);

        ArgumentException error = Assert.ThrowsAsync<ArgumentException>(
            async () => await client.RunAsync(new[] { "--version" }))!;

        Assert.That(error.Message, Does.Contain("chrome, chromium, firefox"));
        Assert.That(Support.Invocations(record), Is.Empty, "an invalid option still spawned the binary");
    }
}
