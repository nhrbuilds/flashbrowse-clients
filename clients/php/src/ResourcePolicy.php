<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse;

/**
 * How much of a page the CLI loads.
 */
enum ResourcePolicy: string
{
    case AgentDefault = 'agent-default';
    case TextOnly = 'text-only';
    case FullRender = 'full-render';
}
