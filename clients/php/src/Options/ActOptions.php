<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Options;

use Nhrbuilds\Flashbrowse\BrowserAction;

/**
 * One `act` command.
 *
 * The native command accepts the outline flags and the action id, and none of
 * the other tree flags: it has no --geometry, --max-depth, --target or --out.
 */
final class ActOptions
{
    /**
     * @param string $sessionId The persistent session to act in; it is required.
     * @param BrowserAction|string|null $action The interaction to perform; null leaves the CLI's default.
     * @param string|null $value The text, key, or option the action needs.
     */
    public function __construct(
        public readonly string $sessionId,
        public readonly BrowserAction|string|null $action = null,
        public readonly ?string $value = null,
        public readonly OutlineOptions $outline = new OutlineOptions(),
        public readonly RunOptions $run = new RunOptions(),
    ) {
    }
}
