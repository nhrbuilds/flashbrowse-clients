<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Exception;

/**
 * Reports a JSON-RPC, framing, or transport failure of the MCP client.
 *
 * When the failure was a JSON-RPC error response, `errorCode`, `method` and
 * `data` are what the server sent, and the message is the server's own message.
 *
 * The code is not called `code`, because every PHP throwable already owns that
 * name; a non-zero `errorCode` is also what `getCode()` returns.
 */
class McpException extends FlashbrowseException
{
    /**
     * @param int|null $errorCode The JSON-RPC error code, or null when the failure was not a
     *                            JSON-RPC error response.
     * @param string|null $method The JSON-RPC method the client was calling.
     * @param mixed $data The raw data the server attached to its error, or null.
     */
    public function __construct(
        string $message,
        public readonly ?int $errorCode = null,
        public readonly ?string $method = null,
        public readonly mixed $data = null,
        array $command = [],
        ?string $binaryPath = null,
        ?int $exitCode = null,
        ?int $signal = null,
        string $stderr = '',
        ?\Throwable $previous = null,
    ) {
        parent::__construct(
            $message,
            $command,
            $binaryPath,
            $exitCode,
            $signal,
            $stderr,
            $previous,
            $errorCode,
        );
    }
}
