<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Tests;

use Nhrbuilds\Flashbrowse\Mcp\McpClient;
use Nhrbuilds\Flashbrowse\Mcp\Tool;
use Nhrbuilds\Flashbrowse\Options\McpClientOptions;
use PHPUnit\Framework\Attributes\DataProvider;
use PHPUnit\Framework\Attributes\Test;

/**
 * The MCP tool surface, derived from spec/tool-surface.json.
 *
 * The server these cases talk to serves the contract file itself, so a tool
 * that gains a required argument, or loses its description, fails here before
 * any user meets it. One server process is shared by the whole class, which is
 * what keeps fifty cases inside a test suite that finishes in seconds.
 */
final class ToolSurfaceTest extends TestCase
{
    private static ?McpClient $client = null;

    /** @var array<string, array<string, mixed>> */
    private static array $toolsByName = [];

    public static function setUpBeforeClass(): void
    {
        self::$client = null;
        self::$toolsByName = [];
    }

    public static function tearDownAfterClass(): void
    {
        self::$client?->close();
        self::$client = null;
    }

    /**
     * @return iterable<string, array{string}>
     */
    public static function tools(): iterable
    {
        foreach (self::spec('tool-surface.json')['tools'] as $tool) {
            yield (string) $tool['name'] => [(string) $tool['name']];
        }
    }

    #[Test]
    public function the_surface_carries_every_tool_the_contract_names(): void
    {
        $spec = self::spec('tool-surface.json');
        self::assertCount(count($spec['tools']), $this->client()->listTools());
    }

    #[Test]
    public function the_negotiated_revision_is_the_one_the_contract_records(): void
    {
        $spec = self::spec('tool-surface.json');

        self::assertSame($spec['protocol_version'], $this->client()->protocolVersion());
    }

    #[Test]
    public function the_tool_names_are_unique(): void
    {
        $names = array_map(static fn (Tool $tool): string => $tool->name, $this->client()->listTools());

        self::assertSame(array_values(array_unique($names)), $names, 'a duplicated tool name makes a surface ambiguous');
    }

    #[Test]
    #[DataProvider('tools')]
    public function every_tool_is_addressable_and_described(string $name): void
    {
        $tool = $this->tool($name);

        self::assertSame($name, $tool->name);
        self::assertNotSame('', trim($tool->description), $name . ' has no description');
        self::assertSame('object', $tool->inputSchema['type'] ?? null, $name . ' does not declare an object schema');
        foreach ($tool->requiredProperties() as $property) {
            self::assertContains($property, $tool->properties(), sprintf('%s requires "%s" without declaring it', $name, $property));
        }
    }

    #[Test]
    #[DataProvider('tools')]
    public function every_declared_property_is_typed(string $name): void
    {
        $tool = $this->tool($name);
        $properties = $tool->inputSchema['properties'] ?? [];

        self::assertIsArray($properties, $name . ' declares no properties object');
        foreach ($properties as $property => $schema) {
            self::assertIsArray($schema, sprintf('%s.%s has no schema', $name, $property));
            $constrained = isset($schema['type']) || isset($schema['enum']) || isset($schema['anyOf']) || isset($schema['oneOf']) || isset($schema['$ref']);
            self::assertTrue($constrained, sprintf('%s.%s constrains neither a type nor a value', $name, $property));
        }
    }

    #[Test]
    #[DataProvider('tools')]
    public function every_tool_round_trips_a_schema_derived_argument_set(string $name): void
    {
        $tool = $this->tool($name);
        $arguments = $this->argumentsFor($tool);
        $result = $this->client()->callTool($name, $arguments);
        $echoed = json_decode($result['content'][0]['text'], true);

        self::assertSame($name, $echoed['name'], 'the server received a different tool name');
        self::assertSame($arguments, $echoed['arguments'], $name . ' did not receive the arguments it was sent');
        self::assertFalse($result['isError']);
    }

    /**
     * A value for every required property and a few optional ones, from the
     * schema's own types.
     *
     * @return array<string, mixed>
     */
    private function argumentsFor(Tool $tool): array
    {
        $properties = $tool->inputSchema['properties'] ?? [];
        $required = $tool->requiredProperties();
        $arguments = [];
        $limit = max(count($required), 4);
        foreach ($properties as $name => $schema) {
            if (!in_array($name, $required, true) && count($arguments) >= $limit) {
                continue;
            }
            $arguments[$name] = $this->valueFor(is_array($schema) ? $schema : []);
        }
        foreach ($required as $name) {
            if (!array_key_exists($name, $arguments)) {
                $arguments[$name] = 'required-value';
            }
        }

        return $arguments;
    }

    /**
     * @param array<string, mixed> $schema
     */
    private function valueFor(array $schema): mixed
    {
        if (isset($schema['enum']) && is_array($schema['enum']) && $schema['enum'] !== []) {
            return $schema['enum'][0];
        }
        if (isset($schema['anyOf']) && is_array($schema['anyOf']) && $schema['anyOf'] !== []) {
            $first = $schema['anyOf'][0];

            return is_array($first) ? $this->valueFor($first) : 'value';
        }

        return match ($schema['type'] ?? null) {
            'string' => 'probe-value',
            'integer' => 3,
            'number' => 1.5,
            'boolean' => true,
            'array' => ['probe'],
            'object' => ['probe' => true],
            default => 'probe-value',
        };
    }

    private function tool(string $name): Tool
    {
        if (self::$toolsByName === []) {
            foreach ($this->client()->listTools() as $tool) {
                self::$toolsByName[$tool->name] = [
                    'name' => $tool->name,
                    'description' => $tool->description,
                    'inputSchema' => $tool->inputSchema,
                ];
            }
        }
        self::assertArrayHasKey($name, self::$toolsByName, 'the server did not list ' . $name);

        return Tool::fromArray(self::$toolsByName[$name]);
    }

    private function client(): McpClient
    {
        if (self::$client !== null) {
            return self::$client;
        }
        $this->setEnv('FAKE_MCP_TOOLS', 'FAKE_MCP_LOG');
        putenv('FAKE_MCP_TOOLS=' . FLASHBROWSE_REPO_ROOT . '/spec/tool-surface.json');
        putenv('FAKE_MCP_LOG=' . sys_get_temp_dir() . '/flashbrowse-tool-surface.log');
        self::$client = $this->fakeClient(['binaryPath' => self::fakeServer()])
            ->startMcpClient(null, new McpClientOptions(requestTimeoutSeconds: 30.0));

        return self::$client;
    }
}
