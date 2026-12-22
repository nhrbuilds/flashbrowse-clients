using NUnit.Framework;

namespace Flashbrowse.Tests;

/// <summary>
/// Proves that every C# sample the READMEs print is the compiled code in
/// <c>samples/Documented</c>.
/// </summary>
/// <remarks>
/// The client's README is the NuGet package page, so its first sample is what
/// every reader copies. Both samples once began with a <c>using</c> statement
/// the client did not support, and neither was ever compiled: the project this
/// fixture reads is built with the solution, and this fixture fails when a
/// README block and a method there stop matching.
/// </remarks>
[TestFixture]
public sealed class DocumentedSampleTests
{
    /// <summary>The samples project builds what the READMEs print.</summary>
    [Test]
    public void EveryReadmeSampleIsCompiled()
    {
        string root = Support.RepoRoot();
        List<string> compiled = SampleLines(File.ReadAllText(
            Path.Combine(root, "clients", "dotnet", "samples", "Documented", "Samples.cs")));
        List<string> compiledBody = compiled.Where(line => !IsDirective(line)).ToList();
        int blocks = 0;
        foreach (string readme in new[]
                 {
                     Path.Combine(root, "README.md"),
                     Path.Combine(root, "clients", "dotnet", "README.md"),
                 })
        {
            foreach (List<string> block in CsharpBlocks(File.ReadAllText(readme)))
            {
                blocks++;
                List<string> lines = SampleLines(string.Join("\n", block));
                // A sample's `using` lines are directives, which live once at
                // the top of the file rather than inside a method.
                foreach (string directive in lines.Where(IsDirective))
                {
                    Assert.That(
                        compiled,
                        Does.Contain(directive),
                        $"{Path.GetFileName(readme)} prints {directive}, which the samples project does not import");
                }
                List<string> body = lines.Where(line => !IsDirective(line)).ToList();
                Assert.That(
                    body,
                    Is.Not.Empty,
                    $"the sample in {Path.GetFileName(readme)} is only directives");
                Assert.That(
                    Contains(compiledBody, body),
                    Is.True,
                    $"{Path.GetFileName(readme)} prints a C# sample that no project compiles:{Environment.NewLine}" +
                    string.Join(Environment.NewLine, body));
            }
        }

        Assert.That(blocks, Is.EqualTo(3), "a README lost a C# sample, so this check sees less of the docs");
    }

    /// <summary>Returns the lines of every <c>csharp</c> fence in a Markdown file.</summary>
    /// <param name="markdown">The file's text.</param>
    /// <returns>One entry per block, each with its lines.</returns>
    internal static List<List<string>> CsharpBlocks(string markdown)
    {
        List<List<string>> blocks = new();
        List<string>? current = null;
        foreach (string raw in markdown.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            if (line.StartsWith("```", StringComparison.Ordinal))
            {
                if (current is not null)
                {
                    blocks.Add(current);
                    current = null;
                }
                else if (line.Trim() == "```csharp")
                {
                    current = new List<string>();
                }
                continue;
            }
            current?.Add(line);
        }
        return blocks;
    }

    /// <summary>Reports whether a line is a <c>using</c> directive.</summary>
    /// <param name="line">The line, trimmed.</param>
    /// <returns><see langword="true"/> for a directive.</returns>
    internal static bool IsDirective(string line) => line.StartsWith("using ", StringComparison.Ordinal);

    /// <summary>Trims a sample's lines and drops the blank ones, so indentation does not matter.</summary>
    /// <param name="text">The source.</param>
    /// <returns>The comparable lines.</returns>
    internal static List<string> SampleLines(string text) => text
        .Split('\n')
        .Select(line => line.Trim())
        .Where(line => line.Length > 0)
        .ToList();

    /// <summary>Reports whether some lines appear consecutively, in order, inside others.</summary>
    /// <param name="haystack">The source's lines.</param>
    /// <param name="needle">The sample's lines.</param>
    /// <returns><see langword="true"/> when they match.</returns>
    internal static bool Contains(List<string> haystack, List<string> needle)
    {
        for (int start = 0; start + needle.Count <= haystack.Count; start++)
        {
            bool matched = true;
            for (int offset = 0; offset < needle.Count; offset++)
            {
                if (!string.Equals(haystack[start + offset], needle[offset], StringComparison.Ordinal))
                {
                    matched = false;
                    break;
                }
            }
            if (matched)
            {
                return true;
            }
        }
        return false;
    }
}
