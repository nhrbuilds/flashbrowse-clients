<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Tests;

/**
 * A release server on a loopback port, serving a directory of archives.
 *
 * It is `php -S`, so the download path a test exercises is a real HTTP request
 * with a real status code and a real body, which is what the verifier reads.
 */
final class ReleaseServer
{
    /** @var resource|null */
    private mixed $process = null;

    /** @var array<int, resource> */
    private array $pipes = [];

    private int $port;

    /**
     * @param string|null $router A router script every request goes through, for a
     *                            server that answers paths instead of serving files.
     */
    public function __construct(private readonly string $root, private readonly ?string $router = null)
    {
        if (!is_dir($this->root) && !mkdir($this->root, 0755, true) && !is_dir($this->root)) {
            throw new \RuntimeException('could not create the release directory');
        }
        $this->port = self::freePort();
        $command = [PHP_BINARY, '-S', '127.0.0.1:' . $this->port, '-t', $this->root];
        if ($this->router !== null) {
            $command[] = $this->router;
        }
        $descriptors = [0 => ['pipe', 'r'], 1 => ['pipe', 'w'], 2 => ['pipe', 'w']];
        $pipes = [];
        $process = proc_open($command, $descriptors, $pipes, $this->root);
        if (!is_resource($process)) {
            throw new \RuntimeException('could not start the release server');
        }
        $this->process = $process;
        $this->pipes = $pipes;
        $deadline = microtime(true) + 5.0;
        while (microtime(true) < $deadline) {
            $socket = @fsockopen('127.0.0.1', $this->port, $error, $message, 0.1);
            if (is_resource($socket)) {
                fclose($socket);

                return;
            }
            usleep(20000);
        }

        throw new \RuntimeException('the release server did not start');
    }

    public function baseUrl(): string
    {
        return 'http://127.0.0.1:' . $this->port;
    }

    public function port(): int
    {
        return $this->port;
    }

    public function put(string $name, string $contents): string
    {
        file_put_contents($this->root . '/' . $name, $contents);

        return $name;
    }

    public function stop(): void
    {
        foreach ($this->pipes as $pipe) {
            if (is_resource($pipe)) {
                fclose($pipe);
            }
        }
        $this->pipes = [];
        if (is_resource($this->process)) {
            proc_terminate($this->process, 15);
            proc_close($this->process);
            $this->process = null;
        }
    }

    public function __destruct()
    {
        $this->stop();
    }

    public static function freePort(): int
    {
        $socket = stream_socket_server('tcp://127.0.0.1:0', $error, $message);
        if ($socket === false) {
            throw new \RuntimeException('could not find a free port: ' . $message);
        }
        $name = stream_socket_get_name($socket, false);
        fclose($socket);
        $parts = explode(':', (string) $name);

        return (int) end($parts);
    }
}
