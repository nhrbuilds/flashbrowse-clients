<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse;

/**
 * The browser fingerprint the CLI presents.
 */
enum StealthProfile: string
{
    case HostNative = 'host-native';
    case Windows = 'windows';
}
