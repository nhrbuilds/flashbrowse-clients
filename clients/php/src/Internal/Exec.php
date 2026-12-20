<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Internal;

/**
 * One short, trusted child process whose output the client wants.
 *
 * It is only used by the package's own probes (`ldd --version`, `ps`), never
 * for the flashbrowse executable, which always goes through Runner so its
 * output, limit, and signals are handled the way the surface promises.
 */
final class Exec
{
    /**
     * Runs a command and returns its combined output, or null when it could not
     * be run at all or did not answer within the timeout.
     *
     * @param list<string> $argv
     */
    public static function output(array $argv, float $timeoutSeconds = 2.0): ?string
    {
        $descriptors = [
            0 => ['pipe', 'r'],
            1 => ['pipe', 'w'],
            2 => ['pipe', 'w'],
        ];
        $pipes = [];
        $process = @proc_open($argv, $descriptors, $pipes, null, null);
        if (!is_resource($process)) {
            return null;
        }
        foreach ($pipes as $pipe) {
            stream_set_blocking($pipe, false);
        }
        $deadline = microtime(true) + $timeoutSeconds;
        $output = '';
        $open = [1 => $pipes[1], 2 => $pipes[2]];
        while ($open !== [] && microtime(true) < $deadline) {
            $read = array_values($open);
            $write = null;
            $except = null;
            $ready = @stream_select($read, $write, $except, 0, 20000);
            if ($ready === false) {
                break;
            }
            foreach ($open as $index => $pipe) {
                $chunk = fread($pipe, 65536);
                if (is_string($chunk) && $chunk !== '') {
                    $output .= $chunk;
                }
                if (feof($pipe)) {
                    fclose($pipe);
                    unset($open[$index]);
                }
            }
            if ($ready === 0) {
                $status = proc_get_status($process);
                if (!$status['running']) {
                    // One last read of whatever the child left behind.
                    foreach ($open as $index => $pipe) {
                        while (!feof($pipe)) {
                            $chunk = fread($pipe, 65536);
                            if (!is_string($chunk) || $chunk === '') {
                                break;
                            }
                            $output .= $chunk;
                        }
                        fclose($pipe);
                        unset($open[$index]);
                    }
                }
            }
        }
        foreach ($open as $pipe) {
            fclose($pipe);
        }
        if ($open !== []) {
            proc_terminate($process, 9);
        }
        proc_close($process);

        return $output;
    }
}
