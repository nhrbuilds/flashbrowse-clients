<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse;

/**
 * The browser backend the native CLI drives.
 */
enum Engine: string
{
    case Chrome = 'chrome';
    case Chromium = 'chromium';
    case Firefox = 'firefox';
}
