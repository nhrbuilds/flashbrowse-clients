<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Exception;

use RuntimeException;
use Throwable;

/**
 * The base failure of this package: a flashbrowse command that failed, an
 * executable that could not be found or verified, or a protocol that broke.
 *
 * Every subtype carries the same evidence, so one catch block can report what
 * happened even when it cannot tell the kinds apart: the argv the client ran,
 * the executable it ran, the exit code or signal that ended it, and the tail of
 * what the child wrote to standard error.
 */
class FlashbrowseException extends RuntimeException
{
    /** The most stderr a failure carries; the rest is dropped, with a marker. */
    public const STDERR_TAIL_BYTES = 4000;

    /**
     * @param list<string> $command The argv the client ran, without the executable path.
     * @param string|null $binaryPath The executable the client ran, or tried to run.
     * @param string $output What the command wrote to standard output before it failed, when
     *                       it wrote anything: a diagnosis is often in the output of a command
     *                       that exits non-zero.
     */
    public function __construct(
        string $message,
        public readonly array $command = [],
        public readonly ?string $binaryPath = null,
        public readonly ?int $exitCode = null,
        public readonly ?int $signal = null,
        public readonly string $stderr = '',
        ?Throwable $previous = null,
        ?int $errorCode = 0,
        public readonly string $output = '',
    ) {
        parent::__construct($message, $errorCode ?? 0, $previous);
    }

    /**
     * The command as a shell-ish line, for a log or a message.
     */
    public function commandLine(): string
    {
        return static::renderCommand($this->command);
    }

    /**
     * Renders an argv so that a value containing spaces stays readable.
     *
     * @param list<string> $command
     */
    public static function renderCommand(array $command): string
    {
        $parts = [];
        foreach ($command as $argument) {
            $parts[] = preg_match('/^[A-Za-z0-9_.:=@%+,\/-]+$/', $argument) === 1
                ? $argument
                : "'" . str_replace("'", "'\\''", $argument) . "'";
        }

        return implode(' ', $parts);
    }

    /**
     * The one line summary the command line tool prints for any failure.
     */
    public function summary(): string
    {
        $detail = $this->getMessage();
        if ($this->exitCode !== null) {
            $detail .= sprintf(' (exit code %d)', $this->exitCode);
        }
        if ($this->signal !== null) {
            $detail .= sprintf(' (signal %d)', $this->signal);
        }
        if ($this->command !== []) {
            $detail .= sprintf(' (command: %s)', $this->commandLine());
        }
        if ($this->stderr !== '') {
            $detail .= sprintf(' (stderr: %s)', trim($this->stderr));
        }

        return $detail;
    }
}
