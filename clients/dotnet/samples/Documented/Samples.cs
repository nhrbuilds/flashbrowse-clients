using Flashbrowse;

namespace Documented;

/// <summary>
/// Every C# sample the READMEs print, one method per block.
/// </summary>
/// <remarks>
/// <para>
/// The samples are compiled rather than trusted: this project builds with the
/// solution, so a sample that stops compiling fails the build, and
/// <c>DocumentedSampleTests</c> fails when a README block and its method here
/// drift apart.
/// </para>
/// <para>
/// Nothing here runs. The blocks are the reader's own starting point, so they
/// name no state of this file.
/// </para>
/// </remarks>
internal static class Samples
{
    /// <summary>The quick start in the repository README, under <c>### .NET</c>.</summary>
    /// <returns>A task that completes when the sample is over.</returns>
    internal static async Task QuickStart()
    {
        FlashbrowseClient client = new();
        Console.WriteLine(await client.OpenAsync("example.com"));
    }

    /// <summary>The first sample in the .NET client's README: the CLI and the MCP client.</summary>
    /// <returns>A task that completes when the sample is over.</returns>
    internal static async Task ClientAndMcp()
    {
        FlashbrowseClient client = new();
        string tree = await client.OpenAsync("example.com");
        Console.WriteLine(tree);

        await using FlashbrowseMcpClient mcp = await client.StartMcpClientAsync();
        Console.WriteLine($"negotiated {mcp.ProtocolVersion} with {mcp.ServerName} {mcp.ServerVersion}");
        foreach (var tool in await mcp.ListToolsAsync())
        {
            Console.WriteLine(tool.Name);
        }
    }

    /// <summary>The optional-value sample in the .NET client's README.</summary>
    /// <returns>The options the sample builds.</returns>
    internal static OpenOptions OptionalValues()
    {
        string? maybeNull = null;
        OpenOptions options = new()
        {
            Section = "intro",          // --section intro
            Out = "",                   // --out=          (a value that would read as nothing)
            MaxDepth = 3,               // --max-depth 3
            Target = default,           // nothing at all
            Page = 40,                  // --page 40, the cursor a paged report returned
            SessionId = maybeNull,      // unset when null, set when not
        };
        return options;
    }
}
