<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Options;

/**
 * One `doctor` command.
 */
final class DoctorOptions
{
    /**
     * @param bool $json Renders the report as one JSON object.
     */
    public function __construct(
        public readonly bool $json = false,
        public readonly RunOptions $run = new RunOptions(),
    ) {
    }
}
