<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse;

use Nhrbuilds\Flashbrowse\Exception\FlashbrowseException;
use Nhrbuilds\Flashbrowse\Exception\McpException;
use Nhrbuilds\Flashbrowse\Exception\McpTimeoutException;
use Nhrbuilds\Flashbrowse\Exception\SessionException;
use Nhrbuilds\Flashbrowse\Internal\ChildProcess;
use Nhrbuilds\Flashbrowse\Internal\Commands;
use Nhrbuilds\Flashbrowse\Internal\Resolver;
use Nhrbuilds\Flashbrowse\Internal\Runner;
use Nhrbuilds\Flashbrowse\Internal\Sessions;
use Nhrbuilds\Flashbrowse\Mcp\McpClient;
use Nhrbuilds\Flashbrowse\Options\ActOptions;
use Nhrbuilds\Flashbrowse\Options\BenchOptions;
use Nhrbuilds\Flashbrowse\Options\ClientOptions;
use Nhrbuilds\Flashbrowse\Options\CloseOptions;
use Nhrbuilds\Flashbrowse\Options\DoctorOptions;
use Nhrbuilds\Flashbrowse\Options\DumpOptions;
use Nhrbuilds\Flashbrowse\Options\McpClientOptions;
use Nhrbuilds\Flashbrowse\Options\McpOptions;
use Nhrbuilds\Flashbrowse\Options\OpenOptions;
use Nhrbuilds\Flashbrowse\Options\RunOptions;
use Nhrbuilds\Flashbrowse\Options\SetupOptions;
use Nhrbuilds\Flashbrowse\Options\SpawnOptions;
use Nhrbuilds\Flashbrowse\Options\StatsOptions;
use Nhrbuilds\Flashbrowse\Options\UpdateOptions;

/**
 * One flashbrowse command line: where its executable comes from, the
 * environment every command runs in, and the global flags every command
 * receives.
 *
 * Every method that runs a command returns standard output exactly as the
 * native binary wrote it, and raises a typed failure instead of returning a
 * non-zero result.
 */
final class Flashbrowse
{
    /** The most standard output a command may write before it is stopped. */
    public const DEFAULT_MAX_OUTPUT_BYTES = Runner::DEFAULT_MAX_OUTPUT_BYTES;

    /** Why this client only checks for a native update. */
    public const UPDATE_HINT = 'this client installs and verifies the native binary itself, '
        . 'so `update` only checks the release channel: call update(), which runs "update --check", '
        . 'and raise the package version to move to a newer native release';

    /**
     * Which session ids this process is opening or has open, so two clients in
     * one program cannot claim the same id at once.
     *
     * @var array<string, string>
     */
    private static array $reservations = [];

    private readonly ClientOptions $options;

    private readonly Pin $pin;

    private readonly Resolver $resolver;

    private readonly Runner $runner;

    /**
     * Build a client, loading the bundled pin unless the options carry one.
     *
     * @param ClientOptions|null $options Global flags, process settings, and an optional pin.
     */
    public function __construct(?ClientOptions $options = null)
    {
        $this->options = $options ?? new ClientOptions();
        $this->pin = $this->options->pin ?? Pin::bundled();
        $this->resolver = new Resolver($this->options, $this->pin);
        $this->runner = new Runner($this->resolver, $this->options, $this->options->globals());
    }

    /**
     * The options this client was built with.
     */
    public function options(): ClientOptions
    {
        return $this->options;
    }

    /**
     * The native release this client drives.
     */
    public function pin(): Pin
    {
        return $this->pin;
    }

    /**
     * The pinned native version, without the tag's "v".
     */
    public function nativeVersion(): string
    {
        return $this->pin->version;
    }

    /**
     * The executable a command would run, installing the pinned archive when
     * nothing is installed.
     */
    public function resolveBinary(): string
    {
        return $this->resolver->resolve();
    }

    /**
     * Downloads, verifies, and installs the pinned native release for this
     * platform, and returns the installed executable.
     */
    public function ensureBinary(): string
    {
        return $this->resolver->install();
    }

    /**
     * The directory managed binaries live in.
     */
    public function cacheDir(): string
    {
        return $this->resolver->cacheRoot();
    }

    /**
     * The full argv a command would run: the global flags first, then the
     * command word and its own arguments. Nothing is spawned, which is what
     * makes the composition rule inspectable.
     *
     * @param list<string> $args
     * @return list<string>
     */
    public function argvFor(array $args): array
    {
        return $this->runner->argv($args);
    }

    /**
     * Runs one CLI command and returns its standard output exactly as the
     * binary wrote it, without trimming or parsing.
     *
     * @param list<string> $args
     */
    public function run(array $args, ?RunOptions $options = null): string
    {
        return $this->runner->run($args, $options);
    }

    /**
     * Starts one CLI command and returns it with piped standard streams.
     *
     * The child is killed when this object is released only if the caller asks
     * for it: call signal, kill, or close on the returned process.
     */
    public function spawn(array $args, ?SpawnOptions $options = null): ChildProcess
    {
        return $this->runner->spawn($args, $options);
    }

    /**
     * Opens a URL and returns the rendered accessibility tree.
     *
     * A session id is tracked here as well as in the CLI: opening an id that is
     * already open in this process fails rather than fighting over the browser.
     */
    public function open(string $url, ?OpenOptions $options = null): string
    {
        $settings = $options ?? new OpenOptions();
        $args = Commands::open($url, $settings);
        $sessionId = $settings->sessionId;
        if ($sessionId === null || $sessionId === '') {
            return $this->runner->run($args, $settings->run);
        }
        $path = $this->sessionPath($sessionId, $settings->run);
        if ($path === null) {
            return $this->runner->run($args, $settings->run);
        }
        $existing = self::$reservations[$path] ?? null;
        if ($existing === 'opening') {
            throw new SessionException(sprintf('session "%s" is already opening in this process', $sessionId));
        }
        self::$reservations[$path] = 'opening';
        try {
            $lock = Sessions::acquireLock($path);
        } catch (SessionException $failure) {
            self::restoreReservation($path, $existing);

            throw $failure;
        }
        try {
            $record = Sessions::readRecord($path);
            if (Sessions::recordIsLive($record)) {
                self::restoreReservation($path, $existing);
                throw new SessionException($existing === 'open'
                    ? sprintf('session "%s" is already open in this process', $sessionId)
                    : sprintf('session "%s" already exists. Close it before opening it again', $sessionId));
            }
            $output = $this->runner->run($args, $settings->run, $lock->touch(...));
            self::$reservations[$path] = 'open';

            return $output;
        } catch (SessionException $failure) {
            // A refusal, or a record this client cannot read, is not an open
            // that failed: the session it names must be left exactly as it is.
            throw $failure;
        } catch (FlashbrowseException $failure) {
            // Close the attached tab first, while the endpoint still answers,
            // then remove the record. Both are best effort: the error being
            // reported is the one that failed the open.
            try {
                Sessions::closeAttachedTarget($path, 1.0);
            } catch (SessionException) {
                // Reported through the open failure, not instead of it.
            }
            try {
                $this->runner->run(Commands::close($sessionId), new RunOptions(timeoutSeconds: 1.0, maxOutputBytes: 4096));
            } catch (FlashbrowseException) {
                // Same: the open failure is the answer.
            }
            self::afterSessionGone($path, $existing);

            throw $failure;
        } finally {
            $lock->release();
        }
    }

    /**
     * Performs one action in a persistent session and returns the refreshed
     * tree.
     */
    public function act(int $actionId, ActOptions $options): string
    {
        $args = Commands::act($actionId, $options);

        return $this->runner->run($args, $options->run);
    }

    /**
     * Extracts one of the representations the CLI publishes for a URL.
     */
    public function dump(string $url, ?DumpOptions $options = null): string
    {
        $settings = $options ?? new DumpOptions();

        return $this->runner->run(Commands::dump($url, $settings), $settings->run);
    }

    /**
     * Runs the token and latency benchmark against the given URLs.
     *
     * @param list<string> $urls
     */
    public function bench(array $urls = [], ?BenchOptions $options = null): string
    {
        $settings = $options ?? new BenchOptions();

        return $this->runner->run(Commands::bench($urls, $settings), $settings->run);
    }

    /**
     * Downloads a managed Chrome for Testing.
     */
    public function setup(?SetupOptions $options = null): string
    {
        $settings = $options ?? new SetupOptions();

        return $this->runner->run(Commands::setup($settings), $settings->run);
    }

    /**
     * Diagnoses the environment.
     */
    public function doctor(?DoctorOptions $options = null): string
    {
        $settings = $options ?? new DoctorOptions();

        return $this->runner->run(Commands::doctor($settings), $settings->run);
    }

    /**
     * Reads the aggregated metrics.
     */
    public function stats(?StatsOptions $options = null): string
    {
        $settings = $options ?? new StatsOptions();

        return $this->runner->run(Commands::stats($settings), $settings->run);
    }

    /**
     * Checks the native release channel without replacing this client's binary.
     *
     * A client that installed the binary owns it, so a self replace would hand
     * the package a copy nothing verified. Only the check is forwarded.
     */
    public function update(?UpdateOptions $options = null): string
    {
        $settings = $options ?? new UpdateOptions();

        return $this->runner->run(Commands::updateCheck(), $settings->run);
    }

    /**
     * Stops a persistent session: it closes the tab an attached session points
     * at, then asks the CLI to close the session and remove its record.
     */
    public function close(CloseOptions|string $options): string
    {
        $settings = is_string($options) ? new CloseOptions($options) : $options;
        $sessionId = $settings->sessionId;
        $args = Commands::close($sessionId);
        $path = $this->sessionPath($sessionId, $settings->run);
        if ($path === null) {
            return $this->runner->run($args, $settings->run);
        }
        if ((self::$reservations[$path] ?? null) === 'opening') {
            throw new SessionException(sprintf('session "%s" is opening or closing in this process', $sessionId));
        }
        $existing = self::$reservations[$path] ?? null;
        self::$reservations[$path] = 'opening';
        try {
            $lock = Sessions::acquireLock($path);
        } catch (SessionException $failure) {
            self::restoreReservation($path, $existing);

            throw $failure;
        }
        $targetFailure = null;
        try {
            try {
                Sessions::closeAttachedTarget($path);
            } catch (SessionException $failure) {
                $targetFailure = $failure;
            }
            $output = $this->runner->run($args, $settings->run, $lock->touch(...));
        } finally {
            self::afterSessionGone($path, $existing);
            $lock->release();
        }
        if ($targetFailure !== null) {
            throw $targetFailure;
        }

        return $output;
    }

    /**
     * Starts the MCP server with piped standard streams, for a caller that
     * wants to speak the protocol itself.
     */
    public function startMcp(?McpOptions $options = null): ChildProcess
    {
        $settings = $options ?? new McpOptions();

        return $this->runner->spawn(Commands::mcp($settings), new SpawnOptions(run: $settings->run));
    }

    /**
     * Starts the MCP server and completes the initialize handshake.
     *
     * The revision requested is 2025-06-18, the one the pinned server
     * negotiates. A server that refuses it is asked again with the next
     * revision in the chain, so a later server that dropped an old revision
     * still works; a timeout or a framing failure is reported as itself rather
     * than retried.
     */
    public function startMcpClient(?McpOptions $options = null, ?McpClientOptions $clientOptions = null): McpClient
    {
        $settings = $options ?? new McpOptions();
        $clientSettings = $clientOptions ?? new McpClientOptions();
        $args = Commands::mcp($settings);
        $versions = $clientSettings->protocolVersions ?? McpClient::PROTOCOL_VERSIONS;
        $failure = null;
        foreach ($versions as $version) {
            $process = $this->runner->spawn($args, new SpawnOptions(run: $settings->run));
            try {
                return McpClient::handshake($process, $clientSettings, $version, $args);
            } catch (McpTimeoutException $timeout) {
                $process->dispose();

                throw $timeout;
            } catch (McpException $exception) {
                $process->dispose();
                $failure = $exception;
                if ($exception->errorCode === null) {
                    // Only a server that answered the handshake with a
                    // JSON-RPC error is worth asking again with another
                    // revision.
                    throw $exception;
                }
            }
        }

        throw $failure ?? new McpException('the MCP server refused every protocol revision this client offers');
    }

    /**
     * The record path of a session id, or null when the id is not one the CLI
     * would manage and therefore not one this client manages either.
     */
    private function sessionPath(string $sessionId, RunOptions $run): ?string
    {
        $env = $this->resolver->childEnvironment($run->env);
        $cwd = $run->cwd ?? $this->options->cwd;

        return Sessions::path($sessionId, $env, $cwd);
    }

    private static function restoreReservation(string $path, ?string $previous): void
    {
        if ($previous === null) {
            unset(self::$reservations[$path]);

            return;
        }
        self::$reservations[$path] = $previous;
    }

    /**
     * Records what the process knows about a session id after a command that
     * may have created or removed its record.
     */
    private static function afterSessionGone(string $path, ?string $previous): void
    {
        if (file_exists($path)) {
            self::$reservations[$path] = 'open';

            return;
        }
        unset(self::$reservations[$path]);
    }
}
