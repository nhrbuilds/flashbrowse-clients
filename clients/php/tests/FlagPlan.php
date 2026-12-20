<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Tests;

use Nhrbuilds\Flashbrowse\Flashbrowse;
use Nhrbuilds\Flashbrowse\Internal\Commands;
use Nhrbuilds\Flashbrowse\Options\ActOptions;
use Nhrbuilds\Flashbrowse\Options\BenchOptions;
use Nhrbuilds\Flashbrowse\Options\ClientOptions;
use Nhrbuilds\Flashbrowse\Options\DoctorOptions;
use Nhrbuilds\Flashbrowse\Options\DumpOptions;
use Nhrbuilds\Flashbrowse\Options\McpOptions;
use Nhrbuilds\Flashbrowse\Options\OpenOptions;
use Nhrbuilds\Flashbrowse\Options\OutlineOptions;
use Nhrbuilds\Flashbrowse\Options\SetupOptions;
use Nhrbuilds\Flashbrowse\Options\StatsOptions;
use Nhrbuilds\Flashbrowse\Options\TreeOptions;

/**
 * One place that turns "this command, with this flag set" into the options the
 * typed API takes, so the flag matrix can be derived from the spec instead of
 * written by hand.
 *
 * A flag the spec gains and this map does not know is an error, not a silent
 * pass: that is what makes the matrix a gate rather than a snapshot.
 */
final class FlagPlan
{
    /** The flags that are not typed options: the passthrough carries them. */
    public const PASSTHROUGH_FLAGS = ['--help', '--version'];

    /** The flags the client always sends, so "unset" cannot mean "absent". */
    public const ALWAYS_FLAGS = ['--check'];

    /**
     * The flags a command's own usage line requires, so the only thing "unset"
     * can mean for them is a refusal to build the command.
     *
     * @var array<string, list<string>>
     */
    public const REQUIRED_FLAGS = [
        'act' => ['--session-id'],
        'close' => ['--session-id'],
    ];

    /**
     * A sample value for each flag that takes one.
     *
     * @var array<string, string|int>
     */
    public const SAMPLE = [
        '--engine' => 'firefox',
        '--chrome-path' => '/opt/chrome/chrome',
        '--firefox-path' => '/opt/firefox/firefox',
        '--chrome-variant' => 'full',
        '--resource-policy' => 'text-only',
        '--stealth-profile' => 'windows',
        '--wss-ca-file' => '/etc/ssl/test-ca.pem',
        '--log-format' => 'json',
        '--tree-format' => 'compact',
        '--session-id' => 'work-session',
        '--cdp-url' => 'http://127.0.0.1:9222',
        '--bidi-url' => 'ws://127.0.0.1:9223/session',
        '--user-data-dir' => '/tmp/fb-profile',
        '--storage-state-root' => '/tmp/fb-state',
        '--file-root' => '/tmp/fb-files',
        '--max-depth' => 4,
        '--target' => 7,
        '--out' => '/tmp/tree.txt',
        '--auto-outline-tokens' => 2500,
        '--section' => 'main-nav',
        '--page' => 40,
        '--action' => 'fill',
        '--value' => 'hello world',
        '--format' => 'markdown',
        '--min-words' => 3,
        '--chrome' => 'full',
        '--limit' => 25,
    ];

    /** The flags that carry no value. */
    public const SWITCHES = [
        '--text-only', '--full-render', '--wss-insecure', '--verbose', '--no-sandbox',
        '--allow-file', '--geometry', '--outline', '--no-prune', '--strict', '--force',
        '--json', '--check', '--help', '--version',
    ];

    /**
     * The sample value for a flag: a switch is true, a value flag is its
     * sample.
     */
    public static function sampleValue(string $flag): string|int|bool
    {
        if (in_array($flag, self::SWITCHES, true)) {
            return true;
        }
        self::assertKnownValueFlag($flag);

        return self::SAMPLE[$flag];
    }

    /**
     * The argv a command runs when exactly the given flags are set.
     *
     * @param array<string, string|int|bool> $set
     * @return list<string>
     */
    public static function argv(string $command, array $set = []): array
    {
        $client = self::client($set);

        return $client->argvFor(self::commandArgs($command, $set));
    }

    /**
     * A client whose global flags come from the given set.
     *
     * @param array<string, string|int|bool> $set
     */
    public static function client(array $set = []): Flashbrowse
    {
        return new Flashbrowse(new ClientOptions(
            binaryPath: '/nonexistent/flashbrowse-for-rendering',
            engine: self::value($set, '--engine'),
            chromePath: self::value($set, '--chrome-path'),
            firefoxPath: self::value($set, '--firefox-path'),
            chromeVariant: self::value($set, '--chrome-variant'),
            textOnly: (bool) ($set['--text-only'] ?? false),
            fullRender: (bool) ($set['--full-render'] ?? false),
            resourcePolicy: self::value($set, '--resource-policy'),
            stealthProfile: self::value($set, '--stealth-profile'),
            wssCaFile: self::value($set, '--wss-ca-file'),
            wssInsecure: (bool) ($set['--wss-insecure'] ?? false),
            noSandbox: self::boolean($set, '--no-sandbox'),
            allowFile: self::boolean($set, '--allow-file'),
            verbose: (bool) ($set['--verbose'] ?? false),
            logFormat: self::value($set, '--log-format'),
            treeFormat: self::value($set, '--tree-format'),
        ));
    }

    /**
     * The flags a command's usage line requires.
     *
     * @return list<string>
     */
    public static function requiredFlags(string $command): array
    {
        return self::REQUIRED_FLAGS[$command] ?? [];
    }

    /**
     * The argv a command would run with one flag forced empty, which is how a
     * required flag is left out.
     *
     * @return list<string>
     * @throws \ValueError When the command refuses to be built without it.
     */
    public static function argvWithEmpty(string $command, string $flag): array
    {
        return self::client()->argvFor(self::commandArgs($command, [$flag => '']));
    }

    /**
     * The command's own arguments, which the global flags never reach.
     *
     * @param array<string, string|int|bool> $set
     * @return list<string>
     */
    public static function commandArgs(string $command, array $set = []): array
    {
        $tree = new TreeOptions(
            geometry: (bool) ($set['--geometry'] ?? false),
            maxDepth: self::int($set, '--max-depth'),
            target: self::int($set, '--target'),
            out: self::value($set, '--out'),
            outline: new OutlineOptions(
                outline: (bool) ($set['--outline'] ?? false),
                autoOutlineTokens: self::int($set, '--auto-outline-tokens'),
                section: self::value($set, '--section'),
                page: self::int($set, '--page'),
            ),
        );

        return match ($command) {
            'mcp' => Commands::mcp(new McpOptions(
                cdpUrl: self::value($set, '--cdp-url'),
                bidiUrl: self::value($set, '--bidi-url'),
                userDataDir: self::value($set, '--user-data-dir'),
                storageStateRoot: self::value($set, '--storage-state-root'),
                fileRoot: self::value($set, '--file-root'),
            )),
            'open' => Commands::open('https://example.com/', new OpenOptions(
                sessionId: self::value($set, '--session-id'),
                cdpUrl: self::value($set, '--cdp-url'),
                bidiUrl: self::value($set, '--bidi-url'),
                userDataDir: self::value($set, '--user-data-dir'),
                tree: $tree,
            )),
            'act' => Commands::act(3, new ActOptions(
                sessionId: self::value($set, '--session-id') ?? 'work-session',
                action: self::value($set, '--action'),
                value: self::value($set, '--value'),
                outline: $tree->outline,
            )),
            'dump' => Commands::dump('https://example.com/', new DumpOptions(
                format: self::value($set, '--format'),
                noPrune: (bool) ($set['--no-prune'] ?? false),
                strict: (bool) ($set['--strict'] ?? false),
                minWords: self::int($set, '--min-words'),
                tree: $tree,
            )),
            'bench' => Commands::bench(['https://example.com/'], new BenchOptions(
                geometry: (bool) ($set['--geometry'] ?? false),
            )),
            'setup' => Commands::setup(new SetupOptions(
                force: (bool) ($set['--force'] ?? false),
                chrome: self::value($set, '--chrome'),
            )),
            'doctor' => Commands::doctor(new DoctorOptions(json: (bool) ($set['--json'] ?? false))),
            'stats' => Commands::stats(new StatsOptions(
                limit: self::int($set, '--limit'),
                json: (bool) ($set['--json'] ?? false),
            )),
            'update' => Commands::updateCheck(),
            'close' => Commands::close(self::value($set, '--session-id') ?? 'work-session'),
        };
    }

    /**
     * The flags the spec says a command accepts, in the order it lists them.
     *
     * @return list<string>
     */
    public static function specFlags(string $command): array
    {
        $spec = TestCase::spec('cli-flags.json');
        $flags = [];
        foreach ($spec['commands'][$command]['flags'] as $entry) {
            $flags[] = (string) $entry['name'];
        }

        return $flags;
    }

    /**
     * The values the spec says a flag accepts, or an empty list when it
     * constrains none.
     *
     * @return list<string>
     */
    public static function valueFor(string $flag): array
    {
        $spec = TestCase::spec('cli-flags.json');
        foreach ($spec['global']['flags'] as $entry) {
            if ($entry['name'] === $flag) {
                return array_map(strval(...), $entry['possible_values']);
            }
        }
        foreach ($spec['commands'] as $definition) {
            foreach ($definition['flags'] as $entry) {
                if ($entry['name'] === $flag) {
                    return array_map(strval(...), $entry['possible_values']);
                }
            }
        }

        return [];
    }

    /**
     * The flags the spec lists for the global group.
     *
     * @return list<string>
     */
    public static function globalFlags(): array
    {
        $spec = TestCase::spec('cli-flags.json');
        $flags = [];
        foreach ($spec['global']['flags'] as $entry) {
            $flags[] = (string) $entry['name'];
        }

        return $flags;
    }

    /**
     * Every flag the spec knows about, from both groups.
     *
     * @return list<string>
     */
    public static function allSpecFlags(): array
    {
        $flags = self::globalFlags();
        $spec = TestCase::spec('cli-flags.json');
        foreach (array_keys($spec['commands']) as $command) {
            foreach (self::specFlags((string) $command) as $flag) {
                $flags[$flag] = $flag;
            }
        }

        return array_values(array_unique($flags));
    }

    /**
     * @param array<string, string|int|bool> $set
     */
    private static function value(array $set, string $flag): ?string
    {
        $value = $set[$flag] ?? null;

        return is_string($value) ? $value : null;
    }

    /**
     * @param array<string, string|int|bool> $set
     */
    private static function int(array $set, string $flag): ?int
    {
        $value = $set[$flag] ?? null;

        return is_int($value) ? $value : null;
    }

    /**
     * @param array<string, string|int|bool> $set
     */
    private static function boolean(array $set, string $flag): ?bool
    {
        $value = $set[$flag] ?? null;
        if (is_bool($value)) {
            return $value;
        }
        if (is_string($value)) {
            return match ($value) {
                'true' => true,
                'false' => false,
                default => null,
            };
        }

        return null;
    }

    private static function assertKnownValueFlag(string $flag): void
    {
        if (!array_key_exists($flag, self::SAMPLE)) {
            throw new \LogicException(sprintf('the flag matrix has no sample value for %s', $flag));
        }
    }
}
