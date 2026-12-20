<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Options;

use Nhrbuilds\Flashbrowse\ChromeVariant;
use Nhrbuilds\Flashbrowse\Engine;
use Nhrbuilds\Flashbrowse\LogFormat;
use Nhrbuilds\Flashbrowse\ResourcePolicy;
use Nhrbuilds\Flashbrowse\StealthProfile;
use Nhrbuilds\Flashbrowse\TreeFormat;

/**
 * The global flags: the ones the native CLI accepts before the command word.
 *
 * One GlobalOptions applies to every command a client runs. Every property is
 * nullable and null alone means "unset", so `noSandbox: false` renders
 * `--no-sandbox=false` while leaving it unset renders nothing at all.
 */
final class GlobalOptions
{
    /**
     * @param Engine|string|null $engine The browser backend.
     * @param string|null $chromePath An explicit Chromium binary; overrides CHROME_PATH.
     * @param string|null $firefoxPath An explicit Firefox binary; overrides FIREFOX_PATH.
     * @param ChromeVariant|string|null $chromeVariant The Chromium build to prefer.
     * @param bool $textOnly Loads no images or media.
     * @param bool $fullRender Loads everything.
     * @param ResourcePolicy|string|null $resourcePolicy Overrides textOnly and fullRender.
     * @param StealthProfile|string|null $stealthProfile The fingerprint to present.
     * @param string|null $wssCaFile A CA bundle for an encrypted browser endpoint.
     * @param bool $wssInsecure Accepts any certificate for an encrypted endpoint.
     * @param bool|null $noSandbox True or false renders explicitly, null renders nothing.
     * @param bool|null $allowFile True or false renders explicitly, null renders nothing.
     * @param bool $verbose Asks the CLI for diagnostic logs on stderr.
     * @param LogFormat|string|null $logFormat The shape of those logs.
     * @param TreeFormat|string|null $treeFormat The shape of the rendered tree.
     */
    public function __construct(
        public readonly Engine|string|null $engine = null,
        public readonly ?string $chromePath = null,
        public readonly ?string $firefoxPath = null,
        public readonly ChromeVariant|string|null $chromeVariant = null,
        public readonly bool $textOnly = false,
        public readonly bool $fullRender = false,
        public readonly ResourcePolicy|string|null $resourcePolicy = null,
        public readonly StealthProfile|string|null $stealthProfile = null,
        public readonly ?string $wssCaFile = null,
        public readonly bool $wssInsecure = false,
        public readonly ?bool $noSandbox = null,
        public readonly ?bool $allowFile = null,
        public readonly bool $verbose = false,
        public readonly LogFormat|string|null $logFormat = null,
        public readonly TreeFormat|string|null $treeFormat = null,
    ) {
    }
}
