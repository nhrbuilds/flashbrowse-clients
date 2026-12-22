using NUnit.Framework;

namespace Flashbrowse.Tests;

/// <summary>
/// Every flag in <c>spec/cli-flags.json</c>, reached through a typed option.
/// </summary>
/// <remarks>
/// One case per command and flag, generated from the spec rather than typed
/// here: the case sets that flag's option and requires the argument list to
/// carry the flag exactly once with the value the option holds, then renders the
/// same command with nothing set and requires the flag to be absent. A renderer
/// that forgets a flag, renders it twice, or renders it when the option is unset
/// fails on the command it belongs to.
/// </remarks>
[TestFixture]
public sealed class FlagMatrixTests
{
    /// <summary>Returns one case per command and flag of the spec.</summary>
    /// <returns>The cases.</returns>
    internal static IEnumerable<TestCaseData> Cases()
    {
        foreach (string[] pair in FlagMatrix.EveryFlag)
        {
            yield return new TestCaseData(pair[0], pair[1]).SetName($"Flag {pair[1]} of {pair[0]}");
        }
    }

    /// <summary>
    /// The matrix has to enumerate cases, and say so loudly when it cannot.
    /// </summary>
    /// <remarks>
    /// A checkout that cannot read <c>spec/cli-flags.json</c> used to produce a
    /// green run of zero cases, so a suite run outside the repository reported
    /// far fewer tests and nothing failed.
    /// </remarks>
    [Test]
    public void TheMatrixEnumeratesEveryCommand()
    {
        List<string[]> pairs = FlagMatrix.EveryFlag.ToList();

        Assert.That(pairs, Is.Not.Empty, "spec/cli-flags.json gave the flag matrix no cases at all");
        Assert.That(
            pairs.Select(pair => pair[0]).Distinct(StringComparer.Ordinal),
            Is.EquivalentTo(FlagMatrix.CommandNames),
            "a command lost every one of its flag cases");
        Assert.That(pairs, Has.Count.GreaterThanOrEqualTo(194), "the flag matrix shrank below its documented cases");
    }

    /// <summary>A flag the spec lists renders exactly once when its option is set, and never when it is unset.</summary>
    /// <param name="command">The command.</param>
    /// <param name="flag">The flag.</param>
    [TestCaseSource(nameof(Cases))]
    public void AFlagRendersWhenItsOptionIsSetAndNeverWhenUnset(string command, string flag)
    {
        Scenario scenario = new();
        Assert.That(
            FlagMatrix.Apply(command, flag, scenario),
            Is.True,
            $"{command} has no typed option that renders {flag}");

        List<string> argv = TypedSurface.ArgvFor(command, scenario);
        List<string> tokens = argv.Select(argument => argument.Split('=')[0]).ToList();
        Assert.That(
            tokens.Count(token => string.Equals(token, flag, StringComparison.Ordinal)),
            Is.EqualTo(1),
            $"{command}: {flag} was not rendered exactly once: {string.Join(' ', argv)}");

        string? expected = FlagMatrix.TokenFor(command, flag);
        if (!string.IsNullOrEmpty(expected))
        {
            Assert.That(
                argv,
                Has.Some.EqualTo(expected).Or.Some.EqualTo(flag + "=" + expected),
                $"{command}: {flag} was rendered without its value {expected}");
        }

        List<string> unset = TypedSurface.ArgvFor(command, new Scenario());
        Assert.That(
            unset.Select(argument => argument.Split('=')[0]),
            Has.None.EqualTo(flag),
            $"{command}: {flag} was rendered although its option is unset");
    }

    /// <summary>The matrix covers every flag the spec lists, so a new flag cannot slip past it.</summary>
    [Test]
    public void EverySpecFlagHasACase()
    {
        List<string> uncovered = new();
        foreach (string command in FlagMatrix.CommandNames)
        {
            foreach (string flag in FlagMatrix.CaseFlags(command))
            {
                if (FlagMatrix.TokenFor(command, flag) is null)
                {
                    uncovered.Add($"{command} {flag}");
                }
            }
        }
        Assert.That(uncovered, Is.Empty, "flags with no typed option");
    }

    /// <summary>The matrix has one case for every flag of every command.</summary>
    [Test]
    public void TheMatrixCoversEveryCommandAndFlag()
    {
        int expected = FlagMatrix.CommandNames.Sum(command => FlagMatrix.CaseFlags(command).Count());
        Assert.That(FlagMatrix.EveryFlag.Count(), Is.EqualTo(expected));
        Assert.That(expected, Is.GreaterThan(100));
    }
}
