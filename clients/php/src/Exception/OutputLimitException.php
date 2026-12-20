<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Exception;

/**
 * Reports that a command wrote more than the configured output limit, and the client ended it instead of buffering the rest.
 */
class OutputLimitException extends FlashbrowseException
{
}
