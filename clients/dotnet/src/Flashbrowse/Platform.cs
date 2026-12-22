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
    /// <para>
    /// The C library this process already runs against answers first, through
    /// its own <c>gnu_get_libc_version</c> export: that needs no program on
    /// <c>PATH</c>, which a distroless or minimal image does not provide.
    /// </para>
    /// <para>
    /// The two fallbacks cover a host whose libc cannot be asked directly:
    /// <c>ldd --version</c>, then <c>getconf GNU_LIBC_VERSION</c>. A musl host
    /// answers neither with a glibc version, and is reported as having none,
    /// which is what a pinned Linux archive needs to know.
    /// </para>
    /// </remarks>
    /// <returns>The glibc version, or that the host has none.</returns>
    internal static (string Version, bool Found) DetectGlibc()
    {
        if (!OperatingSystem.IsLinux())
        {
            return (string.Empty, false);
        }
        (string version, bool found) = DetectGlibcFromLibc();
        if (found)
        {
            return (version, true);
        }
        (string, bool) reported = DetectGlibcFromTool("ldd", "--version");
        if (reported.Item2)
        {
            return reported;
        }
        return DetectGlibcFromTool("getconf", "GNU_LIBC_VERSION");
    }

    /// <summary>Asks the C library this process runs against for its glibc version.</summary>
    /// <returns>The version, or that this libc does not answer.</returns>
    private static (string Version, bool Found) DetectGlibcFromLibc()
    {
        if (!NativeLibrary.TryLoad("libc.so.6", out IntPtr handle))
        {
            return (string.Empty, false);
        }
        try
        {
            if (!NativeLibrary.TryGetExport(handle, "gnu_get_libc_version", out IntPtr export) || export == IntPtr.Zero)
            {
                return (string.Empty, false);
            }
            IntPtr text = Marshal.GetDelegateForFunctionPointer<GlibcVersionProbe>(export)();
            string? reported = Marshal.PtrToStringUTF8(text);
            if (reported is null || !TryParseGlibcVersion(reported.Trim(), out _))
            {
                return (string.Empty, false);
            }
            return (reported.Trim(), true);
        }
        catch (Exception error) when (
            error is EntryPointNotFoundException or MarshalDirectiveException or AccessViolationException)
        {
            return (string.Empty, false);
        }
        finally
        {
            NativeLibrary.Free(handle);
        }
    }

    /// <summary>Runs one program that reports the host's C library, and reads a version from it.</summary>
    /// <param name="program">The program to run.</param>
    /// <param name="argument">Its one argument.</param>
    /// <returns>The version, or that the program is missing or reports none.</returns>
    private static (string Version, bool Found) DetectGlibcFromTool(string program, string argument)
    {
        try
        {
            using Process process = new()
            {
                StartInfo = new ProcessStartInfo(program)
                {
                    ArgumentList = { argument },
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                },
            };
            if (!process.Start())
            {
                return (string.Empty, false);
            }
            // Both streams are drained as they arrive, so a program that writes
            // more than a pipe holds cannot block the exit this waits for.
            Task<string> output = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(2000))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (Exception error) when (
                    error is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // It is going away either way.
                }
                return (string.Empty, false);
            }
            string firstLine = output.GetAwaiter().GetResult().Split('\n')[0];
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

    /// <summary><c>const char *gnu_get_libc_version(void)</c>.</summary>
    /// <returns>The C library's version, as a NUL-terminated string.</returns>
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr GlibcVersionProbe();
}
