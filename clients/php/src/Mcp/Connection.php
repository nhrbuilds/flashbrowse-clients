<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Mcp;

use Nhrbuilds\Flashbrowse\Exception\McpException;
use Nhrbuilds\Flashbrowse\Exception\McpTimeoutException;
use Nhrbuilds\Flashbrowse\Internal\Tail;

/**
 * Newline-delimited JSON-RPC 2.0 over a child's standard streams.
 *
 * This is the part of the client PHP has no library for: the language has no
 * MCP SDK, so the framing, the byte limits, and the deadline handling are here.
 *
 * Three details are worth stating because each one is a bug if it is missing:
 *
 * - The limit on an incoming line is checked while the line is assembled, so an
 *   oversized message fails the connection instead of being buffered whole.
 * - Standard error is drained in the same wait loop as standard output. The
 *   native server logs there, and a pipe nobody reads fills up and blocks the
 *   server.
 * - A deadline is enforced with stream_select on this process's side, so a
 *   request that times out leaves the connection usable instead of killing it.
 */
final class Connection
{
    private const CHUNK = 65536;

    private string $buffer = '';

    private ?Tail $tail = null;

    private bool $eof = false;

    private bool $closed = false;

    /**
     * @param resource $stdin The writable end of the child's standard input.
     * @param resource $stdout The readable end of the child's standard output.
     * @param resource|null $stderr The readable end of the child's standard error.
     */
    public function __construct(
        private mixed $stdin,
        private mixed $stdout,
        private mixed $stderr,
        private readonly int $maxReadLineBytes,
        private readonly int $maxWriteLineBytes,
    ) {
        stream_set_blocking($this->stdout, false);
        if (is_resource($this->stderr)) {
            stream_set_blocking($this->stderr, false);
        }
    }

    /**
     * Writes one message as a single line.
     *
     * @param array<string, mixed> $message
     * @throws McpException When the message would pass the outgoing line limit.
     */
    public function write(array $message): void
    {
        if ($this->closed) {
            throw new McpException('the MCP server connection is closed', method: (string) ($message['method'] ?? ''));
        }
        $this->drainAvailableStderr();
        $encoded = json_encode($message, JSON_UNESCAPED_SLASHES | JSON_UNESCAPED_UNICODE);
        if ($encoded === false) {
            throw new McpException('the MCP message could not be encoded as JSON', method: (string) ($message['method'] ?? ''));
        }
        if (strlen($encoded) + 1 > $this->maxWriteLineBytes) {
            throw new McpException(
                sprintf('MCP message exceeds the %d byte line limit', $this->maxWriteLineBytes),
                method: (string) ($message['method'] ?? ''),
            );
        }
        $written = @fwrite($this->stdin, $encoded . "\n");
        if ($written === false || $written !== strlen($encoded) + 1) {
            throw new McpException(
                sprintf('the MCP server connection closed while writing %s', (string) ($message['method'] ?? 'a message')),
                method: (string) ($message['method'] ?? ''),
            );
        }
        fflush($this->stdin);
    }

    /**
     * Reads one line, waiting no longer than the deadline.
     *
     * @param float $deadline An absolute microtime(true) value.
     * @return string|null The line without its terminator, or null at end of stream.
     * @throws McpTimeoutException When the deadline passes first.
     * @throws McpException When a line passes the limit or the stream ends mid line.
     */
    public function readLine(float $deadline): ?string
    {
        while (true) {
            $newline = strpos($this->buffer, "\n");
            if ($newline !== false) {
                $line = substr($this->buffer, 0, $newline);
                $this->buffer = substr($this->buffer, $newline + 1);

                return rtrim($line, "\r");
            }
            if (strlen($this->buffer) > $this->maxReadLineBytes) {
                throw new McpException(sprintf('MCP server message exceeds the %d byte line limit', $this->maxReadLineBytes));
            }
            if ($this->eof) {
                if (trim($this->buffer) === '') {
                    return null;
                }

                throw new McpException('the MCP server ended stdout with an incomplete protocol line');
            }
            $this->waitForData($deadline);
            $chunk = @fread($this->stdout, self::CHUNK);
            if ($chunk === false) {
                throw new McpException('the MCP server connection failed while reading');
            }
            if ($chunk === '') {
                if (feof($this->stdout)) {
                    $this->eof = true;
                }
                continue;
            }
            $this->buffer .= $chunk;
        }
    }

    /**
     * The tail of what the server wrote to standard error.
     */
    public function stderrTail(): string
    {
        return $this->tail === null ? '' : $this->tail->text();
    }

    /**
     * Returns once one of the streams has data, or throws when the deadline
     * passes first.
     *
     * @throws McpTimeoutException
     */
    private function waitForData(float $deadline): void
    {
        while (true) {
            $remaining = $deadline - microtime(true);
            if ($remaining <= 0) {
                throw new McpTimeoutException('the MCP server did not answer within its timeout');
            }
            $read = [$this->stdout];
            if (is_resource($this->stderr)) {
                $read[] = $this->stderr;
            }
            $write = null;
            $except = null;
            $seconds = (int) floor($remaining);
            $micro = (int) round(($remaining - $seconds) * 1_000_000);
            $ready = @stream_select($read, $write, $except, $seconds, $micro);
            if ($ready === false) {
                // Interrupted by a signal: the deadline check above decides.
                continue;
            }
            if ($ready === 0) {
                continue;
            }
            foreach ($read as $stream) {
                // Standard error is drained here, in the same loop, so the
                // server can never block on a full log pipe.
                $this->drainStderr($stream);
            }
            if (in_array($this->stdout, $read, true) || feof($this->stdout)) {
                return;
            }
        }
    }

    /**
     * Reads whatever standard error holds right now.
     *
     * @param resource $stream
     */
    private function drainStderr(mixed $stream): void
    {
        if (!is_resource($this->stderr) || $stream !== $this->stderr) {
            return;
        }
        while (true) {
            $chunk = @fread($this->stderr, self::CHUNK);
            if (!is_string($chunk) || $chunk === '') {
                return;
            }
            $this->tail ??= new Tail();
            $this->tail->write($chunk);
        }
    }

    /**
     * Reads any standard error that is already waiting, without blocking.
     */
    public function drainAvailableStderr(): void
    {
        if (!is_resource($this->stderr)) {
            return;
        }
        $read = [$this->stderr];
        $write = null;
        $except = null;
        if (@stream_select($read, $write, $except, 0, 0) > 0) {
            $this->drainStderr($this->stderr);
        }
    }

    /**
     * Ends the connection: stdin is closed so the server sees end of stream,
     * and both read ends are released. The child is ended by the caller.
     */
    public function close(): void
    {
        if ($this->closed) {
            return;
        }
        $this->closed = true;
        if (is_resource($this->stdin)) {
            @fclose($this->stdin);
            $this->stdin = null;
        }
        if (is_resource($this->stdout)) {
            @fclose($this->stdout);
            $this->stdout = null;
        }
        if (is_resource($this->stderr)) {
            @fclose($this->stderr);
            $this->stderr = null;
        }
    }

    /**
     * Whether this connection has been closed.
     */
    public function isClosed(): bool
    {
        return $this->closed;
    }
}
