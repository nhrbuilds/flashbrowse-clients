<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Tests;

/**
 * Builds the archives a release publishes, and the pin that describes them.
 *
 * The pin is written from the bytes this builder produces, so a case about a
 * wrong digest is a pin whose digest differs from a real archive rather than a
 * constant compared with itself.
 */
final class ArchiveBuilder
{
    /**
     * A tar.gz archive holding one file.
     *
     * @param array<string, string> $files Archive member name => contents.
     */
    public static function tarGz(array $files, bool $longNames = false): string
    {
        $tar = '';
        foreach ($files as $name => $contents) {
            if ($longNames || strlen($name) > 100) {
                $tar .= self::tarHeader('././@LongLink', strlen($name) + 1, 'L');
                $tar .= self::pad($name . "\0");
            }
            $tar .= self::tarHeader($name, strlen($contents), '0');
            $tar .= self::pad($contents);
        }
        $tar .= str_repeat("\0", 1024);

        return (string) gzencode($tar, 6);
    }

    /**
     * A zip archive holding one file.
     *
     * @param array<string, string> $files Archive member name => contents.
     * @param int $method 0 stores, 8 deflates.
     */
    public static function zip(array $files, int $method = 8, ?string $override = null): string
    {
        $local = '';
        $central = '';
        foreach ($files as $name => $contents) {
            $payload = $method === 8 ? (string) gzdeflate($contents) : $contents;
            $crc = crc32($contents);
            $offset = strlen($local);
            $header = pack('VvvvvvVVVvv', 0x04034b50, 20, 0, $method, 0, 0, $crc, strlen($payload), strlen($contents), strlen($name), 0);
            $local .= $header . $name . $payload;
            $central .= pack(
                'VvvvvvvVVVvvvvvVV',
                0x02014b50,
                20,
                20,
                0,
                $method,
                0,
                0,
                $crc,
                strlen($payload),
                strlen($contents),
                strlen($name),
                0,
                0,
                0,
                0,
                0,
                $offset,
            ) . $name;
        }
        $archive = $local . $central;
        $archive .= pack('VvvvvVVv', 0x06054b50, 0, 0, count($files), count($files), strlen($central), strlen($local), 0);

        return $override ?? $archive;
    }

    /**
     * The pin for one archive, in the shape every client reads.
     *
     * @param array<string, mixed> $overrides Fields to change, such as a wrong
     *                                        sha256 or a min_glibc.
     */
    public static function pin(
        string $archive,
        string $binary,
        string $format = 'tar.gz',
        string $os = 'linux',
        string $arch = 'x86_64',
        ?string $minGlibc = null,
        array $overrides = [],
    ): string {
        $executable = $os === 'windows' ? 'flashbrowse.exe' : 'flashbrowse';
        $asset = array_merge([
            'name' => sprintf('flashbrowse-%s-%s.%s', $os, $arch, $format === 'zip' ? 'zip' : 'tar.gz'),
            'os' => $os,
            'arch' => $arch,
            'format' => $format,
            'executable' => $executable,
            'size' => strlen($archive),
            'sha256' => hash('sha256', $archive),
            'binary_sha256' => hash('sha256', $binary),
            'min_glibc' => $minGlibc,
        ], $overrides);

        return (string) json_encode([
            'schema' => 1,
            'repository' => 'nhrbuilds/flashbrowse',
            'tag' => 'v9.9.9',
            'version' => '9.9.9',
            'commit' => str_repeat('0', 40),
            'release_url' => 'https://example.invalid/releases/tag/v9.9.9',
            'assets' => [$asset],
        ], JSON_PRETTY_PRINT | JSON_UNESCAPED_SLASHES);
    }

    /**
     * A tar header block for one member.
     */
    private static function tarHeader(string $name, int $size, string $type): string
    {
        $header = substr(str_pad($name, 100, "\0"), 0, 100);
        $header .= sprintf("%07o\0", 0644);
        $header .= sprintf("%07o\0", 0);
        $header .= sprintf("%07o\0", 0);
        $header .= sprintf("%011o\0", $size);
        $header .= sprintf("%011o\0", 0);
        $header .= str_repeat(' ', 8);
        $header .= $type;
        $header .= str_repeat("\0", 100);
        $header .= "ustar\0" . '00';
        $header .= str_repeat("\0", 32);
        $header .= str_repeat("\0", 32);
        $header .= str_repeat("\0", 8);
        $header .= str_repeat("\0", 8);
        $header .= str_repeat("\0", 155);
        $header .= str_repeat("\0", 12);
        $header = str_pad($header, 512, "\0");
        $checksum = 0;
        foreach (str_split($header) as $character) {
            $checksum += ord($character);
        }

        return substr_replace($header, sprintf("%06o\0 ", $checksum), 148, 8);
    }

    private static function pad(string $contents): string
    {
        $remainder = strlen($contents) % 512;

        return $contents . ($remainder === 0 ? '' : str_repeat("\0", 512 - $remainder));
    }
}
