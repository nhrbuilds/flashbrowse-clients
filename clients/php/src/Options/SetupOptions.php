<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Options;

use Nhrbuilds\Flashbrowse\ChromeVariant;

/**
 * One `setup` command.
 *
 * `--chrome` is a flag of its own with the values shell and full, not the
 * global `--chrome-variant` that steers an already installed browser.
 */
final class SetupOptions
{
    /**
     * @param bool $force Downloads the managed browser even when one is present.
     * @param ChromeVariant|string|null $chrome The Chromium build to install.
     */
    public function __construct(
        public readonly bool $force = false,
        public readonly ChromeVariant|string|null $chrome = null,
        public readonly RunOptions $run = new RunOptions(),
    ) {
    }
}
