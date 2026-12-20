<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Options;

/**
 * One `bench` command.
 */
final class BenchOptions
{
    /**
     * @param bool $geometry Renders element geometry in the benchmark output.
     */
    public function __construct(
        public readonly bool $geometry = false,
        public readonly RunOptions $run = new RunOptions(),
    ) {
    }
}
