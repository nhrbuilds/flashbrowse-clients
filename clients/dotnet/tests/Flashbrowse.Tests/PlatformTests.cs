using NUnit.Framework;

namespace Flashbrowse.Tests;

/// <summary>Platform names, versions, paths, and the option wrapper.</summary>
[TestFixture]
public sealed class PlatformTests
{
    /// <summary>A runtime description maps onto the pin's operating system name.</summary>
    /// <param name="description">The description.</param>
    /// <param name="expected">The pin's name.</param>
    [TestCase("Linux 6.8.0-45-generic", "linux")]
    [TestCase("Darwin 24.1.0 Darwin Kernel Version", "macos")]
    [TestCase("macOS 15.1", "macos")]
    [TestCase("Microsoft Windows 10.0.22631", "windows")]
    [TestCase("FreeBSD 14.1", "freebsd")]
    public void AnOperatingSystemIsNamed(string description, string expected)
    {
        Assert.That(HostPlatform.NormalizeOs(description, () => false), Is.EqualTo(expected));
    }

    /// <summary>The runtime's own Linux answer wins over a description that does not say Linux.</summary>
    [Test]
    public void TheRuntimeKnowsWhenTheDescriptionDoesNot()
    {
        Assert.That(HostPlatform.NormalizeOs("Unix", () => true), Is.EqualTo("linux"));
    }

    /// <summary>An architecture maps onto the pin's machine name.</summary>
    /// <param name="architecture">The architecture.</param>
    /// <param name="expected">The pin's name.</param>
    [TestCase(System.Runtime.InteropServices.Architecture.X64, "x86_64")]
    [TestCase(System.Runtime.InteropServices.Architecture.Arm64, "aarch64")]
    [TestCase(System.Runtime.InteropServices.Architecture.X86, "x86")]
    [TestCase(System.Runtime.InteropServices.Architecture.Arm, "arm")]
    public void AnArchitectureIsNamed(System.Runtime.InteropServices.Architecture architecture, string expected)
    {
        Assert.That(HostPlatform.NormalizeArch(architecture), Is.EqualTo(expected));
    }

    /// <summary>The executable's name follows the platform's convention.</summary>
    /// <param name="osName">The pin's operating system name.</param>
    /// <param name="expected">The file name.</param>
    [TestCase("linux", "flashbrowse")]
    [TestCase("macos", "flashbrowse")]
    [TestCase("windows", "flashbrowse.exe")]
    public void AnExecutableIsNamed(string osName, string expected)
    {
        Assert.That(HostPlatform.ExecutableName(osName), Is.EqualTo(expected));
    }

    /// <summary>A major.minor version is comparable with another.</summary>
    /// <param name="value">The version text.</param>
    /// <param name="expected">The comparable number.</param>
    [TestCase("2.39", 2039)]
    [TestCase("2.17", 2017)]
    [TestCase("2.4", 2004)]
    public void AVersionIsComparable(string value, int expected)
    {
        Assert.That(HostPlatform.TryParseGlibcVersion(value, out int version), Is.True);
        Assert.That(version, Is.EqualTo(expected));
    }

    /// <summary>Anything that is not a major.minor version cannot be compared.</summary>
    /// <param name="value">The text.</param>
    [TestCase("2")]
    [TestCase("two.39")]
    [TestCase("2.x")]
    [TestCase("")]
    public void ANonVersionIsRefused(string value)
    {
        Assert.That(HostPlatform.TryParseGlibcVersion(value, out _), Is.False);
    }

    /// <summary>The local data root follows the platform's convention.</summary>
    [Test]
    public void TheLocalDataRootFollowsThePlatform()
    {
        Dictionary<string, string> environment = new(StringComparer.Ordinal)
        {
            ["XDG_CACHE_HOME"] = "/xdg",
            ["HOME"] = "/home/n",
            ["LOCALAPPDATA"] = @"C:\local",
        };
        ClientEnvironment client = ClientEnvironment.For(environment);

        Assert.That(Resolver.LocalDataRoot("linux", client), Is.EqualTo("/xdg"));
        Assert.That(Resolver.LocalDataRoot("macos", client), Is.EqualTo("/xdg"));
        Assert.That(Resolver.LocalDataRoot("windows", client), Is.EqualTo(@"C:\local"));
    }

    /// <summary>Without an explicit cache directory, the home directory is used.</summary>
    [Test]
    public void TheHomeDirectoryIsTheFallback()
    {
        ClientEnvironment client = ClientEnvironment.For(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["HOME"] = "/home/n",
        });

        Assert.That(Resolver.LocalDataRoot("linux", client), Is.EqualTo(Path.Combine("/home/n", ".cache")));
    }

    /// <summary>An unset option renders nothing, and a set one renders, even when empty.</summary>
    [Test]
    public void AnOptionTellsUnsetFromEmpty()
    {
        Option<string> unset = default;
        Option<string> empty = string.Empty;
        Option<string> value = "text";
        Option<string> nothing = (string?)null;

        Assert.That(unset.HasValue, Is.False);
        Assert.That(empty.HasValue, Is.True);
        Assert.That(empty.Value, Is.Empty);
        Assert.That(value.Value, Is.EqualTo("text"));
        Assert.That(nothing.HasValue, Is.False, "a null assignment is unset");
    }

    /// <summary>A zero and an empty value are values, not omissions.</summary>
    [Test]
    public void AZeroIsAValue()
    {
        Option<int> zero = 0;
        Option<int> unset = default;

        Assert.That(zero.HasValue, Is.True);
        Assert.That(zero.Value, Is.Zero);
        Assert.That(unset.HasValue, Is.False);
    }

    /// <summary>
    /// glibc is read without any program on <c>PATH</c>, so a distroless host is
    /// not mistaken for one without glibc.
    /// </summary>
    [Test]
    public void GlibcIsFoundWithoutLddOnPath()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Ignore("glibc only exists on Linux");
        }
        string? saved = Environment.GetEnvironmentVariable("PATH");
        string empty = Support.NewDirectory();
        try
        {
            Environment.SetEnvironmentVariable("PATH", empty);
            (string version, bool found) = HostPlatform.DetectGlibc();
            Assert.That(found, Is.True, "a host with glibc reported none when ldd was off PATH");
            Assert.That(HostPlatform.TryParseGlibcVersion(version, out _), Is.True, version);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", saved);
        }
    }

    /// <summary>The libc the process runs against is the first and authoritative answer.</summary>
    [Test]
    public void TheRuntimeGlibcIsReadable()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Ignore("glibc only exists on Linux");
        }
        (string version, bool found) = HostPlatform.DetectGlibc();
        Assert.That(found, Is.True);
        Assert.That(HostPlatform.TryParseGlibcVersion(version, out _), Is.True, version);
    }

    /// <summary>A boolean option keeps false as a value.</summary>
    [Test]
    public void AFalseBooleanIsAValue()
    {
        Option<bool> disabled = false;

        Assert.That(disabled.TryGet(out bool value), Is.True);
        Assert.That(value, Is.False);
    }

    /// <summary>An unset option reports that it holds nothing.</summary>
    [Test]
    public void AnUnsetOptionHoldsNothing()
    {
        Option<string> unset = default;

        Assert.That(unset.TryGet(out string? value), Is.False);
        Assert.That(value, Is.Null);
        Assert.That(unset.ToString(), Is.EqualTo("<unset>"));
        Assert.That(Option<string>.Unset.HasValue, Is.False);
        Assert.That(Options.Set("value").Value, Is.EqualTo("value"));
    }
}
