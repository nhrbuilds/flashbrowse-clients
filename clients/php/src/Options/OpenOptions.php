<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Options;

/**
 * One `open` command.
 */
final class OpenOptions
{
    /**
     * @param string|null $sessionId Keeps the browser and its tab alive for later commands.
     * @param string|null $cdpUrl Drives an existing Chromium over the DevTools protocol.
     * @param string|null $bidiUrl Drives an existing Firefox over WebDriver BiDi.
     * @param string|null $userDataDir The browser profile directory to use.
     */
    public function __construct(
        public readonly ?string $sessionId = null,
        public readonly ?string $cdpUrl = null,
        public readonly ?string $bidiUrl = null,
        public readonly ?string $userDataDir = null,
        public readonly TreeOptions $tree = new TreeOptions(),
        public readonly RunOptions $run = new RunOptions(),
    ) {
    }
}
