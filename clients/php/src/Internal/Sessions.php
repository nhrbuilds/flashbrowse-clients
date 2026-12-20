<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Internal;

use Nhrbuilds\Flashbrowse\Exception\SessionException;

/**
 * The persistent session records the native CLI writes, and the lock this
 * client takes around the moment one is created or removed.
 *
 * PHP has no background thread, so a held lock is restamped by the command it
 * belongs to, through the tick callback Runner calls twice a second, instead of
 * by a ticker. Two consequences are documented in the README: a lock cannot
 * outlive the request that took it, and a request that is killed outright
 * leaves a lock that the next one steals once it is stale.
 */
final class Sessions
{
    /** The newest record shape this client reads. */
    public const SUPPORTED_SCHEMA = 4;

    /** How long a lock may go un-restamped before it is treated as abandoned. */
    public const LOCK_STALE_SECONDS = 30.0;

    /** How long the DevTools request that closes an attached tab may take. */
    public const ATTACHED_CLOSE_TIMEOUT_SECONDS = 5.0;

    /**
     * The directory the CLI keeps its state in.
     *
     * @param array<string, string> $env
     */
    public static function root(array $env): string
    {
        if (Platform::os() === 'windows') {
            $base = $env['LOCALAPPDATA'] ?? '';
            if ($base !== '') {
                return Resolver::join($base, 'flashbrowse');
            }
            $home = $env['USERPROFILE'] ?? ($env['HOME'] ?? '.');

            return Resolver::join($home, 'AppData' . DIRECTORY_SEPARATOR . 'Local' . DIRECTORY_SEPARATOR . 'flashbrowse');
        }
        $xdg = $env['XDG_CACHE_HOME'] ?? '';
        if ($xdg !== '') {
            return Resolver::join($xdg, 'flashbrowse');
        }
        $home = $env['HOME'] ?? '.';

        return Resolver::join($home, '.cache' . DIRECTORY_SEPARATOR . 'flashbrowse');
    }

    /**
     * The record path of a session id, or null when the id is not one the CLI
     * would manage and therefore not one this client manages either.
     *
     * @param array<string, string> $env
     */
    public static function path(string $sessionId, array $env, ?string $cwd = null): ?string
    {
        if (!self::isValidId($sessionId)) {
            return null;
        }
        $root = self::root($env);
        if (!self::isAbsolute($root)) {
            $base = $cwd ?? (getcwd() === false ? '.' : (string) getcwd());
            $root = Resolver::join($base, $root);
        }

        return Resolver::join($root, 'sessions' . DIRECTORY_SEPARATOR . $sessionId . '.json');
    }

    /**
     * Whether the CLI would manage an id: one to 64 ASCII letters, digits,
     * underscores, or hyphens.
     */
    public static function isValidId(string $sessionId): bool
    {
        if ($sessionId === '' || strlen($sessionId) > 64) {
            return false;
        }

        return preg_match('/^[A-Za-z0-9_-]{1,64}$/', $sessionId) === 1;
    }

    /**
     * Reads a session record, or null when there is none.
     *
     * A record that exists but cannot be read is an error, never an absent
     * session: silently starting a second browser over a record that names a
     * live one is the failure that rule prevents.
     *
     * @return array<string, mixed>|null
     * @throws SessionException
     */
    public static function readRecord(string $path): ?array
    {
        if (!file_exists($path)) {
            return null;
        }
        $contents = @file_get_contents($path);
        if ($contents === false) {
            throw new SessionException(sprintf('could not read the persistent session file %s', $path));
        }
        try {
            $decoded = json_decode($contents, true, 32, JSON_THROW_ON_ERROR);
        } catch (\JsonException) {
            throw new SessionException(sprintf('could not read the persistent session file %s. Remove it to continue.', $path));
        }
        if (!is_array($decoded)) {
            throw new SessionException(sprintf('could not read the persistent session file %s. Remove it to continue.', $path));
        }

        return $decoded;
    }

    /**
     * Whether a record names a session that is still running.
     *
     * @param array<string, mixed>|null $record
     */
    public static function recordIsLive(?array $record): bool
    {
        $pid = (int) ($record['pid'] ?? 0);
        if ($pid <= 0) {
            return false;
        }
        if (!self::processAlive($pid)) {
            return false;
        }
        $engine = (string) ($record['engine'] ?? 'chrome');
        $command = self::commandOf($pid);
        if ($command === null) {
            // No portable process-name probe: a live pid is the best evidence
            // available, and the native CLI answers the same way.
            return Platform::os() === 'windows';
        }

        return self::commandMatchesEngine($command, $engine);
    }

    public static function commandMatchesEngine(string $command, string $engine): bool
    {
        $lowered = strtolower($command);
        if ($engine === 'firefox') {
            return str_contains($lowered, 'firefox');
        }

        return str_contains($lowered, 'chrome') || str_contains($lowered, 'chromium');
    }

    /**
     * Whether a pid exists and could be signalled.
     */
    public static function processAlive(int $pid): bool
    {
        if ($pid <= 0) {
            return false;
        }
        if (function_exists('posix_kill')) {
            if (@posix_kill($pid, 0)) {
                return true;
            }
            // EPERM means the process exists and belongs to someone else.
            return posix_get_last_error() === 1;
        }
        if (PHP_OS_FAMILY === 'Windows') {
            $output = Exec::output(['tasklist', '/FI', 'PID eq ' . $pid, '/NH'], 3.0);

            return $output !== null && str_contains($output, (string) $pid);
        }
        if (is_dir('/proc')) {
            return is_dir('/proc/' . $pid);
        }

        return false;
    }

    /**
     * The command line of a process, or null when this platform cannot report
     * one.
     */
    public static function commandOf(int $pid): ?string
    {
        if (Platform::os() === 'windows') {
            return null;
        }
        if (Platform::os() === 'linux') {
            $contents = @file_get_contents('/proc/' . $pid . '/cmdline');

            return $contents === false ? null : str_replace("\0", ' ', $contents);
        }
        $output = Exec::output(['ps', '-p', (string) $pid, '-o', 'comm='], 1.5);

        return $output === null ? null : trim($output);
    }

    /**
     * Takes the open lock for one session record, stealing one whose owner is
     * gone.
     *
     * @throws SessionException
     */
    public static function acquireLock(string $sessionPath): SessionLock
    {
        $lockPath = $sessionPath . '.open.lock';
        $directory = dirname($lockPath);
        if (!is_dir($directory) && !@mkdir($directory, 0700, true) && !is_dir($directory)) {
            throw new SessionException('could not create the session lock directory');
        }
        for ($attempt = 0; $attempt < 8; $attempt++) {
            $token = bin2hex(random_bytes(16));
            $handle = @fopen($lockPath, 'x');
            if ($handle !== false) {
                $payload = json_encode([
                    'pid' => getmypid(),
                    'token' => $token,
                    'startTime' => self::processStartTime((int) getmypid()),
                ]);
                fwrite($handle, (string) $payload);
                fclose($handle);

                return new SessionLock($lockPath, $token);
            }
            $existing = self::readLock($lockPath);
            if ($existing !== null) {
                if (self::lockHeld($lockPath, $existing)) {
                    throw new SessionException('a persistent session with this ID is opening in another process');
                }
            } elseif (self::lockFresh($lockPath)) {
                throw new SessionException('a persistent session with this ID is opening in another process');
            }
            $stale = $lockPath . '.stale-' . bin2hex(random_bytes(8));
            if (!@rename($lockPath, $stale)) {
                if (!file_exists($lockPath)) {
                    continue;
                }

                throw new SessionException(sprintf('could not steal the stale session lock %s', $lockPath));
            }
            @unlink($stale);
        }

        throw new SessionException('a persistent session with this ID is opening in another process');
    }

    /**
     * Closes the tab an attached session points at, over Chrome's loopback
     * DevTools HTTP endpoint.
     *
     * The native `close` removes the record of an attached session but cannot
     * end the tab it points at, so the client does it while the endpoint still
     * answers.
     *
     * @throws SessionException
     */
    public static function closeAttachedTarget(string $sessionPath, ?float $timeoutSeconds = null): ?string
    {
        $record = self::readRecord($sessionPath);
        if ($record === null) {
            return null;
        }
        if ((int) ($record['schema'] ?? 1) > self::SUPPORTED_SCHEMA) {
            return null;
        }
        if ((int) ($record['pid'] ?? 0) !== 0) {
            return null;
        }
        $engine = (string) ($record['engine'] ?? 'chrome');
        if ($engine !== '' && $engine !== 'chrome' && $engine !== 'chromium') {
            return null;
        }
        $wsUrl = (string) ($record['browser_ws_url'] ?? '');
        $targetId = (string) ($record['target_id'] ?? '');
        if ($wsUrl === '' || $targetId === '') {
            throw new SessionException('the persistent session is attached to a browser, but its target details are missing');
        }
        $base = self::devtoolsHttpBase($wsUrl);
        if ($base === null) {
            return null;
        }
        $timeout = $timeoutSeconds ?? self::ATTACHED_CLOSE_TIMEOUT_SECONDS;
        $context = stream_context_create([
            'http' => [
                'method' => 'GET',
                'timeout' => $timeout,
                'ignore_errors' => true,
                'header' => "user-agent: flashbrowse-php\r\n",
            ],
        ]);
        $body = @file_get_contents($base . '/json/close/' . rawurlencode($targetId), false, $context);
        if ($body === false) {
            throw new SessionException('could not connect to the attached browser to close its tab');
        }
        $status = 0;
        foreach ($http_response_header ?? [] as $line) {
            if (preg_match('#^HTTP/\d(?:\.\d)?\s+(\d{3})#', $line, $matches) === 1) {
                $status = (int) $matches[1];
            }
        }
        if ($status === 404 || str_contains(strtolower($body), 'no target with given id')) {
            return $body;
        }
        if ($status !== 200) {
            throw new SessionException(sprintf('could not close attached browser tab: HTTP %d', $status));
        }

        return $body;
    }

    /**
     * The loopback HTTP endpoint that serves the same browser as a websocket
     * URL, or null when the URL does not name one.
     */
    public static function devtoolsHttpBase(string $wsUrl): ?string
    {
        $parts = parse_url($wsUrl);
        if (!is_array($parts) || ($parts['scheme'] ?? '') !== 'ws') {
            return null;
        }
        // parse_url keeps the brackets of an IPv6 literal, so the authority is
        // read without them and written back with them.
        $host = trim((string) ($parts['host'] ?? ''), '[]');
        if (!in_array($host, ['127.0.0.1', 'localhost', '::1'], true)) {
            return null;
        }
        $port = (int) ($parts['port'] ?? 80);
        $formatted = str_contains($host, ':') ? '[' . $host . ']' : $host;

        return sprintf('http://%s:%d', $formatted, $port);
    }

    /**
     * The start time of a process as /proc reports it, which tells a live
     * process from a recycled pid.
     */
    public static function processStartTime(int $pid): string
    {
        if (Platform::os() !== 'linux' || $pid <= 0) {
            return '';
        }
        $contents = @file_get_contents('/proc/' . $pid . '/stat');
        if ($contents === false) {
            return '';
        }
        $end = strrpos($contents, ')');
        if ($end === false) {
            return '';
        }
        $fields = preg_split('/\s+/', trim(substr($contents, $end + 1))) ?: [];
        $field = $fields[19] ?? '';

        return ctype_digit($field) ? $field : '';
    }

    private static function isAbsolute(string $path): bool
    {
        return str_starts_with($path, '/')
            || str_starts_with($path, '\\')
            || preg_match('/^[A-Za-z]:/', $path) === 1;
    }

    /**
     * @return array<string, mixed>|null
     */
    private static function readLock(string $lockPath): ?array
    {
        if (!is_file($lockPath)) {
            return null;
        }
        $contents = @file_get_contents($lockPath);
        if ($contents === false) {
            return null;
        }
        $decoded = json_decode($contents, true);
        if (!is_array($decoded) || (int) ($decoded['pid'] ?? 0) <= 0) {
            // A new lock file is visible before its owner finishes writing it.
            return null;
        }

        return $decoded;
    }

    private static function lockFresh(string $lockPath): bool
    {
        $modified = @filemtime($lockPath);
        if ($modified === false) {
            return false;
        }

        return (microtime(true) - $modified) < self::LOCK_STALE_SECONDS;
    }

    /**
     * @param array<string, mixed> $record
     */
    private static function lockHeld(string $lockPath, array $record): bool
    {
        $pid = (int) ($record['pid'] ?? 0);
        if ($pid <= 0 || !self::processAlive($pid)) {
            return false;
        }
        $recorded = (string) ($record['startTime'] ?? '');
        $actual = self::processStartTime($pid);
        if ($recorded !== '' && $actual !== '') {
            return $recorded === $actual;
        }

        return self::lockFresh($lockPath);
    }
}
