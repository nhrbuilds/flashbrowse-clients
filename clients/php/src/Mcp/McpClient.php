<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Mcp;

use Nhrbuilds\Flashbrowse\Exception\McpException;
use Nhrbuilds\Flashbrowse\Exception\McpTimeoutException;
use Nhrbuilds\Flashbrowse\Internal\ChildProcess;
use Nhrbuilds\Flashbrowse\Options\McpClientOptions;

/**
 * One managed MCP server process and its JSON-RPC session.
 *
 * The protocol is implemented here rather than delegated, because PHP has no
 * official MCP SDK. What that means in practice, and what this class therefore
 * owns: the initialize handshake and its revision fallback, cursor paging over
 * tools/list, request/initialize/shutdown timeouts, a byte limit on every line
 * in both directions, and the process's own lifetime.
 */
final class McpClient
{
    /** The revision the pinned server negotiates. */
    public const PREFERRED_PROTOCOL_VERSION = '2025-06-18';

    /**
     * The revisions to offer, newest first.
     *
     * The pinned server speaks all three; a later server that has dropped an
     * older revision is still reachable because a refusal moves to the next.
     */
    public const PROTOCOL_VERSIONS = ['2025-06-18', '2025-03-26', '2024-11-05'];

    public const DEFAULT_REQUEST_TIMEOUT = 125.0;

    public const DEFAULT_INITIALIZE_TIMEOUT = 20.0;

    public const DEFAULT_SHUTDOWN_TIMEOUT = 5.0;

    public const DEFAULT_MAX_LINE_BYTES = 1048576;

    public const DEFAULT_MAX_RESPONSE_LINE_BYTES = 67108864;

    public const DEFAULT_CLIENT_NAME = 'flashbrowse-php';

    public const DEFAULT_CLIENT_VERSION = '1.13.0';

    /** How long a failure waits for a child that closed its output to be reaped. */
    private const EXIT_EVIDENCE_WAIT = 0.2;

    private int $nextId = 0;

    private bool $closed = false;

    /** @var list<array<string, mixed>> */
    private array $notifications = [];

    /** @var list<mixed> */
    private array $ignored = [];

    /**
     * @param array<string, mixed> $initializeResult
     */
    private function __construct(
        private readonly ChildProcess $process,
        private readonly Connection $connection,
        private readonly McpClientOptions $options,
        private readonly string $protocolVersion,
        private readonly array $initializeResult,
    ) {
    }

    /**
     * Performs the initialize handshake and returns a ready client.
     *
     * @param list<string> $command The argv, for a failure's own report.
     * @throws McpException When the server refuses the handshake or breaks framing.
     * @throws McpTimeoutException When the handshake does not complete in time.
     */
    public static function handshake(
        ChildProcess $process,
        McpClientOptions $options,
        string $protocolVersion,
        array $command = [],
    ): self {
        $connection = new Connection(
            $process->stdin(),
            $process->stdout(),
            $process->stderr(),
            $options->maxResponseLineBytes ?? self::DEFAULT_MAX_RESPONSE_LINE_BYTES,
            $options->maxLineBytes ?? self::DEFAULT_MAX_LINE_BYTES,
        );
        $client = new self($process, $connection, $options, $protocolVersion, []);
        $timeout = $options->initializeTimeoutSeconds ?? self::DEFAULT_INITIALIZE_TIMEOUT;
        try {
            $result = $client->request('initialize', [
                'protocolVersion' => $protocolVersion,
                'capabilities' => new \stdClass(),
                'clientInfo' => [
                    'name' => $options->clientName ?? self::DEFAULT_CLIENT_NAME,
                    'version' => $options->clientVersion ?? self::DEFAULT_CLIENT_VERSION,
                ],
            ], $timeout);
        } catch (McpException|McpTimeoutException $failure) {
            $connection->close();
            throw $client->annotate($failure, $command);
        }
        if (!is_array($result) || !is_string($result['protocolVersion'] ?? null) || $result['protocolVersion'] === '') {
            $connection->close();

            throw new McpException(
                'the MCP server returned an invalid initialize result',
                method: 'initialize',
                command: $command,
                binaryPath: $process->executable,
                stderr: $connection->stderrTail(),
            );
        }
        $client->negotiated = $result['protocolVersion'];
        $client->result = $result;
        $client->connection->write([
            'jsonrpc' => '2.0',
            'method' => 'notifications/initialized',
            'params' => new \stdClass(),
        ]);
        $client->connection->drainAvailableStderr();

        return $client;
    }

    /** @var array<string, mixed> */
    private array $result = [];

    private string $negotiated = '';

    /**
     * The revision the server and this client negotiated, which is the
     * server's answer and not the one that was asked for.
     */
    public function protocolVersion(): string
    {
        return $this->negotiated;
    }

    /**
     * The server's own name and version.
     *
     * @return array{name: string, version: string}
     */
    public function serverInfo(): array
    {
        $info = $this->result['serverInfo'] ?? [];

        return [
            'name' => (string) (is_array($info) ? ($info['name'] ?? '') : ''),
            'version' => (string) (is_array($info) ? ($info['version'] ?? '') : ''),
        ];
    }

    /**
     * The capabilities the server declared.
     *
     * @return array<string, mixed>
     */
    public function capabilities(): array
    {
        $capabilities = $this->result['capabilities'] ?? [];

        return is_array($capabilities) ? $capabilities : [];
    }

    /**
     * The instructions the server sent with its handshake, when it sent any.
     */
    public function instructions(): ?string
    {
        $instructions = $this->result['instructions'] ?? null;

        return is_string($instructions) ? $instructions : null;
    }

    /**
     * The whole initialize result, unchanged.
     *
     * @return array<string, mixed>
     */
    public function initializeResult(): array
    {
        return $this->result;
    }

    /**
     * The server process's id, or null when it could not be read.
     */
    public function pid(): ?int
    {
        return $this->process->pid();
    }

    /**
     * The tail of what the server wrote to standard error, which is where
     * flashbrowse logs.
     */
    public function stderr(): string
    {
        $this->connection->drainAvailableStderr();

        return $this->connection->stderrTail();
    }

    /**
     * The notifications the server sent while this client was waiting for a
     * response, in the order they arrived.
     *
     * @return list<array<string, mixed>>
     */
    public function receivedNotifications(): array
    {
        return $this->notifications;
    }

    /**
     * The messages this client dropped: a response to a request it did not
     * send, a second answer to a request it had already completed, and a
     * response with no id at all. None of them may disturb a live session.
     *
     * @return list<mixed>
     */
    public function ignoredMessages(): array
    {
        return $this->ignored;
    }

    /**
     * The whole tool surface, following the server's cursor until it stops
     * sending one.
     *
     * @return list<Tool>
     */
    public function listTools(): array
    {
        $tools = [];
        $seen = [];
        $cursor = '';
        do {
            $page = $this->listToolsPage($cursor);
            foreach ($page['tools'] as $tool) {
                $tools[] = $tool;
            }
            $cursor = $page['nextCursor'];
            if ($cursor === '' || isset($seen[$cursor])) {
                break;
            }
            $seen[$cursor] = true;
        } while (true);

        return $tools;
    }

    /**
     * One page of the tool surface.
     *
     * @return array{tools: list<Tool>, nextCursor: string}
     */
    public function listToolsPage(string $cursor = ''): array
    {
        $params = $cursor === '' ? new \stdClass() : ['cursor' => $cursor];
        $result = $this->request('tools/list', $params);
        $entries = is_array($result['tools'] ?? null) ? $result['tools'] : [];
        $tools = [];
        foreach ($entries as $entry) {
            if (is_array($entry)) {
                $tools[] = Tool::fromArray($entry);
            }
        }

        return [
            'tools' => $tools,
            'nextCursor' => is_string($result['nextCursor'] ?? null) ? $result['nextCursor'] : '',
        ];
    }

    /**
     * Calls one tool and returns the server's result unchanged, including a
     * result that reports a tool-level failure.
     *
     * @param array<string, mixed> $arguments
     * @return array<string, mixed>
     */
    public function callTool(string $name, array $arguments = [], ?float $timeoutSeconds = null): array
    {
        if (trim($name) === '') {
            throw new \ValueError('tool name must not be empty');
        }
        $result = $this->request('tools/call', [
            'name' => $name,
            'arguments' => $arguments === [] ? new \stdClass() : $arguments,
        ], $timeoutSeconds);

        return $result;
    }

    /**
     * Sends a JSON-RPC notification with an arbitrary method name.
     *
     * @param array<string, mixed> $params
     */
    public function notify(string $method, array $params = []): void
    {
        if (trim($method) === '') {
            throw new \ValueError('MCP method must not be empty');
        }
        $this->connection->write([
            'jsonrpc' => '2.0',
            'method' => $method,
            'params' => $params === [] ? new \stdClass() : $params,
        ]);
    }

    /**
     * A request, with the answer matched to its own id.
     *
     * @param array<string, mixed>|\stdClass $params
     * @return array<string, mixed>
     */
    public function request(string $method, array|\stdClass $params = new \stdClass(), ?float $timeoutSeconds = null): array
    {
        if ($this->closed) {
            throw new McpException('the MCP client is closed', method: $method);
        }
        $timeout = $timeoutSeconds ?? $this->options->requestTimeoutSeconds ?? self::DEFAULT_REQUEST_TIMEOUT;
        $deadline = microtime(true) + $timeout;
        $id = ++$this->nextId;
        $this->connection->write([
            'jsonrpc' => '2.0',
            'id' => $id,
            'method' => $method,
            'params' => $params,
        ]);
        while (true) {
            try {
                $line = $this->connection->readLine($deadline);
            } catch (McpTimeoutException $failure) {
                throw $this->annotate(new McpTimeoutException(
                    sprintf('MCP request "%s" timed out after %s seconds', $method, self::formatSeconds($timeout)),
                    method: $method,
                ), [], $failure);
            } catch (McpException $failure) {
                throw $this->annotate(new McpException(
                    $failure->getMessage(),
                    method: $method,
                    previous: $failure,
                ));
            }
            if ($line === null) {
                throw $this->annotate(new McpException(
                    sprintf('the MCP server connection closed during "%s"', $method),
                    method: $method,
                ));
            }
            $message = $this->decode($line, $method);
            if ($message === null) {
                continue;
            }
            if (isset($message['method'])) {
                $this->handleServerMessage($message);
                continue;
            }
            if (!array_key_exists('id', $message)) {
                $this->ignored[] = $message;
                continue;
            }
            if ($message['id'] !== $id) {
                // A response to a request this client did not send, or a second
                // answer to one it already consumed: ignored, never fatal.
                $this->ignored[] = $message;
                continue;
            }
            if (array_key_exists('error', $message)) {
                $error = is_array($message['error']) ? $message['error'] : [];
                throw $this->annotate(new McpException(
                    (string) ($error['message'] ?? 'the MCP server returned an error'),
                    errorCode: isset($error['code']) ? (int) $error['code'] : null,
                    method: $method,
                    data: $error['data'] ?? null,
                ));
            }
            $result = $message['result'] ?? [];

            return is_array($result) ? $result : ['value' => $result];
        }
    }

    /**
     * Stops the server: standard input is closed, then the process is waited
     * for, then signalled, then killed. Calling it twice does nothing.
     */
    public function close(): void
    {
        if ($this->closed) {
            return;
        }
        $this->closed = true;
        $this->connection->close();
        $deadline = microtime(true) + ($this->options->shutdownTimeoutSeconds ?? self::DEFAULT_SHUTDOWN_TIMEOUT);
        while (microtime(true) < $deadline) {
            if (!$this->process->isRunning()) {
                break;
            }
            usleep(10000);
        }
        if ($this->process->isRunning()) {
            $this->process->signal(15);
            $grace = microtime(true) + 2.0;
            while (microtime(true) < $grace && $this->process->isRunning()) {
                usleep(10000);
            }
        }
        $this->process->dispose();
    }

    /**
     * Whether this client has been closed; closing again is safe.
     */
    public function isClosed(): bool
    {
        return $this->closed;
    }

    /**
     * Decodes one line into a JSON-RPC message, or null when it is not one.
     *
     * @return array<string, mixed>|null
     */
    private function decode(string $line, string $method): ?array
    {
        if (trim($line) === '') {
            return null;
        }
        try {
            $decoded = json_decode($line, true, 512, JSON_THROW_ON_ERROR);
        } catch (\JsonException $failure) {
            throw $this->annotate(new McpException(
                'the MCP server emitted invalid JSON: ' . $failure->getMessage(),
                method: $method,
                previous: $failure,
            ));
        }
        if (!is_array($decoded) || array_is_list($decoded)) {
            throw $this->annotate(new McpException(
                'the MCP server sent a message that is not a JSON-RPC message',
                method: $method,
            ));
        }

        return $decoded;
    }

    /**
     * Answers a request the server sent this client, and records a
     * notification.
     *
     * @param array<string, mixed> $message
     */
    private function handleServerMessage(array $message): void
    {
        $method = (string) $message['method'];
        if (array_key_exists('id', $message)) {
            // This client exposes no server-facing features (no roots, no
            // sampling), so the honest answer is "no such method" instead of
            // silence, which would leave the server waiting.
            $this->connection->write([
                'jsonrpc' => '2.0',
                'id' => $message['id'],
                'error' => ['code' => -32601, 'message' => sprintf('no such method: %s', $method)],
            ]);

            return;
        }
        $this->notifications[] = $message;
    }

    /**
     * Adds the evidence a failure carries: the argv, the executable, the tail
     * of standard error, and the exit code once the server is gone.
     *
     * @param list<string> $command
     */
    private function annotate(McpException $failure, array $command = [], ?\Throwable $previous = null): McpException
    {
        $this->connection->drainAvailableStderr();
        $stderr = $this->connection->stderrTail();
        // The child's terminal status is captured the first time it is seen
        // gone, so this reads the answer instead of asking a second time. A
        // server that has just closed its standard output may not be reaped
        // yet, so a failure caused by that close gives it a bounded moment: the
        // exit code is part of the evidence a caller reads.
        $deadline = microtime(true) + self::EXIT_EVIDENCE_WAIT;
        while (microtime(true) < $deadline && $this->process->isRunning()) {
            usleep(2000);
        }
        $class = $failure instanceof McpTimeoutException ? McpTimeoutException::class : McpException::class;

        return new $class(
            $failure->getMessage(),
            errorCode: $failure->errorCode,
            method: $failure->method,
            data: $failure->data,
            command: $command === [] ? $this->process->command : $command,
            binaryPath: $this->process->executable,
            exitCode: $this->process->exitCode(),
            stderr: $stderr,
            previous: $previous ?? $failure->getPrevious(),
        );
    }

    private static function formatSeconds(float $seconds): string
    {
        return rtrim(rtrim(number_format($seconds, 2, '.', ''), '0'), '.');
    }
}
