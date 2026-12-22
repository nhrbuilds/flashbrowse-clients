using System.Globalization;
using System.Xml.Linq;
using NUnit.Framework;

namespace Flashbrowse.Tests;

/// <summary>
/// The one version number this client carries, wherever it is read.
/// </summary>
/// <remarks>
/// The package version, the assembly identity, and the version the MCP client
/// announces in <c>initialize</c> are one number. The assembly identity is
/// stated from <c>$(Version)</c> in <c>Directory.Build.targets</c>, and these
/// cases fail if a release step moves one of the three and not the others.
/// </remarks>
[TestFixture]
public sealed class VersionTests
{
    /// <summary>The package version is the pinned native release's version.</summary>
    [Test]
    public void ThePackageVersionIsThePinnedRelease()
    {
        Assert.That(PackageVersion("Flashbrowse"), Is.EqualTo(Pin.Load().Version));
        Assert.That(PackageVersion("Flashbrowse.Tool"), Is.EqualTo(Pin.Load().Version));
    }

    /// <summary>The assembly identity follows the package version.</summary>
    [Test]
    public void TheAssemblyIdentityFollowsThePackageVersion()
    {
        Version? identity = typeof(FlashbrowseClient).Assembly.GetName().Version;

        Assert.That(identity, Is.Not.Null);
        Assert.That(
            string.Create(CultureInfo.InvariantCulture, $"{identity!.Major}.{identity.Minor}.{identity.Build}"),
            Is.EqualTo(PackageVersion("Flashbrowse")),
            "the assembly identity is not the package version");
    }

    /// <summary>The version the MCP client announces is the package version.</summary>
    [Test]
    public void TheAnnouncedVersionIsThePackageVersion()
    {
        McpClientOptions options = new McpClientOptions().WithDefaults();

        Assert.That(options.ClientVersion, Is.EqualTo(PackageVersion("Flashbrowse")));
        Assert.That(options.ClientVersion!.Split('.'), Has.Length.EqualTo(3), "the announced version carried a revision");
    }

    /// <summary>Reads the <c>Version</c> a project file declares.</summary>
    /// <param name="project">The project's directory name under <c>src</c>.</param>
    /// <returns>The declared version.</returns>
    private static string PackageVersion(string project)
    {
        string path = Path.Combine(
            Support.RepoRoot(), "clients", "dotnet", "src", project, project + ".csproj");
        string declared = XDocument.Load(path)
            .Descendants()
            .First(element => element.Name.LocalName == "Version")
            .Value
            .Trim();
        Assert.That(declared, Is.Not.Empty, $"{project}.csproj declares no Version");
        return declared;
    }
}
