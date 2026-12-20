<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Internal;

/**
 * The last few kilobytes of a stream, because standard error is reported in an
 * error rather than returned to a caller.
 *
 * The marker matters: a caller reading a failure's stderr must be able to tell
 * an excerpt from the whole thing.
 */
final class Tail
{
    public const TRUNCATED_PREFIX = "[stderr excerpt truncated]\n";

    private string $buffer = '';

    private int $total = 0;

    public function __construct(private readonly int $capacity = 4000)
    {
    }

    public function write(string $chunk): void
    {
        $this->total += strlen($chunk);
        $this->buffer .= $chunk;
        if (strlen($this->buffer) > $this->capacity * 2) {
            $this->buffer = substr($this->buffer, -$this->capacity);
        }
    }

    /**
     * The excerpt, marked when earlier output was dropped.
     */
    public function text(): string
    {
        $text = $this->buffer;
        $truncated = $this->total > strlen($text);
        if (strlen($text) > $this->capacity) {
            $text = substr($text, -$this->capacity);
            $truncated = true;
        }

        return $truncated ? self::TRUNCATED_PREFIX . $text : $text;
    }

    /**
     * How much was written in total, including what was dropped.
     */
    public function totalBytes(): int
    {
        return $this->total;
    }

    public function reset(): void
    {
        $this->buffer = '';
        $this->total = 0;
    }
}
