using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Flashbrowse;

/// <summary>
/// One platform archive a native release publishes, with the digests that make
/// it safe to run.
/// </summary>
public sealed class Asset
{
    /// <summary>Gets or sets the archive's file name in the release.</summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the pin's name for the operating system: <c>linux</c>, <c>macos</c>, or <c>windows</c>.</summary>
    [JsonPropertyName("os")]
    public string Os { get; set; } = string.Empty;

    /// <summary>Gets or sets the pin's name for the machine: <c>x86_64</c> or <c>aarch64</c>.</summary>
    [JsonPropertyName("arch")]
    public string Arch { get; set; } = string.Empty;

    /// <summary>Gets or sets the archive format, <c>tar.gz</c> or <c>zip</c>.</summary>
    [JsonPropertyName("format")]
    public string Format { get; set; } = string.Empty;

    /// <summary>Gets or sets the file name the archive carries the executable under.</summary>
    [JsonPropertyName("executable")]
    public string Executable { get; set; } = string.Empty;

    /// <summary>Gets or sets the archive's published length in bytes.</summary>
    [JsonPropertyName("size")]
    public long Size { get; set; }

    /// <summary>Gets or sets the archive's published SHA-256 digest.</summary>
    [JsonPropertyName("sha256")]
    public string Sha256 { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the digest of the executable inside the archive, which is
    /// what the client checks every time it runs a managed copy.
    /// </summary>
    [JsonPropertyName("binary_sha256")]
    public string BinarySha256 { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the oldest glibc a Linux executable links against, or
    /// <see langword="null"/> when the platform has no such floor.
    /// </summary>
    [JsonPropertyName("min_glibc")]
    public string? MinGlibc { get; set; }
}

/// <summary>
/// The native release this client drives.
/// </summary>
/// <remarks>
/// The pin is bundled with the package, byte for byte the same file every other
/// client in the repository reads, and <c>pins/native.json</c> at the
/// repository root is its source of truth.
/// </remarks>
public sealed class Pin
{
    /// <summary>Gets or sets the pin file's own schema version.</summary>
    [JsonPropertyName("schema")]
    public int Schema { get; set; }

    /// <summary>Gets or sets the GitHub repository that publishes the release.</summary>
    [JsonPropertyName("repository")]
    public string Repository { get; set; } = string.Empty;

    /// <summary>Gets or sets the release tag, such as <c>v1.13.0</c>.</summary>
    [JsonPropertyName("tag")]
    public string Tag { get; set; } = string.Empty;

    /// <summary>Gets or sets the release's version without the tag's <c>v</c>.</summary>
    [JsonPropertyName("version")]
    public string Version { get; set; } = string.Empty;

    /// <summary>Gets or sets the release commit, when the pin records one.</summary>
    [JsonPropertyName("commit")]
    public string Commit { get; set; } = string.Empty;

    /// <summary>Gets or sets the release's page.</summary>
    [JsonPropertyName("release_url")]
    public string ReleaseUrl { get; set; } = string.Empty;

    /// <summary>Gets or sets the one archive the release publishes per platform.</summary>
    [JsonPropertyName("assets")]
    public IReadOnlyList<Asset> Assets { get; set; } = Array.Empty<Asset>();

    /// <summary>Returns the archive the pin publishes for an os and an arch.</summary>
    /// <param name="osName">The pin's name for the operating system.</param>
    /// <param name="archName">The pin's name for the machine.</param>
    /// <returns>The archive, or <see langword="null"/> when the pin publishes none.</returns>
    public Asset? AssetFor(string osName, string archName)
    {
        foreach (Asset asset in Assets)
        {
            if (string.Equals(asset.Os, osName, StringComparison.Ordinal) &&
                string.Equals(asset.Arch, archName, StringComparison.Ordinal))
            {
                return asset;
            }
        }
        return null;
    }

    /// <summary>
    /// Returns where an archive is downloaded from: <paramref name="baseUrl"/>
    /// when one is given, otherwise the repository's release download.
    /// </summary>
    /// <param name="asset">The archive to fetch.</param>
    /// <param name="baseUrl">A mirror's base URL, or <see langword="null"/>.</param>
    /// <returns>The absolute download URL.</returns>
    public string ArchiveUrl(Asset asset, string? baseUrl)
    {
        if (!string.IsNullOrEmpty(baseUrl))
        {
            return baseUrl!.TrimEnd('/') + "/" + asset.Name;
        }
        return $"https://github.com/{Repository}/releases/download/{Tag}/{asset.Name}";
    }

    /// <summary>Reads the pin this package is built with.</summary>
    /// <returns>The bundled native pin.</returns>
    /// <exception cref="InvalidOperationException">The bundled pin is missing or malformed.</exception>
    public static Pin Load() => Parse(ReadBundledBytes());

    /// <summary>Parses a pin document.</summary>
    /// <param name="json">The pin file's bytes.</param>
    /// <returns>The parsed pin.</returns>
    /// <exception cref="InvalidOperationException">The document is not a usable pin.</exception>
    public static Pin Parse(byte[] json)
    {
        Pin? pin;
        try
        {
            pin = JsonSerializer.Deserialize<Pin>(json);
        }
        catch (JsonException error)
        {
            throw new InvalidOperationException($"the bundled native pin is not valid JSON: {error.Message}", error);
        }
        if (pin is null || pin.Assets.Count == 0)
        {
            throw new InvalidOperationException("the bundled native pin lists no assets");
        }
        if (string.IsNullOrEmpty(pin.Tag) || string.IsNullOrEmpty(pin.Version))
        {
            throw new InvalidOperationException("the bundled native pin has no tag or version");
        }
        return pin;
    }

    /// <summary>Reads the pin file this assembly embeds.</summary>
    /// <returns>The pin file's exact bytes.</returns>
    internal static byte[] ReadBundledBytes()
    {
        Assembly assembly = typeof(Pin).Assembly;
        using Stream? stream = assembly.GetManifestResourceStream("Flashbrowse.Pins.native.json")
            ?? throw new InvalidOperationException(
                "the bundled native pin is missing from this package; it is embedded as Flashbrowse.Pins.native.json");
        using MemoryStream buffer = new();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }
}
