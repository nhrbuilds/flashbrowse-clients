<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse;

use Nhrbuilds\Flashbrowse\Exception\DependencyException;

/**
 * One platform archive a native release publishes, with the digests that make
 * it safe to run.
 */
final class Asset
{
    /**
     * @param string $name Published archive name.
     * @param string $os Operating system this asset serves.
     * @param string $arch Architecture this asset serves.
     * @param string $format Archive format: tar.gz or zip.
     * @param string $executable Executable name inside the archive.
     * @param int $size Archive length in bytes.
     * @param string $sha256 Archive digest.
     * @param string $binarySha256 Digest of the executable inside it.
     * @param string|null $minGlibc Oldest glibc this asset runs on, when the release states one.
     */
    public function __construct(
        public readonly string $name,
        public readonly string $os,
        public readonly string $arch,
        public readonly string $format,
        public readonly string $executable,
        public readonly int $size,
        public readonly string $sha256,
        public readonly string $binarySha256,
        public readonly ?string $minGlibc,
    ) {
    }
}

/**
 * The native release this client drives.
 *
 * It is bundled with the package, byte for byte the same file every other
 * client in the repository reads; `pins/native.json` at the repository root is
 * its source of truth.
 */
final class Pin
{
    /**
     * @param list<Asset> $assets
     */
    public function __construct(
        public readonly int $schema,
        public readonly string $repository,
        public readonly string $tag,
        public readonly string $version,
        public readonly string $commit,
        public readonly string $releaseUrl,
        public readonly array $assets,
    ) {
    }

    /**
     * The bundled pin, which is the release this package is built against.
     */
    public static function bundled(): self
    {
        return self::fromFile(__DIR__ . '/Resources/native.json');
    }

    /**
     * Read a pin from a file.
     *
     * @param string $path Path to a pin document.
     * @throws \RuntimeException When the file cannot be read or is not a pin.
     */
    public static function fromFile(string $path): self
    {
        $contents = @file_get_contents($path);
        if ($contents === false) {
            throw new DependencyException(sprintf('the bundled native pin %s could not be read', $path));
        }

        return self::fromJson($contents);
    }

    /**
     * Read a pin from a JSON document.
     *
     * @param string $json The document.
     * @throws \RuntimeException When the document is not a pin.
     */
    public static function fromJson(string $json): self
    {
        try {
            $decoded = json_decode($json, true, 32, JSON_THROW_ON_ERROR);
        } catch (\JsonException $exception) {
            throw new DependencyException('the bundled native pin is not valid JSON: ' . $exception->getMessage(), previous: $exception);
        }
        if (!is_array($decoded)) {
            throw new DependencyException('the bundled native pin is not a JSON object');
        }
        $assets = [];
        foreach ((array) ($decoded['assets'] ?? []) as $entry) {
            if (!is_array($entry)) {
                throw new DependencyException('the bundled native pin carries an asset that is not an object');
            }
            $assets[] = new Asset(
                name: (string) ($entry['name'] ?? ''),
                os: (string) ($entry['os'] ?? ''),
                arch: (string) ($entry['arch'] ?? ''),
                format: (string) ($entry['format'] ?? 'tar.gz'),
                executable: (string) ($entry['executable'] ?? 'flashbrowse'),
                size: (int) ($entry['size'] ?? 0),
                sha256: (string) ($entry['sha256'] ?? ''),
                binarySha256: (string) ($entry['binary_sha256'] ?? ''),
                minGlibc: isset($entry['min_glibc']) ? (string) $entry['min_glibc'] : null,
            );
        }
        if ($assets === []) {
            throw new DependencyException('the bundled native pin lists no assets');
        }
        $tag = (string) ($decoded['tag'] ?? '');
        $version = (string) ($decoded['version'] ?? '');
        if ($tag === '' || $version === '') {
            throw new DependencyException('the bundled native pin has no tag or version');
        }

        return new self(
            schema: (int) ($decoded['schema'] ?? 1),
            repository: (string) ($decoded['repository'] ?? 'nhrbuilds/flashbrowse'),
            tag: $tag,
            version: $version,
            commit: (string) ($decoded['commit'] ?? ''),
            releaseUrl: (string) ($decoded['release_url'] ?? ''),
            assets: $assets,
        );
    }

    /**
     * The archive the pin publishes for an os and an arch, or null when it
     * publishes none.
     */
    public function assetFor(string $os, string $arch): ?Asset
    {
        foreach ($this->assets as $asset) {
            if ($asset->os === $os && $asset->arch === $arch) {
                return $asset;
            }
        }

        return null;
    }

    /**
     * Where an archive is downloaded from: the given base when one is set,
     * otherwise the repository's release download for the pinned tag.
     */
    public function archiveUrl(Asset $asset, ?string $baseUrl = null): string
    {
        if ($baseUrl !== null && $baseUrl !== '') {
            return rtrim($baseUrl, '/') . '/' . $asset->name;
        }

        return sprintf('https://github.com/%s/releases/download/%s/%s', $this->repository, $this->tag, $asset->name);
    }
}
