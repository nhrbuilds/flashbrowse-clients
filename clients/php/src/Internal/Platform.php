<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Internal;

/**
 * This host, in the pin's vocabulary.
 *
 * The values are read once into strings so a test can override them through
 * FLASHBROWSE_PHP_PLATFORM (os/arch) and exercise the macOS and Windows paths
 * on a Linux box. Nothing else in the package reads PHP_OS_FAMILY directly.
 */
final class Platform
{
    /** @var array{os: string, arch: string} */
    private static array $host = ['os' => '', 'arch' => ''];

    /**
     * The operating system, as the pin names it: linux, macos, or windows.
     */
    public static function os(): string
    {
        self::detect();

        return self::$host['os'];
    }

    /**
     * The machine, as the pin names it: x86_64 or aarch64.
     */
    public static function arch(): string
    {
        self::detect();

        return self::$host['arch'];
    }

    /**
     * Puts a platform in place, for a test that cannot run on it.
     */
    public static function override(?string $os, ?string $arch): void
    {
        if ($arch !== null) {
            self::$host['arch'] = self::normalizeArch($arch);
        }
        if ($os !== null) {
            self::$host['os'] = self::normalizeOs($os);
        }
    }

    /**
     * Forgets any override, so detection runs again.
     */
    public static function reset(): void
    {
        self::$host = ['os' => '', 'arch' => ''];
    }

    /**
     * What the pinned archive calls its executable.
     */
    public static function executableName(string $os): string
    {
        return $os === 'windows' ? 'flashbrowse.exe' : 'flashbrowse';
    }

    /**
     * The environment variable a JavaScript wrapper would use, refused on PATH.
     *
     * @return list<string>
     */
    public static function pathNames(string $os): array
    {
        return $os === 'windows'
            ? ['flashbrowse.exe', 'flashbrowse.bat', 'flashbrowse']
            : ['flashbrowse'];
    }

    /**
     * The host glibc, as "2.39", or null when the host has none.
     *
     * `ldd --version` answers for the C library the host actually resolves for
     * a dynamically linked program, which is the question a pinned Linux
     * archive raises. A musl host answers with its own name and no glibc
     * version, and is reported as having none.
     */
    public static function glibc(): ?string
    {
        if (self::os() !== 'linux') {
            return null;
        }
        // A service can run with a PATH that holds neither ldd nor a shell,
        // so the absolute paths are tried too, and the C library itself is the
        // last resort.
        foreach ([['ldd', '--version'], ['/usr/bin/ldd', '--version'], ['/bin/ldd', '--version']] as $argv) {
            $detected = self::glibcFromLdd($argv);
            if ($detected !== null) {
                return $detected;
            }
        }

        return self::glibcFromLibrary();
    }

    /**
     * The version `ldd --version` reports, or null when it cannot run.
     *
     * @param list<string> $argv
     */
    private static function glibcFromLdd(array $argv): ?string
    {
        $output = Exec::output($argv, 2.0);
        if ($output === null || $output === '') {
            return null;
        }
        $firstLine = strtok($output, "\n");
        if ($firstLine === false) {
            return null;
        }
        $fields = preg_split('/\s+/', trim($firstLine)) ?: [];
        if ($fields === []) {
            return null;
        }
        $candidate = (string) end($fields);

        return self::looksLikeVersion($candidate) ? $candidate : null;
    }

    /**
     * The version the C library reports about itself, read from the library
     * file, for a host whose PATH reaches no `ldd`.
     */
    private static function glibcFromLibrary(): ?string
    {
        $candidates = array_merge(
            glob('/lib/x86_64-linux-gnu/libc.so.6') ?: [],
            glob('/lib/aarch64-linux-gnu/libc.so.6') ?: [],
            glob('/lib64/libc.so.6') ?: [],
            glob('/lib/libc.so.6') ?: [],
        );
        foreach ($candidates as $path) {
            $contents = @file_get_contents($path, false, null, 0, 1048576);
            if (!is_string($contents) || $contents === '') {
                continue;
            }
            if (preg_match('/release version (\d+\.\d+)/', $contents, $matches) === 1) {
                return $matches[1];
            }
        }

        return null;
    }

    /**
     * Compares two dotted versions as (major * 1000 + minor).
     *
     * @return int|null Null when a value is not a dotted numeric version.
     */
    public static function versionValue(string $version): ?int
    {
        if (!self::looksLikeVersion($version)) {
            return null;
        }
        $parts = explode('.', $version);
        $minor = $parts[1] ?? '0';

        return ((int) $parts[0]) * 1000 + (int) $minor;
    }

    private static function looksLikeVersion(string $token): bool
    {
        $digits = 0;
        $dots = 0;
        foreach (str_split($token) as $character) {
            if ($character >= '0' && $character <= '9') {
                $digits++;
            } elseif ($character === '.') {
                $dots++;
            } else {
                return false;
            }
        }

        return $digits > 0 && $dots > 0;
    }

    private static function detect(): void
    {
        if (self::$host['os'] !== '' && self::$host['arch'] !== '') {
            return;
        }
        if (self::$host['os'] === '') {
            $override = getenv('FLASHBROWSE_PHP_PLATFORM');
            $declared = $override !== false && str_contains($override, '/')
                ? explode('/', $override, 2)
                : [PHP_OS_FAMILY, php_uname('m') ?: 'unknown'];
            self::$host['os'] = self::normalizeOs((string) $declared[0]);
            self::$host['arch'] = self::normalizeArch((string) ($declared[1] ?? 'unknown'));
        }
    }

    private static function normalizeOs(string $name): string
    {
        $lower = strtolower($name);
        if (str_starts_with($lower, 'linux')) {
            return 'linux';
        }
        if (str_starts_with($lower, 'darwin') || str_starts_with($lower, 'mac')) {
            return 'macos';
        }
        if (str_starts_with($lower, 'win') || str_starts_with($lower, 'cygwin') || str_starts_with($lower, 'msys')) {
            return 'windows';
        }

        return $lower;
    }

    private static function normalizeArch(string $name): string
    {
        return match (strtolower($name)) {
            'amd64', 'x86_64', 'x64' => 'x86_64',
            'arm64', 'aarch64' => 'aarch64',
            default => strtolower($name),
        };
    }
}
