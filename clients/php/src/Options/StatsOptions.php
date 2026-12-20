<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Options;

/**
 * One `stats` command.
 */
final class StatsOptions
{
    /**
     * @param int|null $limit How many metric records to aggregate; 0 is a value, not absence.
     * @param bool $json Renders the report as one JSON object.
     */
    public function __construct(
        public readonly ?int $limit = null,
        public readonly bool $json = false,
        public readonly RunOptions $run = new RunOptions(),
    ) {
    }
}
