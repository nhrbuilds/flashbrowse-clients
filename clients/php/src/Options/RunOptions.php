<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Options;

/**
 * The per-command process settings. None of these is a CLI flag.
 *
 * A null timeout waits for ever; a null output limit selects
 * Flashbrowse::DEFAULT_MAX_OUTPUT_BYTES.
 */
final class RunOptions
{
    /**
     * @param string|null $cwd Overrides the client's working directory for this command.
     * @param array<string, string> $env Overlaid on the client's environment for this command.
     * @param float|null $timeoutSeconds Ends the command and raises TimeoutException.
     * @param int|null $maxOutputBytes Caps standard output; the command is stopped once it writes more.
     */
    public function __construct(
        public readonly ?string $cwd = null,
        public readonly array $env = [],
        public readonly ?float $timeoutSeconds = null,
        public readonly ?int $maxOutputBytes = null,
    ) {
        if ($maxOutputBytes !== null && $maxOutputBytes < 0) {
            throw new \ValueError('maxOutputBytes must not be negative');
        }
        if ($timeoutSeconds !== null && $timeoutSeconds <= 0) {
            throw new \ValueError('timeoutSeconds must be greater than zero, or null to wait for ever');
        }
    }
}
