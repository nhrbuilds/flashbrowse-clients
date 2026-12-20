<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Internal;

/**
 * A running flashbrowse command whose standard streams the caller owns.
 *
 * This is the escape hatch for a caller that speaks a protocol of its own, such
 * as the MCP server started by `mcp`. Everything else goes through Runner, which
 * reads the streams, enforces the output limit, and turns an exit into a typed
 * failure.
 */
final class ChildProcess
{
    /**
     * The status the child was in when it was last seen gone.
     *
     * PHP answers `proc_get_status` once after a child exits and reports -1 for
     * the exit code on every call after that, so the terminal status is kept
     * here and never asked for twice.
     *
     * @var array{running: bool, exitcode: int, signaled: bool, termsig: int}|null
     */
    private ?array $terminal = null;

    /** The child's pid, remembered because the status is only read once. */
    private int $pid = 0;

    /**
     * @param resource $process The proc_open handle.
     * @param list<string> $command The argv after the executable.
     * @param array<int, resource> $pipes The descriptors the parent holds, empty when the
     *                                   child inherited this process's streams.
     */
    public function __construct(
        private readonly mixed $process,
        public readonly string $executable,
        public readonly array $command,
        private array $pipes,
    ) {
    }

    public function pid(): ?int
    {
        if ($this->pid === 0 && $this->terminal === null && is_resource($this->process)) {
            $status = proc_get_status($this->process);
            if ($status['pid'] > 0) {
                $this->pid = (int) $status['pid'];
            }
        }

        return $this->pid > 0 ? $this->pid : null;
    }

    /**
     * The pipe the child reads as standard input, or null when it inherited
     * this process's streams.
     */
    public function stdin(): mixed
    {
        return $this->pipes[0] ?? null;
    }

    /**
     * The pipe the child writes its standard output to, or null when it
     * inherited this process's streams.
     */
    public function stdout(): mixed
    {
        return $this->pipes[1] ?? null;
    }

    public function stderr(): mixed
    {
        return $this->pipes[2] ?? null;
    }

    /**
     * Waits for the child and returns its exit code, or null when a signal
     * ended it.
     */
    public function wait(): ?int
    {
        while (true) {
            if (!$this->isRunning()) {
                return $this->exitCode();
            }
            usleep(5000);
        }
    }

    /**
     * The child's exit code once it is gone, or null when it is still running
     * or a signal ended it.
     */
    public function exitCode(): ?int
    {
        if ($this->terminal === null || $this->terminal['signaled']) {
            return null;
        }
        $code = (int) $this->terminal['exitcode'];

        return $code < 0 ? null : $code;
    }

    /**
     * The signal that ended the child, or null when none did.
     */
    public function signalNumber(): ?int
    {
        if ($this->terminal === null || !$this->terminal['signaled']) {
            return null;
        }

        return (int) $this->terminal['termsig'];
    }

    /**
     * Whether the child is still alive.
     *
     * The status of a child that has exited is captured here, because PHP only
     * reports it once.
     */
    public function isRunning(): bool
    {
        if ($this->terminal !== null) {
            return false;
        }
        if (!is_resource($this->process)) {
            return false;
        }
        $status = proc_get_status($this->process);
        if ($status['running']) {
            if ($this->pid === 0 && $status['pid'] > 0) {
                $this->pid = (int) $status['pid'];
            }

            return true;
        }
        $this->terminal = $status;

        return false;
    }

    /**
     * Sends a signal to the child, or ends it on Windows where signals do not
     * exist.
     */
    public function signal(int $signal): void
    {
        if ($this->isRunning()) {
            @proc_terminate($this->process, $signal);
        }
    }

    /**
     * Ends the child immediately.
     */
    public function kill(): void
    {
        if ($this->isRunning()) {
            @proc_terminate($this->process, 9);
        }
    }

    /**
     * Releases the pipes this client opened. It does not stop the child.
     */
    public function close(): void
    {
        foreach ($this->pipes as $pipe) {
            if (is_resource($pipe)) {
                @fclose($pipe);
            }
        }
        $this->pipes = [];
    }

    /**
     * Releases the pipes and reaps the child, so nothing is left running or
     * half owned.
     */
    public function dispose(): void
    {
        $this->kill();
        $this->close();
        if (is_resource($this->process)) {
            proc_close($this->process);
        }
    }

    /**
     * The proc_open handle, for a caller that needs it.
     */
    public function handle(): mixed
    {
        return $this->process;
    }
}
