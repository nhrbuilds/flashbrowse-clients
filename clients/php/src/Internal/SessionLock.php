<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Internal;

/**
 * An exclusive open lock for one session id.
 *
 * The lock is restamped by whichever command holds it, through Runner's tick
 * callback: a lock whose owner is gone is stolen by the next process, and one
 * whose owner is still working must not be.
 */
final class SessionLock
{
    private bool $released = false;

    public function __construct(
        private readonly string $path,
        private readonly string $token,
    ) {
    }

    public function path(): string
    {
        return $this->path;
    }

    public function token(): string
    {
        return $this->token;
    }

    /**
     * Restamps the lock, while this holder still owns it.
     */
    public function touch(): void
    {
        if ($this->released) {
            return;
        }
        $contents = @file_get_contents($this->path);
        if ($contents === false) {
            return;
        }
        $record = json_decode($contents, true);
        if (!is_array($record) || ($record['token'] ?? '') !== $this->token) {
            return;
        }
        @touch($this->path);
    }

    /**
     * Drops the lock, but only while this holder still owns it.
     */
    public function release(): void
    {
        if ($this->released) {
            return;
        }
        $this->released = true;
        $contents = @file_get_contents($this->path);
        if ($contents === false) {
            return;
        }
        $record = json_decode($contents, true);
        if (is_array($record) && ($record['token'] ?? '') === $this->token) {
            @unlink($this->path);
        }
    }

    public function __destruct()
    {
        $this->release();
    }
}
