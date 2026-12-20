<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Options;

/**
 * The settings of a raw child process.
 */
final class SpawnOptions
{
    /**
     * @param bool $inherit Attaches the child to this process's own standard streams instead of giving it pipes.
     */
    public function __construct(
        public readonly bool $inherit = false,
        public readonly RunOptions $run = new RunOptions(),
    ) {
    }
}
