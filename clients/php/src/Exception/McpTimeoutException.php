<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Exception;

/**
 * Reports that an MCP request did not answer within its timeout.
 *
 * It is an MCP failure and a timeout at once, so a caller may catch either.
 */
class McpTimeoutException extends McpException
{
}
