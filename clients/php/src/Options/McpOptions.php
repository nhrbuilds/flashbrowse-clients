<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Options;

/**
 * The MCP server this client starts.
 */
final class McpOptions
{
    /**
     * @param string|null $cdpUrl Drives an existing Chromium over the DevTools protocol.
     * @param string|null $bidiUrl Drives an existing Firefox over WebDriver BiDi.
     * @param string|null $userDataDir The browser profile directory to use.
     * @param string|null $storageStateRoot Confines the cookie and storage state files.
     * @param string|null $fileRoot Confines uploads, downloads, and PDFs.
     */
    public function __construct(
        public readonly ?string $cdpUrl = null,
        public readonly ?string $bidiUrl = null,
        public readonly ?string $userDataDir = null,
        public readonly ?string $storageStateRoot = null,
        public readonly ?string $fileRoot = null,
        public readonly RunOptions $run = new RunOptions(),
    ) {
    }
}
