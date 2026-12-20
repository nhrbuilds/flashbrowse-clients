<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Options;

/**
 * One `close` command.
 */
final class CloseOptions
{
    /**
     * @param string $sessionId The persistent session to stop; it is required.
     */
    public function __construct(
        public readonly string $sessionId,
        public readonly RunOptions $run = new RunOptions(),
    ) {
    }
}
