<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse;

use Nhrbuilds\Flashbrowse\Exception\FlashbrowseException;
use Nhrbuilds\Flashbrowse\Options\SpawnOptions;

/**
 * The `flashbrowse-php` command line: a passthrough to the native CLI.
 *
 * It forwards its arguments unchanged, gives the child this process's own
 * standard streams, and exits with the child's exit code. `update` without
 * --check is refused, because this package owns the binary it installed.
 */
final class Console
{
    /** The subcommands the native CLI defines. */
    public const COMMANDS = [
        'mcp', 'open', 'act', 'dump', 'bench', 'setup', 'doctor', 'stats', 'update', 'close',
    ];

    /** The global flags that consume the following argument. */
    public const VALUE_FLAGS = [
        '--engine', '--chrome-path', '--firefox-path', '--chrome-variant', '--resource-policy',
        '--stealth-profile', '--log-format', '--tree-format', '--wss-ca-file',
    ];

    /**
     * @param list<string> $args The arguments after the program name.
     * @param resource $stderr
     */
    public static function main(array $args, mixed $stderr = null): int
    {
        $stderr ??= STDERR;
        if (self::isUpdateCommand($args) && !self::requestsHelp($args) && !in_array('--check', $args, true)) {
            fwrite($stderr, 'flashbrowse: ' . Flashbrowse::UPDATE_HINT . "\n");

            return 1;
        }
        $client = new Flashbrowse();
        try {
            $child = $client->spawn($args, new SpawnOptions(inherit: true));
        } catch (FlashbrowseException $failure) {
            fwrite($stderr, 'flashbrowse: ' . $failure->summary() . "\n");

            return 1;
        }
        self::forwardSignals($child);
        $exitCode = $child->wait();
        $child->close();

        return $exitCode ?? 1;
    }

    /**
     * Whether the command word of these arguments is `update`, so that a value
     * such as "firefox" is not mistaken for it.
     *
     * @param list<string> $args
     */
    public static function isUpdateCommand(array $args): bool
    {
        $index = 0;
        $count = count($args);
        while ($index < $count) {
            $argument = $args[$index];
            if (in_array($argument, self::COMMANDS, true)) {
                return $argument === 'update';
            }
            if (in_array($argument, self::VALUE_FLAGS, true)) {
                $index += 2;
                continue;
            }
            if ($argument === '' || !str_starts_with($argument, '-')) {
                return false;
            }
            $index++;
        }

        return false;
    }

    /**
     * @param list<string> $args
     */
    public static function requestsHelp(array $args): bool
    {
        return in_array('--help', $args, true) || in_array('-h', $args, true);
    }

    /**
     * Forwards an interrupt to the child when this process can catch one.
     */
    private static function forwardSignals(mixed $child): void
    {
        if (!function_exists('pcntl_signal') || !function_exists('pcntl_async_signals')) {
            return;
        }
        pcntl_async_signals(true);
        foreach ([SIGINT, SIGTERM] as $signal) {
            pcntl_signal($signal, static function (int $received) use ($child): void {
                $child->signal($received);
            });
        }
    }
}
