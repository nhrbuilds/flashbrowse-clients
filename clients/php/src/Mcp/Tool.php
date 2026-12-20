<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Mcp;

/**
 * One MCP tool as the server describes it.
 */
final class Tool
{
    /**
     * @param array<string, mixed> $inputSchema The tool's JSON schema, as the server sent it.
     */
    public function __construct(
        public readonly string $name,
        public readonly string $description,
        public readonly array $inputSchema,
    ) {
    }

    /**
     * Builds a tool from one entry of a tools/list result.
     *
     * @param array<string, mixed> $payload
     */
    public static function fromArray(array $payload): self
    {
        $schema = $payload['inputSchema'] ?? [];

        return new self(
            name: (string) ($payload['name'] ?? ''),
            description: (string) ($payload['description'] ?? ''),
            inputSchema: is_array($schema) ? $schema : [],
        );
    }

    /**
     * The properties the schema marks as required.
     *
     * @return list<string>
     */
    public function requiredProperties(): array
    {
        $required = $this->inputSchema['required'] ?? [];

        return is_array($required) ? array_values(array_map(strval(...), $required)) : [];
    }

    /**
     * The property names the schema declares.
     *
     * @return list<string>
     */
    public function properties(): array
    {
        $properties = $this->inputSchema['properties'] ?? [];

        return is_array($properties) ? array_keys($properties) : [];
    }
}
