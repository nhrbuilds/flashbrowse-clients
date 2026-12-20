<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Internal;

use Nhrbuilds\Flashbrowse\Asset;
use Nhrbuilds\Flashbrowse\Exception\BinaryException;
use Nhrbuilds\Flashbrowse\Exception\DependencyException;
use Nhrbuilds\Flashbrowse\Exception\VerificationException;
use Nhrbuilds\Flashbrowse\Options\ClientOptions;
use Nhrbuilds\Flashbrowse\Pin;

/**
 * Finds, verifies, and if necessary downloads the native executable.
 *
 * The order mirrors the npm wrapper, with a download in place of the per
 * platform packages:
 *
 *  1. the configured path, or FLASHBROWSE_BIN;
 *  2. a managed copy in the cache, re-hashed against the pin;
 *  3. flashbrowse on PATH, skipping an npm JavaScript shim;
 *  4. the pinned archive for this platform, downloaded, verified on length and
 *     digest while it streams, extracted, its executable re-hashed, installed
 *     atomically, and re-hashed again.
 */
final class Resolver
{
    public const CACHE_ENV = 'FLASHBROWSE_PHP_CACHE';
    public const DOWNLOAD_BASE_ENV = 'FLASHBROWSE_DOWNLOAD_BASE_URL';
    public const BIN_ENV = 'FLASHBROWSE_BIN';

    /** The first bytes of a package-manager wrapper, which must never run. */
    private const JAVASCRIPT_SHIMS = [
        '#!/usr/bin/env node',
        '#!/usr/bin/node',
        '@echo off',
        '@ECHO off',
        '@ECHO OFF',
    ];

    /** @var array<string, string> */
    private readonly array $env;

    public function __construct(
        private readonly ClientOptions $options,
        private readonly Pin $pin,
    ) {
        $this->env = self::mergeEnvironment(getenv(), $options->env);
    }

    /**
     * The environment a child runs in: this process's, then the call's.
     *
     * @param array<string, string> $overlay
     * @return array<string, string>
     */
    public static function mergeEnvironment(array|false $base, array $overlay): array
    {
        $merged = [];
        foreach (is_array($base) ? $base : [] as $name => $value) {
            if (is_string($value)) {
                $merged[(string) $name] = $value;
            }
        }
        foreach ($overlay as $name => $value) {
            $merged[(string) $name] = (string) $value;
        }

        return $merged;
    }

    /**
     * The environment of every command: the client's, overlaid by the call's.
     *
     * @param array<string, string> $overlay
     * @return array<string, string>
     */
    public function childEnvironment(array $overlay = []): array
    {
        return $overlay === [] ? $this->env : self::mergeEnvironment($this->env, $overlay);
    }

    public function pin(): Pin
    {
        return $this->pin;
    }

    public function os(): string
    {
        return Platform::os();
    }

    public function arch(): string
    {
        return Platform::arch();
    }

    /**
     * The executable a command would run, installing the pinned archive when
     * nothing is installed.
     */
    public function resolve(): string
    {
        $configured = $this->configuredPath();
        if ($configured !== null) {
            if (str_contains($configured, DIRECTORY_SEPARATOR) || str_starts_with($configured, '/')) {
                return self::absolute($configured, $this->workDir());
            }

            return $configured;
        }
        $cached = $this->cachedBinary();
        if ($cached !== null) {
            return $cached;
        }
        $found = $this->findOnPath();
        if ($found !== null) {
            return $found;
        }

        return $this->install();
    }

    /**
     * Downloads, verifies, and installs the pinned release for this host, then
     * returns the installed executable.
     */
    public function install(): string
    {
        $os = $this->os();
        $arch = $this->arch();
        $asset = $this->pin->assetFor($os, $arch);
        if ($asset === null) {
            throw new BinaryException(sprintf(
                'the pinned release %s publishes no archive for %s/%s. Set the binary path or FLASHBROWSE_BIN to a flashbrowse executable.',
                $this->pin->tag,
                $os,
                $arch,
            ), binaryPath: Platform::executableName($os));
        }
        $this->checkGlibc($asset);
        $archive = $this->download($asset);
        $executable = (new Archive($asset->name, $asset->format, $asset->executable))->extract($archive);
        $digest = hash('sha256', $executable);
        if ($digest !== $asset->binarySha256) {
            throw new VerificationException(
                sprintf('the executable inside %s hashes to %s, the pin says %s', $asset->name, $digest, $asset->binarySha256),
                binaryPath: $asset->executable,
            );
        }

        return $this->installBytes($asset, $executable);
    }

    /**
     * Where managed binaries live: the configured directory, then
     * FLASHBROWSE_PHP_CACHE, then the user's cache directory.
     */
    public function cacheRoot(): string
    {
        if ($this->options->cacheDir !== null && $this->options->cacheDir !== '') {
            return $this->options->cacheDir;
        }
        $explicit = $this->env[self::CACHE_ENV] ?? '';
        if ($explicit !== '') {
            return $explicit;
        }
        if ($this->os() === 'windows') {
            $base = $this->env['LOCALAPPDATA'] ?? '';

            return self::join($base === '' ? self::homeDir() . DIRECTORY_SEPARATOR . 'AppData' . DIRECTORY_SEPARATOR . 'Local' : $base, 'flashbrowse-php');
        }
        $base = $this->env['XDG_CACHE_HOME'] ?? '';

        return self::join($base === '' ? self::homeDir() . DIRECTORY_SEPARATOR . '.cache' : $base, 'flashbrowse-php');
    }

    /**
     * The directory holding the pinned executable for one asset.
     */
    public function installRoot(Asset $asset): string
    {
        return self::join($this->cacheRoot(), $this->pin->tag . DIRECTORY_SEPARATOR . $asset->os . '-' . $asset->arch);
    }

    /**
     * The configured executable, if the caller named one.
     */
    public function configuredPath(): ?string
    {
        if ($this->options->binaryPath !== null && $this->options->binaryPath !== '') {
            return $this->options->binaryPath;
        }
        $fromEnvironment = $this->env[self::BIN_ENV] ?? '';

        return $fromEnvironment === '' ? null : $fromEnvironment;
    }

    /**
     * The verified managed copy, or null when it is missing or does not match
     * the pin. A copy that does not match is removed, never run.
     */
    private function cachedBinary(): ?string
    {
        $asset = $this->pin->assetFor($this->os(), $this->arch());
        if ($asset === null) {
            return null;
        }
        if (!$this->hostCanRun($asset)) {
            return null;
        }
        $candidate = self::join($this->installRoot($asset), $asset->executable);
        if (!is_file($candidate)) {
            return null;
        }
        $digest = @hash_file('sha256', $candidate);
        if ($digest === $asset->binarySha256) {
            $this->makeExecutable($candidate);

            return $candidate;
        }
        if (!@unlink($candidate) && is_file($candidate)) {
            throw new DependencyException(sprintf(
                'the cached flashbrowse executable %s does not match the pin and could not be replaced',
                $candidate,
            ));
        }

        return null;
    }

    /**
     * Looks for the real executable on PATH, and refuses a JavaScript shim
     * rather than spawning one.
     */
    private function findOnPath(): ?string
    {
        $sawShim = false;
        $path = $this->env['PATH'] ?? '';
        foreach (explode(PATH_SEPARATOR, $path) as $directory) {
            if ($directory === '') {
                continue;
            }
            foreach (Platform::pathNames($this->os()) as $name) {
                $candidate = self::join($directory, $name);
                if (!is_file($candidate) || is_dir($candidate)) {
                    continue;
                }
                if ($this->os() !== 'windows' && !is_executable($candidate)) {
                    continue;
                }
                if ($this->isJavaScriptShim($candidate)) {
                    $sawShim = true;
                    continue;
                }
                $absolute = realpath($candidate);

                return $absolute === false ? $candidate : $absolute;
            }
        }
        if ($sawShim) {
            throw new BinaryException(
                'the flashbrowse command on PATH is an npm JavaScript shim. Install the platform package, or set the binary path or FLASHBROWSE_BIN to the native executable',
                binaryPath: 'flashbrowse',
            );
        }

        return null;
    }

    private function isJavaScriptShim(string $candidate): bool
    {
        $handle = @fopen($candidate, 'rb');
        if ($handle === false) {
            return false;
        }
        $prefix = (string) fread($handle, 256);
        fclose($handle);
        foreach (self::JAVASCRIPT_SHIMS as $shim) {
            if (str_starts_with($prefix, $shim)) {
                return true;
            }
        }

        return false;
    }

    /**
     * Whether this host's C library is new enough for the pinned archive.
     */
    private function hostCanRun(Asset $asset): bool
    {
        if ($this->os() !== 'linux') {
            return true;
        }
        $detected = Platform::glibc();
        if ($detected === null) {
            return false;
        }
        if ($asset->minGlibc === null) {
            return true;
        }
        $required = Platform::versionValue($asset->minGlibc);
        $actual = Platform::versionValue($detected);

        return $required === null || $actual === null || $actual >= $required;
    }

    /**
     * Refuses a Linux archive this host's glibc is too old for, naming both
     * versions.
     */
    private function checkGlibc(Asset $asset): void
    {
        $minGlibc = $asset->minGlibc;
        if ($minGlibc === null || $this->os() !== 'linux') {
            return;
        }
        $detected = Platform::glibc();
        if ($detected === null) {
            throw new BinaryException(
                sprintf(
                    'the %s archive links against glibc %s, and this host reports none. Set the binary path or FLASHBROWSE_BIN to a compatible executable.',
                    $asset->name,
                    $minGlibc,
                ),
                binaryPath: $asset->executable,
            );
        }
        $required = Platform::versionValue($minGlibc);
        $actual = Platform::versionValue($detected);
        if ($required !== null && $actual !== null && $actual < $required) {
            throw new BinaryException(
                sprintf(
                    'the bundled flashbrowse binary requires glibc %s or newer; this host has %s (detected). Set the binary path or FLASHBROWSE_BIN to a compatible executable.',
                    $minGlibc,
                    $detected,
                ),
                binaryPath: $asset->executable,
                stderr: sprintf('The bundled Linux binary requires glibc %s or newer.', $minGlibc),
            );
        }
    }

    /**
     * Downloads an archive, checking its length and digest while it streams.
     */
    private function download(Asset $asset): string
    {
        $base = $this->options->downloadBaseUrl ?? '';
        if ($base === '') {
            $base = $this->env[self::DOWNLOAD_BASE_ENV] ?? '';
        }
        $url = $this->pin->archiveUrl($asset, $base === '' ? null : $base);
        $downloader = new Downloader($this->options->downloadTimeoutSeconds ?? 120.0);
        $buffer = '';
        $digest = hash_init('sha256');
        $received = 0;
        try {
            $downloader->fetch($url, function (string $chunk) use ($asset, &$buffer, &$received, $digest): void {
                $received += strlen($chunk);
                if ($received > $asset->size) {
                    throw new VerificationException(
                        sprintf('%s sent more than the pinned %d bytes', $asset->name, $asset->size),
                        binaryPath: $asset->executable,
                    );
                }
                hash_update($digest, $chunk);
                $buffer .= $chunk;
            });
        } catch (VerificationException $failure) {
            // The sink's own verification failure is the answer: wrapping it in
            // a download failure would lose the type a caller checks.
            throw $failure;
        } catch (BinaryException $failure) {
            if (str_contains($failure->getMessage(), 'could not download')) {
                throw $failure;
            }
            throw new BinaryException(sprintf('could not download %s from %s: %s', $asset->name, $url, $failure->getMessage()), binaryPath: $asset->executable, previous: $failure);
        }
        if ($received !== $asset->size) {
            throw new VerificationException(
                sprintf('%s arrived with %d bytes, the pin says %d', $asset->name, $received, $asset->size),
                binaryPath: $asset->executable,
            );
        }
        $actual = hash_final($digest);
        if ($actual !== $asset->sha256) {
            throw new VerificationException(
                sprintf('%s hashes to %s, the pin says %s', $asset->name, $actual, $asset->sha256),
                binaryPath: $asset->executable,
            );
        }

        return $buffer;
    }

    /**
     * Writes a verified executable into the cache atomically and returns its
     * path.
     */
    private function installBytes(Asset $asset, string $contents): string
    {
        $directory = $this->installRoot($asset);
        if (!is_dir($directory) && !@mkdir($directory, 0755, true) && !is_dir($directory)) {
            throw new DependencyException(sprintf('could not create the flashbrowse cache directory %s', $directory));
        }
        $destination = self::join($directory, $asset->executable);
        $temporary = @tempnam($directory, '.flashbrowse-');
        if ($temporary === false) {
            throw new DependencyException(sprintf('could not write the flashbrowse cache directory %s', $directory));
        }
        try {
            $written = @file_put_contents($temporary, $contents);
            if ($written !== strlen($contents)) {
                throw new DependencyException(sprintf('could not write the flashbrowse executable %s', $temporary));
            }
            @chmod($temporary, 0755);
            if (!@rename($temporary, $destination)) {
                throw new DependencyException(sprintf('could not install the flashbrowse executable %s', $destination));
            }
        } catch (DependencyException $failure) {
            if (is_file($temporary)) {
                @unlink($temporary);
            }

            throw $failure;
        }
        $digest = @hash_file('sha256', $destination);
        if ($digest !== $asset->binarySha256) {
            @unlink($destination);

            throw new VerificationException(
                sprintf('the installed executable %s hashes to %s, the pin says %s', $destination, (string) $digest, $asset->binarySha256),
                binaryPath: $destination,
            );
        }

        return $destination;
    }

    private function makeExecutable(string $candidate): void
    {
        if ($this->os() === 'windows') {
            return;
        }
        if (!is_executable($candidate)) {
            @chmod($candidate, 0755);
        }
    }

    private function workDir(): string
    {
        if ($this->options->cwd !== null && $this->options->cwd !== '') {
            return $this->options->cwd;
        }
        $directory = getcwd();

        return $directory === false ? '.' : $directory;
    }

    private static function homeDir(): string
    {
        $home = getenv('HOME');
        if (is_string($home) && $home !== '') {
            return $home;
        }
        $profile = getenv('USERPROFILE');
        if (is_string($profile) && $profile !== '') {
            return $profile;
        }

        return '.';
    }

    public static function join(string $directory, string $path): string
    {
        return rtrim($directory, DIRECTORY_SEPARATOR) . DIRECTORY_SEPARATOR . ltrim($path, DIRECTORY_SEPARATOR);
    }

    public static function absolute(string $path, string $base): string
    {
        $isAbsolute = str_starts_with($path, '/')
            || str_starts_with($path, '\\')
            || preg_match('/^[A-Za-z]:/', $path) === 1;
        $joined = $isAbsolute ? $path : self::join($base, $path);
        $normalized = realpath($joined);

        return $normalized === false ? $joined : $normalized;
    }
}
