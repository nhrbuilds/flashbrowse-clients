<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Options;

/**
 * The timeouts and framing limits of a managed MCP client, plus how it
 * identifies itself to the server.
 *
 * A null value selects the default named by the corresponding constant on
 * McpClient; passing a value always overrides it.
 */
final class McpClientOptions
{
    /**
     * @param float|null $requestTimeoutSeconds Bounds one request; null selects 125 seconds.
     * @param float|null $initializeTimeoutSeconds Bounds the handshake; null selects 20 seconds.
     * @param float|null $shutdownTimeoutSeconds Bounds how long the server may take to exit; null selects 5.
     * @param int|null $maxLineBytes Caps one outgoing message; null selects 1 MiB.
     * @param int|null $maxResponseLineBytes Caps one incoming message; null selects 64 MiB.
     * @param list<string>|null $protocolVersions The revisions to offer, in order.
     * @param string|null $clientName The implementation name sent in initialize.
     * @param string|null $clientVersion The implementation version sent in initialize.
     */
    public function __construct(
        public readonly ?float $requestTimeoutSeconds = null,
        public readonly ?float $initializeTimeoutSeconds = null,
        public readonly ?float $shutdownTimeoutSeconds = null,
        public readonly ?int $maxLineBytes = null,
        public readonly ?int $maxResponseLineBytes = null,
        public readonly ?array $protocolVersions = null,
        public readonly ?string $clientName = null,
        public readonly ?string $clientVersion = null,
    ) {
        foreach ([
            'requestTimeoutSeconds' => $requestTimeoutSeconds,
            'initializeTimeoutSeconds' => $initializeTimeoutSeconds,
            'shutdownTimeoutSeconds' => $shutdownTimeoutSeconds,
        ] as $field => $value) {
            if ($value !== null && $value <= 0) {
                throw new \ValueError(sprintf('%s must be greater than zero, or null for the default', $field));
            }
        }
        foreach (['maxLineBytes' => $maxLineBytes, 'maxResponseLineBytes' => $maxResponseLineBytes] as $field => $value) {
            if ($value !== null && $value <= 0) {
                throw new \ValueError(sprintf('%s must be greater than zero, or null for the default', $field));
            }
        }
        if ($protocolVersions !== null) {
            if ($protocolVersions === []) {
                throw new \ValueError('protocolVersions must name at least one revision');
            }
            foreach ($protocolVersions as $version) {
                if (!is_string($version) || $version === '') {
                    throw new \ValueError('protocolVersions must be a list of non empty revision strings');
                }
            }
        }
    }
}
