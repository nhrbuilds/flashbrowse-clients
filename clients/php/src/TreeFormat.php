<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse;

/**
 * The shape of the rendered accessibility tree.
 */
enum TreeFormat: string
{
    case Text = 'text';
    case Compact = 'compact';
}
