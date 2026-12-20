<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse;

/**
 * The representation `dump` extracts.
 */
enum DumpFormat: string
{
    case Markdown = 'markdown';
    case AXTree = 'axtree';
    case AXTreeNested = 'axtree-nested';
    case Raw = 'raw';
    case Fidelity = 'fidelity';
}
