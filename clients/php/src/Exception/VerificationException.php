<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Exception;

/**
 * Reports that an archive or a cached executable did not match the size or the
 * digest the pin publishes. It is a binary failure, so a caller that handles
 * the general case keeps working.
 */
class VerificationException extends BinaryException
{
}
