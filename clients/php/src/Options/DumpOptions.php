<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Options;

use Nhrbuilds\Flashbrowse\DumpFormat;

/**
 * One `dump` command.
 */
final class DumpOptions
{
    /**
     * @param DumpFormat|string|null $format The representation to extract; null leaves the CLI's default.
     * @param bool $noPrune Keeps duplicate text the compressor would drop.
     * @param bool $strict Fails instead of reporting a partial extraction.
     * @param int|null $minWords Drops blocks shorter than this; 0 is a value, not absence.
     */
    public function __construct(
        public readonly DumpFormat|string|null $format = null,
        public readonly bool $noPrune = false,
        public readonly bool $strict = false,
        public readonly ?int $minWords = null,
        public readonly TreeOptions $tree = new TreeOptions(),
        public readonly RunOptions $run = new RunOptions(),
    ) {
    }
}
