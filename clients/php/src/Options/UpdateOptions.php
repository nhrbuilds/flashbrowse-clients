<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Options;

/**
 * One `update` command.
 *
 * Only the check is runnable: a client that installed the binary owns it, so a
 * self replace would hand the package a copy it does not know about.
 */
final class UpdateOptions
{
    /**
     * @param RunOptions $run Process settings for the check.
     */
    public function __construct(
        public readonly RunOptions $run = new RunOptions(),
    ) {
    }
}
