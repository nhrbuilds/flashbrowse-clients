<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse;

/**
 * Which Chromium build the CLI should prefer.
 */
enum ChromeVariant: string
{
    case Shell = 'shell';
    case Full = 'full';
}
