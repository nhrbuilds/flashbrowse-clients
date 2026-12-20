using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Flashbrowse;

/// <summary>
/// This process's operating system and machine, in the pin's vocabulary, plus
/// the glibc it can resolve.
/// </summary>
internal sealed class HostPlatform
{
    private readonly Func<(string Version, bool Found)> _glibc;

    /// <summary>Initializes a new instance of the <see cref="HostPlatform"/> class.</summary>
    /// <param name="osName">The pin's name for the operating system.</param>
    /// <param name="archName">The pin's name for the machine.</param>
    /// <param name="glibc">Reports the host glibc, or that the host has none.</param>
    internal HostPlatform(string osName, string archName, Func<(string Version, bool Found)> glibc)
    {
        OsName = osName;
        ArchName = archName;
        _glibc = glibc;
    }

    /// <summary>Gets this process's platform.</summary>
    internal static HostPlatform Current { get; } = new(
        NormalizeOs(RuntimeInformation.OSDescription, () => OperatingSystem.IsLinux()),
        NormalizeArch(RuntimeInformation.ProcessArchitecture),
        DetectGlibc);

    /// <summary>Gets the pin's name for the operating system: <c>linux</c>, <c>macos</c>, or <c>windows</c>.</summary>
    internal string OsName { get; }

    /// <summary>Gets the pin's name for the machine: <c>x86_64</c> or <c>aarch64</c>.</summary>
    internal string ArchName { get; }

    /// <summary>Gets the glibc this host resolves, as <c>2.39</c>, or that it has none.</summary>
    internal (string Version, bool Found) Glibc => _glibc();

    /// <summary>Returns the file name the pinned archive uses for its executable.</summary>
    /// <param name="osName">The pin's name for the operating system.</param>
    /// <returns><c>flashbrowse.exe</c> for Windows, <c>flashbrowse</c> elsewhere.</returns>
    internal static string ExecutableName(string osName) =>
        string.Equals(osName, "windows", StringComparison.Ordinal) ? "flashbrowse.exe" : "flashbrowse";

    /// <summary>Maps a runtime description onto the pin's operating system name.</summary>
    /// <param name="description">A description such as <c>Linux 6.8.0</c> or <c>Darwin 24.1</c>.</param>
    /// <param name="isLinux">Tells whether the runtime reports Linux, which the description cannot always show.</param>
    /// <returns>The pin's name for that operating system.</returns>
    internal static string NormalizeOs(string description, Func<bool> isLinux)
    {
        string lowered = description.ToLowerInvariant();
        if (isLinux() || lowered.StartsWith("linux", StringComparison.Ordinal))
        {
            return "linux";
        }
        if (lowered.StartsWith("darwin", StringComparison.Ordinal) ||
            lowered.StartsWith("macos", StringComparison.Ordinal) ||
            lowered.StartsWith("mac", StringComparison.Ordinal))
        {
            return "macos";
        }
        if (lowered.StartsWith("win", StringComparison.Ordinal) ||
            lowered.Contains("windows", StringComparison.Ordinal))
        {
            return "windows";
        }
        return lowered.Split(' ')[0];
    }

    /// <summary>Maps a runtime architecture onto the pin's machine name.</summary>
    /// <param name="architecture">The architecture the runtime reports.</param>
    /// <returns>The pin's name for that machine.</returns>
    internal static string NormalizeArch(Architecture architecture) => architecture switch
    {
        Architecture.X64 => "x86_64",
        Architecture.Arm64 => "aarch64",
        Architecture.X86 => "x86",
        Architecture.Arm => "arm",
        _ => architecture.ToString().ToLowerInvariant(),
    };

    /// <summary>Reads a dotted version such as <c>2.39</c> as a comparable number.</summary>
    /// <param name="value">The version text.</param>
    /// <param name="version">The comparable version.</param>
    /// <returns><see langword="true"/> when the text is a major.minor version.</returns>
    internal static bool TryParseGlibcVersion(string value, out int version)
    {
        version = 0;
        string[] parts = value.Split('.');
        if (parts.Length < 2)
        {
            return false;
        }
        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int major) ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int minor))
        {
            return false;
        }
        version = (major * 1000) + minor;
        return true;
    }

    /// <summary>
    /// Reports the glibc this host provides, or that it has none.
    /// </summary>
    /// <remarks>
    /// It asks <c>ldd --version</c>, which answers for the C library the host
    /// actually resolves for a dynamically linked program: the question a
    /// pinned Linux archive raises. A musl host answers with its own name and
    /// no glibc version, and is reported as having none.
    /// </remarks>
    /// <returns>The glibc version, or that the host has none.</returns>
    private static (string Version, bool Found) DetectGlibc()
    {
        if (!OperatingSystem.IsLinux())
        {
            return (string.Empty, false);
        }
        try
        {
            using Process process = new()
            {
                StartInfo = new ProcessStartInfo("ldd")
                {
                    ArgumentList = { "--version" },
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                },
            };
            if (!process.Start())
            {
                return (string.Empty, false);
            }
            string output = process.StandardOutput.ReadToEnd();
            if (!process.WaitForExit(2000))
            {
                process.Kill(entireProcessTree: true);
                return (string.Empty, false);
            }
            string firstLine = output.Split('\n')[0];
            string[] fields = firstLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length == 0)
            {
                return (string.Empty, false);
            }
            string candidate = fields[^1].Trim();
            return TryParseGlibcVersion(candidate, out _) ? (candidate, true) : (string.Empty, false);
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return (string.Empty, false);
        }
    }
}
