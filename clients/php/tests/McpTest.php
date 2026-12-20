<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Tests;

use Nhrbuilds\Flashbrowse\Exception\McpException;
use Nhrbuilds\Flashbrowse\Exception\McpTimeoutException;
use Nhrbuilds\Flashbrowse\Mcp\McpClient;
use Nhrbuilds\Flashbrowse\Options\McpClientOptions;
use Nhrbuilds\Flashbrowse\Options\McpOptions;
use PHPUnit\Framework\Attributes\Test;

/**
 * The MCP client: framing, handshake, paging, timeouts, and the ways a server
 * can misbehave.
 *
 * The server is the fixture in tests/Fixtures, which speaks the real framing
 * and takes its behaviour from the environment, so every case here is the
 * client against a server that really answers on a pipe.
 */
final class McpTest extends TestCase
{
    private ?McpClient $client = null;

    protected function tearDown(): void
    {
        $this->client?->close();
        $this->client = null;
        parent::tearDown();
    }

    #[Test]
    public function the_handshake_negotiates_and_reports_the_server(): void
    {
        $client = $this->start();

        self::assertSame('2025-06-18', $client->protocolVersion());
        self::assertSame(['name' => 'fake-flashbrowse', 'version' => '9.9.9'], $client->serverInfo());
        self::assertArrayHasKey('tools', $client->capabilities());
        self::assertSame('offered 2025-06-18', $client->instructions());
        self::assertGreaterThan(0, $client->pid());
    }

    #[Test]
    public function the_revision_asked_for_is_the_pinned_one(): void
    {
        $client = $this->start();

        self::assertSame(McpClient::PREFERRED_PROTOCOL_VERSION, '2025-06-18');
        self::assertSame('offered 2025-06-18', $client->instructions(), 'the client must ask for the revision the pin negotiates');
    }

    #[Test]
    public function a_refused_revision_falls_back_to_the_next(): void
    {
        $client = $this->start([
            'FAKE_MCP_REFUSE' => '2025-06-18',
            'FAKE_MCP_PROTOCOL' => '2025-03-26',
        ]);

        self::assertSame('2025-03-26', $client->protocolVersion());
        self::assertCount(2, $this->startups(), 'the client must start the server again for the second revision');
    }

    #[Test]
    public function every_refused_revision_reports_the_servers_own_error(): void
    {
        try {
            $this->start(['FAKE_MCP_REFUSE' => implode(',', McpClient::PROTOCOL_VERSIONS)]);
            self::fail('a server that refused every revision was accepted');
        } catch (McpException $failure) {
            self::assertSame(-32602, $failure->errorCode);
            self::assertSame('initialize', $failure->method);
            self::assertStringContainsString('refused protocol revision', $failure->getMessage());
            self::assertSame(['offered' => '2024-11-05'], $failure->data);
        }
        self::assertCount(3, $this->startups(), 'each offered revision gets its own attempt');
    }

    #[Test]
    public function a_failure_that_is_not_a_refusal_is_not_retried(): void
    {
        try {
            $this->start(['FAKE_MCP_MODE' => 'exit-on-initialize']);
            self::fail('a server that died during the handshake was accepted');
        } catch (McpException $failure) {
            self::assertNull($failure->errorCode, 'a dead server sends no JSON-RPC error');
            self::assertStringContainsString('died during the handshake', $failure->stderr);
        }
        self::assertCount(1, $this->startups(), 'a broken server must not be asked three times');
    }

    #[Test]
    public function an_initialize_timeout_names_the_method(): void
    {
        try {
            $this->start(['FAKE_MCP_MODE' => 'slow-initialize', 'FAKE_MCP_SECONDS' => '5'], new McpClientOptions(
                initializeTimeoutSeconds: 0.3,
            ));
            self::fail('a handshake that never answered was accepted');
        } catch (McpTimeoutException $failure) {
            self::assertSame('initialize', $failure->method);
            self::assertStringContainsString('timed out', $failure->getMessage());
        }
    }

    #[Test]
    public function an_invalid_initialize_result_is_refused(): void
    {
        try {
            $this->start(['FAKE_MCP_MODE' => 'invalid-initialize']);
            self::fail('an initialize result without a revision was accepted');
        } catch (McpException $failure) {
            self::assertSame('the MCP server returned an invalid initialize result', $failure->getMessage());
            self::assertSame('initialize', $failure->method);
        }
    }

    #[Test]
    public function list_tools_returns_the_whole_surface(): void
    {
        $client = $this->start(['FAKE_MCP_TOOLS' => FLASHBROWSE_REPO_ROOT . '/spec/tool-surface.json']);
        $tools = $client->listTools();
        $spec = self::spec('tool-surface.json');

        self::assertCount(count($spec['tools']), $tools);
        self::assertSame(
            array_column($spec['tools'], 'name'),
            array_map(static fn ($tool) => $tool->name, $tools),
            'the tool surface must survive the client unchanged',
        );
    }

    #[Test]
    public function list_tools_follows_the_servers_cursor(): void
    {
        $client = $this->start([
            'FAKE_MCP_TOOLS' => FLASHBROWSE_REPO_ROOT . '/spec/tool-surface.json',
            'FAKE_MCP_PAGE' => '1',
        ]);
        $first = $client->listToolsPage('');
        self::assertCount(2, $first['tools']);
        self::assertSame('page-2', $first['nextCursor']);
        self::assertCount(25, $client->listTools(), 'paging must reach the whole surface');
    }

    #[Test]
    public function a_repeated_cursor_does_not_loop_for_ever(): void
    {
        $client = $this->start(['FAKE_MCP_MODE' => 'loop-cursor']);
        $tools = $client->listTools();

        self::assertIsArray($tools);
    }

    #[Test]
    public function call_tool_returns_the_servers_result_unchanged(): void
    {
        $client = $this->start();
        $result = $client->callTool('echo', ['text' => 'hello']);

        self::assertSame([['type' => 'text', 'text' => '{"name":"echo","arguments":{"text":"hello"}}']], $result['content']);
        self::assertFalse($result['isError']);
    }

    #[Test]
    public function a_tool_level_failure_is_returned_not_raised(): void
    {
        $client = $this->start();
        $result = $client->callTool('isfailure');

        self::assertTrue($result['isError']);
        self::assertSame('the page did not load', $result['content'][0]['text']);
    }

    #[Test]
    public function every_argument_reaches_the_tool(): void
    {
        $client = $this->start();
        $arguments = [
            'url' => 'https://example.com/?a=1&b=2',
            'nested' => ['deep' => [1, 2, 3]],
            'empty' => '',
            'zero' => 0,
            'false' => false,
        ];
        $result = $client->callTool('echo', $arguments);
        $echoed = json_decode($result['content'][0]['text'], true);

        self::assertSame($arguments, $echoed['arguments'], 'an argument set must round trip unchanged');
    }

    #[Test]
    public function an_empty_tool_name_is_refused(): void
    {
        $client = $this->start();
        $this->expectException(\ValueError::class);
        $this->expectExceptionMessage('tool name must not be empty');
        $client->callTool('  ');
    }

    #[Test]
    public function a_json_rpc_error_carries_its_code_method_and_data(): void
    {
        $client = $this->start();
        try {
            $client->callTool('fail');
            self::fail('a JSON-RPC error was reported as a result');
        } catch (McpException $failure) {
            self::assertSame(-32602, $failure->errorCode);
            self::assertSame('tools/call', $failure->method);
            self::assertSame(['tool' => 'fail', 'reason' => 'deliberate'], $failure->data);
            self::assertSame("invalid params for tool 'fail'", $failure->getMessage());
        }
    }

    #[Test]
    public function a_request_past_its_timeout_raises_the_mcp_timeout(): void
    {
        $client = $this->start([], new McpClientOptions(requestTimeoutSeconds: 0.4));
        try {
            $client->callTool('slow', ['seconds' => 3]);
            self::fail('a request that never answered was reported as a result');
        } catch (McpTimeoutException $failure) {
            self::assertSame('tools/call', $failure->method);
            self::assertStringContainsString('timed out after 0.4 seconds', $failure->getMessage());
        }
    }

    #[Test]
    public function a_late_answer_does_not_disturb_the_next_request(): void
    {
        $client = $this->start([], new McpClientOptions(requestTimeoutSeconds: 0.3));
        try {
            $client->callTool('slow', ['seconds' => 1]);
            self::fail('the first request was not expected to answer');
        } catch (McpTimeoutException) {
            // The answer arrives after the client stopped waiting for it.
        }
        usleep(1500000);
        $result = $client->callTool('echo', ['after' => 'the timeout'], 10.0);
        $echoed = json_decode($result['content'][0]['text'], true);

        self::assertSame(['after' => 'the timeout'], $echoed['arguments'], 'the session must survive a timed out request');
    }

    #[Test]
    public function an_oversized_server_line_fails_the_connection(): void
    {
        $client = $this->start([], new McpClientOptions(maxResponseLineBytes: 4096));
        try {
            $client->callTool('big', ['bytes' => 100000]);
            self::fail('an oversized line was buffered');
        } catch (McpException $failure) {
            self::assertStringContainsString('4096 byte line limit', $failure->getMessage());
        }
    }

    #[Test]
    public function an_oversized_outgoing_message_is_refused(): void
    {
        $client = $this->start([], new McpClientOptions(maxLineBytes: 256));
        try {
            $client->callTool('echo', ['text' => str_repeat('x', 4096)]);
            self::fail('an oversized request was sent');
        } catch (McpException $failure) {
            self::assertStringContainsString('256 byte line limit', $failure->getMessage());
        }
    }

    #[Test]
    public function invalid_json_fails_the_connection(): void
    {
        $client = $this->start(['FAKE_MCP_MODE' => 'invalid-json']);
        try {
            $client->listTools();
            self::fail('invalid JSON was accepted');
        } catch (McpException $failure) {
            self::assertStringContainsString('emitted invalid JSON', $failure->getMessage());
            self::assertSame('tools/list', $failure->method);
        }
    }

    #[Test]
    public function an_unknown_id_is_ignored(): void
    {
        $client = $this->start(['FAKE_MCP_MODE' => 'unknown-id']);

        self::assertSame([], $client->listTools());
        self::assertNotSame([], $client->ignoredMessages(), 'the stray response is recorded, not fatal');
    }

    #[Test]
    public function a_duplicate_id_keeps_the_first_answer(): void
    {
        $client = $this->start([
            'FAKE_MCP_TOOLS' => FLASHBROWSE_REPO_ROOT . '/spec/tool-surface.json',
            'FAKE_MCP_MODE' => 'duplicate-id',
        ]);

        self::assertCount(25, $client->listTools(), 'the second answer to the same id must not replace the first');
    }

    #[Test]
    public function a_response_without_an_id_is_ignored(): void
    {
        $client = $this->start(['FAKE_MCP_MODE' => 'no-id']);

        self::assertSame([], $client->listTools());
        self::assertCount(1, $client->ignoredMessages());
    }

    #[Test]
    public function a_server_notification_is_recorded(): void
    {
        $client = $this->start(['FAKE_MCP_MODE' => 'notify']);
        $client->listTools();

        $notifications = $client->receivedNotifications();
        self::assertCount(1, $notifications);
        self::assertSame('notifications/message', $notifications[0]['method']);
        self::assertSame(['level' => 'info', 'data' => 'busy'], $notifications[0]['params']);
    }

    #[Test]
    public function a_server_request_is_answered_with_no_such_method(): void
    {
        $client = $this->start(['FAKE_MCP_MODE' => 'request']);

        self::assertSame([], $client->listTools(), 'a server request must not disturb the call in flight');
    }

    #[Test]
    public function an_incomplete_line_at_the_end_of_the_stream_is_an_error(): void
    {
        $client = $this->start(['FAKE_MCP_MODE' => 'partial-line']);
        try {
            $client->listTools();
            self::fail('a half written line was accepted');
        } catch (McpException $failure) {
            self::assertStringContainsString('incomplete protocol line', $failure->getMessage());
        }
    }

    #[Test]
    public function a_server_that_dies_before_answering_reports_its_exit(): void
    {
        $client = $this->start(['FAKE_MCP_MODE' => 'crash-on-tools']);
        try {
            $client->listTools();
            self::fail('a dead server produced a result');
        } catch (McpException $failure) {
            self::assertStringContainsString('closed during "tools/list"', $failure->getMessage());
            self::assertSame(1, $failure->exitCode, 'the server exit code is part of the evidence');
            self::assertStringContainsString('died before answering', $failure->stderr);
        }
    }

    #[Test]
    public function crlf_terminated_lines_are_accepted(): void
    {
        $client = $this->start([
            'FAKE_MCP_MODE' => 'crlf',
            'FAKE_MCP_TOOLS' => FLASHBROWSE_REPO_ROOT . '/spec/tool-surface.json',
        ]);

        self::assertCount(25, $client->listTools());
    }

    #[Test]
    public function blank_lines_between_messages_are_ignored(): void
    {
        $client = $this->start([
            'FAKE_MCP_MODE' => 'blank-lines',
            'FAKE_MCP_TOOLS' => FLASHBROWSE_REPO_ROOT . '/spec/tool-surface.json',
        ]);

        self::assertCount(25, $client->listTools());
    }

    #[Test]
    public function a_stderr_flood_does_not_block_the_session(): void
    {
        $client = $this->start([
            'FAKE_MCP_MODE' => 'stderr-flood',
            'FAKE_MCP_TOOLS' => FLASHBROWSE_REPO_ROOT . '/spec/tool-surface.json',
        ]);
        self::assertCount(25, $client->listTools(), 'a full stderr pipe must not stall the server');

        $stderr = $client->stderr();
        self::assertStringStartsWith('[stderr excerpt truncated]', $stderr);
        self::assertStringContainsString('log line', $stderr);
    }

    #[Test]
    public function close_is_idempotent_and_stops_the_server(): void
    {
        $client = $this->start();
        $pid = $client->pid();
        $client->close();
        $client->close();
        $client->close();

        $deadline = microtime(true) + 5.0;
        while (microtime(true) < $deadline && \Nhrbuilds\Flashbrowse\Internal\Sessions::processAlive((int) $pid)) {
            usleep(20000);
        }
        self::assertFalse(\Nhrbuilds\Flashbrowse\Internal\Sessions::processAlive((int) $pid), 'the server survived close');
        $this->client = null;
    }

    #[Test]
    public function a_request_after_close_is_refused(): void
    {
        $client = $this->start();
        $client->close();

        $this->expectException(McpException::class);
        $this->expectExceptionMessage('closed');
        $client->request('tools/list');
    }

    #[Test]
    public function notify_reaches_the_server(): void
    {
        $log = $this->work . '/notifications.log';
        $client = $this->start(['FAKE_MCP_LOG' => $log]);
        $client->notify('notifications/progress', ['progressToken' => 'abc', 'progress' => 1]);
        usleep(100000);

        $lines = array_filter(explode("\n", (string) file_get_contents($log)));
        $methods = array_map(static fn (string $line) => json_decode($line, true), $lines);
        $found = false;
        foreach ($methods as $entry) {
            if (($entry['method']['method'] ?? null) === 'notifications/progress') {
                $found = true;
                self::assertSame(['progressToken' => 'abc', 'progress' => 1], $entry['method']['params']);
            }
        }
        self::assertTrue($found, 'the notification never reached the server');
    }

    #[Test]
    public function the_initialized_notification_is_sent_after_the_handshake(): void
    {
        $log = $this->work . '/notifications.log';
        $this->start(['FAKE_MCP_LOG' => $log]);
        usleep(100000);
        $methods = array_map(
            static fn (string $line) => json_decode($line, true),
            array_values(array_filter(explode("\n", (string) file_get_contents($log)))),
        );

        self::assertContains('notifications/initialized', array_map(
            static fn (array $entry): string => (string) ($entry['method']['method'] ?? ''),
            $methods,
        ));
    }

    #[Test]
    public function the_server_is_started_with_the_mcp_command(): void
    {
        $log = $this->work . '/notifications.log';
        $this->start(['FAKE_MCP_LOG' => $log]);
        $startups = array_values(array_filter(
            array_map(static fn (string $line) => json_decode($line, true), explode("\n", trim((string) file_get_contents($log)))),
            static fn (?array $entry) => isset($entry['startup']),
        ));

        self::assertSame([['startup' => ['mcp']]], $startups);
    }

    #[Test]
    public function the_mcp_options_reach_the_server_argv(): void
    {
        $log = $this->work . '/notifications.log';
        $client = $this->start(['FAKE_MCP_LOG' => $log], null, new McpOptions(
            cdpUrl: 'http://127.0.0.1:9222',
            fileRoot: '/tmp/files',
        ));
        self::assertSame('2025-06-18', $client->protocolVersion());
        $startups = $this->startups();

        self::assertSame(
            [['startup' => ['mcp', '--cdp-url', 'http://127.0.0.1:9222', '--file-root', '/tmp/files']]],
            $startups,
        );
    }

    #[Test]
    public function a_zero_request_timeout_is_refused(): void
    {
        $this->expectException(\ValueError::class);
        $this->expectExceptionMessage('requestTimeoutSeconds must be greater than zero');
        new McpClientOptions(requestTimeoutSeconds: 0.0);
    }

    #[Test]
    public function an_empty_revision_list_is_refused(): void
    {
        $this->expectException(\ValueError::class);
        $this->expectExceptionMessage('protocolVersions must name at least one revision');
        new McpClientOptions(protocolVersions: []);
    }

    #[Test]
    public function an_empty_revision_string_is_refused(): void
    {
        $this->expectException(\ValueError::class);
        new McpClientOptions(protocolVersions: ['2025-06-18', '']);
    }

    /**
     * Starts the fixture server through the client and completes the handshake.
     *
     * @param array<string, string> $environment
     */
    private function start(array $environment = [], ?McpClientOptions $clientOptions = null, ?McpOptions $options = null): McpClient
    {
        $environment += ['FAKE_MCP_LOG' => $this->work . '/notifications.log'];
        $names = array_merge(
            ['FAKE_MCP_MODE', 'FAKE_MCP_PROTOCOL', 'FAKE_MCP_PAGE', 'FAKE_MCP_REFUSE', 'FAKE_MCP_TOOLS', 'FAKE_MCP_LOG', 'FAKE_MCP_SECONDS', 'FAKE_MCP_BYTES'],
            array_keys($environment),
        );
        $this->setEnv(...$names);
        foreach (['FAKE_MCP_MODE', 'FAKE_MCP_PROTOCOL', 'FAKE_MCP_PAGE', 'FAKE_MCP_REFUSE', 'FAKE_MCP_TOOLS', 'FAKE_MCP_LOG', 'FAKE_MCP_SECONDS', 'FAKE_MCP_BYTES'] as $name) {
            putenv($name);
        }
        foreach ($environment as $name => $value) {
            putenv($name . '=' . $value);
        }
        $client = $this->fakeClient(['binaryPath' => self::fakeServer()])->startMcpClient($options, $clientOptions);
        $this->client = $client;

        return $client;
    }

    /**
     * The argv of every server start this case recorded.
     *
     * @return list<array<string, mixed>>
     */
    private function startups(): array
    {
        $file = $this->work . '/notifications.log';
        if (!is_file($file)) {
            return [];
        }
        $startups = [];
        foreach (explode("\n", (string) file_get_contents($file)) as $line) {
            if (trim($line) === '') {
                continue;
            }
            $entry = json_decode($line, true);
            if (isset($entry['startup'])) {
                $startups[] = $entry;
            }
        }

        return $startups;
    }
}
