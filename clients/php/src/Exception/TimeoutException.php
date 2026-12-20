<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Exception;

/**
 * Reports that a command was still running when its timeout elapsed, and the client ended it.
 */
class TimeoutException extends FlashbrowseException
{
}
