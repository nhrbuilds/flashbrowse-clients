<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse;

/**
 * The shape of the CLI's own log lines on standard error.
 */
enum LogFormat: string
{
    case Text = 'text';
    case Json = 'json';
}
