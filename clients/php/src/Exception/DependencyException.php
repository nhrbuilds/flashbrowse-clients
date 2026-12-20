<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Exception;

/**
 * Reports that a feature needs something this process does not provide, such as a writable cache directory for a download.
 */
class DependencyException extends FlashbrowseException
{
}
