using NUnit.Framework;

namespace Flashbrowse.Tests;

/// <summary>
/// Values that look like nothing: an empty string, a zero, a negative number.
/// Each is a value the binary receives, so each has to reach the argument list.
/// </summary>
[TestFixture]
public sealed class OptionValueTests
{
    /// <summary>An empty value is written joined, because it would read as no value at all.</summary>
    /// <param name="command">The command.</param>
    /// <param name="flag">The flag.</param>
    [TestCase("open", "--chrome-path")]
    [TestCase("open", "--firefox-path")]
    [TestCase("open", "--wss-ca-file")]
    [TestCase("open", "--cdp-url")]
    [TestCase("open", "--bidi-url")]
    [TestCase("open", "--user-data-dir")]
    [TestCase("open", "--session-id")]
    [TestCase("open", "--out")]
    [TestCase("open", "--section")]
    [TestCase("dump", "--out")]
    [TestCase("dump", "--section")]
    [TestCase("act", "--value")]
    [TestCase("act", "--section")]
    [TestCase("act", "--session-id")]
    [TestCase("mcp", "--storage-state-root")]
    [TestCase("mcp", "--file-root")]
    [TestCase("close", "--session-id")]
    public void AnEmptyValueIsWrittenJoined(string command, string flag)
    {
        Scenario scenario = new();
        Assert.That(Empty(command, flag, scenario), Is.True, $"{command} has no option for {flag}");

        List<string> argv = TypedSurface.ArgvFor(command, scenario);

        Assert.That(argv, Has.Some.EqualTo(flag + "="), $"{command}: {flag} with an empty value was dropped");
        Assert.That(argv.SkipWhile(argument => argument != flag + "=").Skip(1), Has.None.EqualTo(string.Empty));
    }

    /// <summary>A zero is a value, and reaches the argument list as one.</summary>
    /// <param name="command">The command.</param>
    /// <param name="flag">The flag.</param>
    [TestCase("open", "--max-depth")]
    [TestCase("open", "--target")]
    [TestCase("open", "--auto-outline-tokens")]
    [TestCase("dump", "--min-words")]
    [TestCase("dump", "--max-depth")]
    [TestCase("dump", "--target")]
    [TestCase("dump", "--auto-outline-tokens")]
    [TestCase("act", "--auto-outline-tokens")]
    [TestCase("stats", "--limit")]
    public void AZeroReachesTheArgumentList(string command, string flag)
    {
        Scenario scenario = new();
        Assert.That(Zero(command, flag, scenario), Is.True, $"{command} has no option for {flag}");

        List<string> argv = TypedSurface.ArgvFor(command, scenario);
        int index = argv.IndexOf(flag);

        Assert.That(index, Is.GreaterThanOrEqualTo(0), $"{command}: {flag} was not rendered");
        Assert.That(argv[index + 1], Is.EqualTo("0"), $"{command}: {flag} did not carry its zero");
    }

    /// <summary>A negative number is written joined, because the binary would read it as a flag.</summary>
    /// <param name="command">The command.</param>
    /// <param name="flag">The flag.</param>
    [TestCase("open", "--max-depth")]
    [TestCase("dump", "--target")]
    [TestCase("stats", "--limit")]
    public void ANegativeNumberIsWrittenJoined(string command, string flag)
    {
        Scenario scenario = new();
        Assert.That(Negative(command, flag, scenario), Is.True, $"{command} has no option for {flag}");

        List<string> argv = TypedSurface.ArgvFor(command, scenario);

        Assert.That(argv, Has.Some.EqualTo(flag + "=-1"), $"{command}: {flag} with a negative value was split");
    }

    /// <summary>A value with spaces reaches the child as one argument.</summary>
    [Test]
    public async Task AValueWithSpacesIsOneArgument()
    {
        string record = Support.RecorderPath();
        FlashbrowseClient client = Support.FakeClient(Support.IsolatedEnvironment(), record);

        await client.OpenAsync("example.com/with a space", new OpenOptions { Section = "the second section" });

        Assert.That(Support.LastArgv(record), Does.Contain("the second section"));
        Assert.That(Support.LastArgv(record), Does.Contain("example.com/with a space"));
    }

    /// <summary>Sets one flag's option to the empty string.</summary>
    /// <param name="command">The command.</param>
    /// <param name="flag">The flag.</param>
    /// <param name="scenario">The scenario to set.</param>
    /// <returns><see langword="true"/> when the flag has an option.</returns>
    private static bool Empty(string command, string flag, Scenario scenario)
    {
        switch (command, flag)
        {
            case ("open", "--chrome-path"): scenario.Global.ChromePath = string.Empty; return true;
            case ("open", "--firefox-path"): scenario.Global.FirefoxPath = string.Empty; return true;
            case ("open", "--wss-ca-file"): scenario.Global.WssCaFile = string.Empty; return true;
            case ("open", "--cdp-url"): scenario.Open.CdpUrl = string.Empty; return true;
            case ("open", "--bidi-url"): scenario.Open.BidiUrl = string.Empty; return true;
            case ("open", "--user-data-dir"): scenario.Open.UserDataDir = string.Empty; return true;
            case ("open", "--session-id"): scenario.Open.SessionId = string.Empty; return true;
            case ("open", "--out"): scenario.Open.Out = string.Empty; return true;
            case ("open", "--section"): scenario.Open.Section = string.Empty; return true;
            case ("dump", "--out"): scenario.Dump.Out = string.Empty; return true;
            case ("dump", "--section"): scenario.Dump.Section = string.Empty; return true;
            case ("act", "--value"): scenario.Act.Value = string.Empty; return true;
            case ("act", "--section"): scenario.Act.Section = string.Empty; return true;
            case ("act", "--session-id"): scenario.Act.SessionId = string.Empty; return true;
            case ("mcp", "--storage-state-root"): scenario.Mcp.StorageStateRoot = string.Empty; return true;
            case ("mcp", "--file-root"): scenario.Mcp.FileRoot = string.Empty; return true;
            case ("close", "--session-id"): scenario.Close.SessionId = string.Empty; return true;
            default: return false;
        }
    }

    /// <summary>Sets one flag's option to zero.</summary>
    /// <param name="command">The command.</param>
    /// <param name="flag">The flag.</param>
    /// <param name="scenario">The scenario to set.</param>
    /// <returns><see langword="true"/> when the flag has an option.</returns>
    private static bool Zero(string command, string flag, Scenario scenario)
    {
        switch (command, flag)
        {
            case ("open", "--max-depth"): scenario.Open.MaxDepth = 0; return true;
            case ("open", "--target"): scenario.Open.Target = 0; return true;
            case ("open", "--auto-outline-tokens"): scenario.Open.AutoOutlineTokens = 0; return true;
            case ("dump", "--min-words"): scenario.Dump.MinWords = 0; return true;
            case ("dump", "--max-depth"): scenario.Dump.MaxDepth = 0; return true;
            case ("dump", "--target"): scenario.Dump.Target = 0; return true;
            case ("dump", "--auto-outline-tokens"): scenario.Dump.AutoOutlineTokens = 0; return true;
            case ("act", "--auto-outline-tokens"): scenario.Act.AutoOutlineTokens = 0; return true;
            case ("stats", "--limit"): scenario.Stats.Limit = 0; return true;
            default: return false;
        }
    }

    /// <summary>Sets one flag's option to minus one.</summary>
    /// <param name="command">The command.</param>
    /// <param name="flag">The flag.</param>
    /// <param name="scenario">The scenario to set.</param>
    /// <returns><see langword="true"/> when the flag has an option.</returns>
    private static bool Negative(string command, string flag, Scenario scenario)
    {
        switch (command, flag)
        {
            case ("open", "--max-depth"): scenario.Open.MaxDepth = -1; return true;
            case ("dump", "--target"): scenario.Dump.Target = -1; return true;
            case ("stats", "--limit"): scenario.Stats.Limit = -1; return true;
            default: return false;
        }
    }
}
