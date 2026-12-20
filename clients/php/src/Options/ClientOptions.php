<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Options;

use Nhrbuilds\Flashbrowse\ChromeVariant;
use Nhrbuilds\Flashbrowse\Engine;
use Nhrbuilds\Flashbrowse\LogFormat;
use Nhrbuilds\Flashbrowse\Pin;
use Nhrbuilds\Flashbrowse\ResourcePolicy;
use Nhrbuilds\Flashbrowse\StealthProfile;
use Nhrbuilds\Flashbrowse\TreeFormat;

/**
 * Everything one client needs: where its executable comes from, the environment
 * every command runs in, and the global flags every command receives.
 */
final class ClientOptions
{
    /**
     * @param string|null $binaryPath The executable to run. It wins over the environment, the
     *                               managed cache, PATH, and the pinned archive.
     * @param string|null $cacheDir Holds managed binaries. Defaults to FLASHBROWSE_PHP_CACHE,
     *                              then to the user's cache directory under flashbrowse-php.
     * @param string|null $downloadBaseUrl Replaces the release download URL, for a mirror.
     *                                   FLASHBROWSE_DOWNLOAD_BASE_URL is read when this is null.
     * @param float|null $downloadTimeoutSeconds Bounds one archive download; null selects 120.
     * @param string|null $cwd The working directory of every command.
     * @param array<string, string> $env Overlaid on this process's environment for every command.
     * @param Pin|null $pin Overrides the bundled native pin.
     */
    public function __construct(
        public readonly ?string $binaryPath = null,
        public readonly ?string $cacheDir = null,
        public readonly ?string $downloadBaseUrl = null,
        public readonly ?float $downloadTimeoutSeconds = null,
        public readonly ?string $cwd = null,
        public readonly array $env = [],
        public readonly ?Pin $pin = null,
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

    /**
     * The global flags this client applies to every command.
     */
    public function globals(): GlobalOptions
    {
        return new GlobalOptions(
            engine: $this->engine,
            chromePath: $this->chromePath,
            firefoxPath: $this->firefoxPath,
            chromeVariant: $this->chromeVariant,
            textOnly: $this->textOnly,
            fullRender: $this->fullRender,
            resourcePolicy: $this->resourcePolicy,
            stealthProfile: $this->stealthProfile,
            wssCaFile: $this->wssCaFile,
            wssInsecure: $this->wssInsecure,
            noSandbox: $this->noSandbox,
            allowFile: $this->allowFile,
            verbose: $this->verbose,
            logFormat: $this->logFormat,
            treeFormat: $this->treeFormat,
        );
    }
}
