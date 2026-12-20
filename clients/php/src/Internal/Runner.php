<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Internal;

use Nhrbuilds\Flashbrowse\Exception\FlashbrowseException;
use Nhrbuilds\Flashbrowse\Exception\OutputLimitException;
use Nhrbuilds\Flashbrowse\Exception\TimeoutException;
use Nhrbuilds\Flashbrowse\Options\ClientOptions;
use Nhrbuilds\Flashbrowse\Options\GlobalOptions;
use Nhrbuilds\Flashbrowse\Options\RunOptions;
use Nhrbuilds\Flashbrowse\Options\SpawnOptions;

/**
 * Runs one command and reports what happened, without ever truncating what the
 * command wrote.
 *
 * Three of PHP's own behaviours are handled here explicitly, because each of
 * them silently corrupts a wrapper that ignores it:
 *
 * - `proc_open` returns false for a missing or non executable file, so a child
 *   that never started is a failure of this class and not an exit code;
 * - a child that exits leaves data in its pipes, so the pipes are read until
 *   EOF after the exit rather than closed with it;
 * - `proc_get_status` reports the exit code once the child is gone, so it is
 *   captured in the loop and never after `proc_close`.
 */
final class Runner
{
    public const DEFAULT_MAX_OUTPUT_BYTES = 64 << 20;

    /** How long a child has to exit after SIGTERM before SIGKILL. */
    private const KILL_GRACE_SECONDS = 0.25;

    /** How long the readers wait for EOF once the child is gone. */
    private const DRAIN_SECONDS = 5.0;

    private const POLL_MICROSECONDS = 10000;

    private const CHUNK = 65536;

    public function __construct(
        private readonly Resolver $resolver,
        private readonly ClientOptions $options,
        private readonly GlobalOptions $globals,
    ) {
    }

    /**
     * The global flags, which go before the command word.
     *
     * @return list<string>
     */
    public function globalArgs(): array
    {
        return Commands::global($this->globals);
    }

    /**
     * The full argv of one command: the global flags first, then the command
     * and its own arguments. Nothing is run.
     *
     * @param list<string> $args
     * @return list<string>
     */
    public function argv(array $args): array
    {
        return array_merge($this->globalArgs(), $args);
    }

    /**
     * Runs one CLI command and returns its standard output exactly as the
     * binary wrote it: no trim, no split, no parsing.
     *
     * @param list<string> $args The command and its arguments, without the global flags.
     * @param (callable():void)|null $tick Called about twice a second while the command runs,
     *                                     so a caller can keep a session lock fresh.
     * @throws FlashbrowseException When the executable cannot start.
     * @throws TimeoutException When the timeout elapsed.
     * @throws OutputLimitException When standard output passed the limit.
     */
    public function run(array $args, ?RunOptions $run = null, ?callable $tick = null): string
    {
        $run ??= new RunOptions();
        $argv = $this->argv($args);
        $limit = $run->maxOutputBytes ?? self::DEFAULT_MAX_OUTPUT_BYTES;
        $executable = $this->runnable($this->resolver->resolve(), $argv);
        $cwd = $run->cwd ?? $this->options->cwd;
        $env = $this->resolver->childEnvironment($run->env);

        $descriptors = [
            0 => ['pipe', 'r'],
            1 => ['pipe', 'w'],
            2 => ['pipe', 'w'],
        ];
        $pipes = [];
        $process = @proc_open(array_merge([$executable], $argv), $descriptors, $pipes, $cwd, $env);
        if (!is_resource($process)) {
            throw $this->spawnFailure($executable, $argv);
        }
        fclose($pipes[0]);
        stream_set_blocking($pipes[1], false);
        stream_set_blocking($pipes[2], false);

        $stdout = $pipes[1];
        $stderr = $pipes[2];
        $stdoutOpen = true;
        $stderrOpen = true;
        $output = '';
        $tail = new Tail(FlashbrowseException::STDERR_TAIL_BYTES);
        $written = 0;
        $overflowed = false;
        $timedOut = false;
        $exited = false;
        $exitCode = null;
        $signal = null;
        $deadline = $run->timeoutSeconds === null ? null : microtime(true) + $run->timeoutSeconds;
        $drainDeadline = null;
        $signalledAt = null;
        $escalated = false;
        $lastTick = microtime(true);

        while (true) {
            $read = [];
            if ($stdoutOpen) {
                $read[] = $stdout;
            }
            if ($stderrOpen) {
                $read[] = $stderr;
            }
            if ($read === []) {
                usleep(2000);
            } else {
                $write = null;
                $except = null;
                $ready = @stream_select($read, $write, $except, 0, self::POLL_MICROSECONDS);
                if (is_int($ready) && $ready > 0) {
                    foreach ($read as $stream) {
                        $chunk = fread($stream, self::CHUNK);
                        if (is_string($chunk) && $chunk !== '') {
                            if ($stream === $stdout) {
                                if (!$overflowed) {
                                    $written += strlen($chunk);
                                    if ($written > $limit) {
                                        $output .= substr($chunk, 0, max(0, $limit - ($written - strlen($chunk))));
                                        $overflowed = true;
                                    } else {
                                        $output .= $chunk;
                                    }
                                }
                            } else {
                                $tail->write($chunk);
                            }
                        }
                        if (feof($stream)) {
                            fclose($stream);
                            if ($stream === $stdout) {
                                $stdoutOpen = false;
                            } else {
                                $stderrOpen = false;
                            }
                        }
                    }
                }
            }

            if (!$exited) {
                $status = proc_get_status($process);
                if (!$status['running']) {
                    $exited = true;
                    if ($status['signaled']) {
                        $signal = (int) $status['termsig'];
                    } else {
                        $exitCode = (int) $status['exitcode'];
                    }
                    $drainDeadline = microtime(true) + self::DRAIN_SECONDS;
                } elseif ($deadline !== null && $signalledAt === null && microtime(true) >= $deadline) {
                    $timedOut = true;
                    $this->terminate($process, false);
                    $signalledAt = microtime(true);
                } elseif ($overflowed && $signalledAt === null) {
                    $this->terminate($process, false);
                    $signalledAt = microtime(true);
                } elseif ($signalledAt !== null && !$escalated && microtime(true) - $signalledAt >= self::KILL_GRACE_SECONDS) {
                    $escalated = true;
                    $this->terminate($process, true);
                }
            } elseif ((!$stdoutOpen && !$stderrOpen) || ($drainDeadline !== null && microtime(true) > $drainDeadline)) {
                break;
            }

            if ($tick !== null && microtime(true) - $lastTick >= 0.5) {
                $lastTick = microtime(true);
                $tick();
            }
        }

        if ($stdoutOpen) {
            fclose($stdout);
        }
        if ($stderrOpen) {
            fclose($stderr);
        }
        if (is_resource($process)) {
            proc_close($process);
        }

        $stderrText = $tail->text();
        if ($overflowed) {
            throw new OutputLimitException(
                sprintf('flashbrowse stdout exceeded the %d byte output limit', $limit),
                command: $argv,
                binaryPath: $executable,
                exitCode: $exitCode,
                signal: $signal,
                stderr: $stderrText,
                output: $output,
            );
        }
        if ($timedOut) {
            throw new TimeoutException(
                sprintf('flashbrowse %s did not finish within %s seconds', implode(' ', $argv), self::formatSeconds((float) $run->timeoutSeconds)),
                command: $argv,
                binaryPath: $executable,
                exitCode: $exitCode,
                signal: $signal,
                stderr: $stderrText,
                output: $output,
            );
        }
        if ($signal !== null) {
            throw new FlashbrowseException(
                sprintf('flashbrowse terminated by signal %d', $signal),
                command: $argv,
                binaryPath: $executable,
                signal: $signal,
                stderr: $stderrText,
                output: $output,
            );
        }
        if ($exitCode !== null && $exitCode !== 0) {
            throw new FlashbrowseException(
                sprintf('flashbrowse exited with code %d', $exitCode),
                command: $argv,
                binaryPath: $executable,
                exitCode: $exitCode,
                stderr: $stderrText,
                output: $output,
            );
        }

        return $output;
    }

    /**
     * Starts one command and hands its streams to the caller.
     *
     * @param list<string> $args
     */
    public function spawn(array $args, ?SpawnOptions $options = null): ChildProcess
    {
        $options ??= new SpawnOptions();
        $argv = $this->argv($args);
        $executable = $this->runnable($this->resolver->resolve(), $argv);
        $run = $options->run;
        $cwd = $run->cwd ?? $this->options->cwd;
        $env = $this->resolver->childEnvironment($run->env);
        if ($options->inherit) {
            // No descriptor spec means the child keeps this process's own
            // standard streams, which is what a passthrough needs.
            $pipes = [];
            $process = @proc_open(array_merge([$executable], $argv), [], $pipes, $cwd, $env);
            if (!is_resource($process)) {
                throw $this->spawnFailure($executable, $argv);
            }

            return new ChildProcess($process, $executable, $argv, []);
        }
        $descriptors = [
            0 => ['pipe', 'r'],
            1 => ['pipe', 'w'],
            2 => ['pipe', 'w'],
        ];
        $pipes = [];
        $process = @proc_open(array_merge([$executable], $argv), $descriptors, $pipes, $cwd, $env);
        if (!is_resource($process)) {
            throw $this->spawnFailure($executable, $argv);
        }
        stream_set_blocking($pipes[1], false);
        stream_set_blocking($pipes[2], false);

        return new ChildProcess($process, $executable, $argv, $pipes);
    }

    /**
     * Stops a child with SIGTERM, and with SIGKILL once the grace is over.
     *
     * The children of the child are signalled too, on the platforms where a
     * signal can be addressed to a process this client did not spawn: the
     * flashbrowse CLI exists to keep a browser alive, and a stopped wrapper
     * that leaves a browser behind is the failure this is for.
     */
    private function terminate(mixed $process, bool $force): void
    {
        $pid = (int) proc_get_status($process)['pid'];
        $descendants = $pid > 0 ? self::descendantsOf($pid) : [];
        $signal = $force ? 9 : 15;
        if ($force) {
            @proc_terminate($process, 9);
        } else {
            @proc_terminate($process, 15);
        }
        foreach ($descendants as $descendant) {
            self::signalProcess($descendant, $signal);
        }
    }

    /**
     * Every live process below one pid, from `ps`, which is portable to macOS
     * and Linux. An empty list where `ps` is missing or refuses.
     *
     * @return list<int>
     */
    public static function descendantsOf(int $pid): array
    {
        $children = self::childTable();
        if ($children === []) {
            return [];
        }
        $found = [];
        $queue = [$pid];
        while ($queue !== []) {
            $current = array_shift($queue);
            foreach ($children[$current] ?? [] as $child) {
                if (!in_array($child, $found, true)) {
                    $found[] = $child;
                    $queue[] = $child;
                }
            }
        }

        return $found;
    }


    /**
     * Every process and its parent.
     *
     * Linux is read from /proc, because the hosts that matter most here (a
     * container, a minimal image) carry no `ps`; everything else asks `ps`.
     *
     * @return array<int, list<int>> Parent pid => child pids.
     */
    private static function childTable(): array
    {
        $children = [];
        if (Platform::os() === 'linux' && is_dir('/proc')) {
            foreach (scandir('/proc') ?: [] as $entry) {
                if (!ctype_digit($entry)) {
                    continue;
                }
                $stat = @file_get_contents('/proc/' . $entry . '/stat');
                if ($stat === false) {
                    continue;
                }
                $end = strrpos($stat, ')');
                if ($end === false) {
                    continue;
                }
                $fields = preg_split('/\s+/', trim(substr($stat, $end + 1))) ?: [];
                $parent = (int) ($fields[1] ?? 0);
                if ($parent > 0) {
                    $children[$parent][] = (int) $entry;
                }
            }

            return $children;
        }
        $output = Exec::output(['ps', '-A', '-o', 'pid=,ppid='], 1.5);
        if ($output === null || $output === '') {
            return [];
        }
        foreach (explode("\n", $output) as $line) {
            $fields = preg_split('/\s+/', trim($line)) ?: [];
            if (count($fields) < 2 || !ctype_digit($fields[0]) || !ctype_digit($fields[1])) {
                continue;
            }
            $children[(int) $fields[1]][] = (int) $fields[0];
        }

        return $children;
    }

    /**
     * Sends a signal to a process this client did not spawn.
     */
    private static function signalProcess(int $pid, int $signal): void
    {
        if (function_exists('posix_kill')) {
            @posix_kill($pid, $signal);

            return;
        }
        if (PHP_OS_FAMILY === 'Windows') {
            Exec::output(['taskkill', '/PID', (string) $pid, '/T', $signal === 9 ? '/F' : ''], 2.0);

            return;
        }
        Exec::output(['kill', '-' . $signal, (string) $pid], 2.0);
    }

    /**
     * The executable proc_open will be given, after checking it can run at all.
     *
     * PHP before 8.3 turns a missing or non executable file into a child that
     * exits 127 instead of a failed proc_open, so the check is made here: the
     * failure is then the same on every version, and it says which of the two
     * things is wrong instead of reporting a fork's exit code.
     *
     * @param list<string> $argv
     */
    private function runnable(string $executable, array $argv): string
    {
        $located = self::locate($executable);
        if ($located === null) {
            throw $this->spawnFailure($executable, $argv);
        }

        return $located;
    }

    /**
     * The path of an executable that can run, or null when the named file is
     * missing or not executable. A bare name is looked for on PATH, which is
     * what execvp would have done.
     */
    private static function locate(string $executable): ?string
    {
        $hasSeparator = str_contains($executable, DIRECTORY_SEPARATOR)
            || str_contains($executable, '/')
            || preg_match('/^[A-Za-z]:/', $executable) === 1;
        if (!$hasSeparator) {
            $names = Platform::os() === 'windows'
                ? [$executable . '.exe', $executable . '.bat', $executable]
                : [$executable];
            foreach (explode(PATH_SEPARATOR, (string) getenv('PATH')) as $directory) {
                if ($directory === '') {
                    continue;
                }
                foreach ($names as $name) {
                    $candidate = $directory . DIRECTORY_SEPARATOR . $name;
                    if (is_file($candidate) && (Platform::os() === 'windows' || is_executable($candidate))) {
                        return $candidate;
                    }
                }
            }

            return null;
        }

        if (!is_file($executable) || (Platform::os() !== 'windows' && !is_executable($executable))) {
            return null;
        }

        return $executable;
    }

    /**
     * Reports a child that could not be started, with the remedy when no
     * executable was configured at all.
     *
     * @param list<string> $argv
     */
    private function spawnFailure(string $executable, array $argv): FlashbrowseException
    {
        $reason = is_file($executable)
            ? 'the file is not executable'
            : (error_get_last()['message'] ?? 'the file does not exist');
        $reason = preg_replace('/^proc_open\([^)]*\): /', '', $reason) ?? $reason;
        $configured = $this->resolver->configuredPath() !== null;
        $message = $configured
            ? sprintf('could not start the flashbrowse executable %s: %s', $executable, $reason)
            : sprintf(
                'could not find a flashbrowse executable for %s/%s. Install one, or set the binary path or FLASHBROWSE_BIN.',
                $this->resolver->os(),
                $this->resolver->arch(),
            );

        return new FlashbrowseException(
            $message,
            command: $argv,
            binaryPath: $executable,
            stderr: $reason,
        );
    }

    private static function nullDevice(): string
    {
        return PHP_OS_FAMILY === 'Windows' ? 'NUL' : '/dev/null';
    }

    private static function formatSeconds(float $seconds): string
    {
        return rtrim(rtrim(number_format($seconds, 2, '.', ''), '0'), '.');
    }
}
