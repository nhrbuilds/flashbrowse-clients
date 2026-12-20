<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Tests;

use Nhrbuilds\Flashbrowse\Internal\Commands;
use Nhrbuilds\Flashbrowse\Options\ActOptions;
use Nhrbuilds\Flashbrowse\Options\BenchOptions;
use Nhrbuilds\Flashbrowse\Options\DoctorOptions;
use Nhrbuilds\Flashbrowse\Options\DumpOptions;
use Nhrbuilds\Flashbrowse\Options\McpOptions;
use Nhrbuilds\Flashbrowse\Options\OpenOptions;
use Nhrbuilds\Flashbrowse\Options\OutlineOptions;
use Nhrbuilds\Flashbrowse\Options\SetupOptions;
use Nhrbuilds\Flashbrowse\Options\StatsOptions;
use Nhrbuilds\Flashbrowse\Options\TreeOptions;
use PHPUnit\Framework\Attributes\DataProvider;
use PHPUnit\Framework\Attributes\Test;

/**
 * How a value becomes argv entries, and what "set" means.
 *
 * PHP reads '' and '0' and 0 as false, so every renderer here tests `!== null`
 * rather than truthiness; these cases are what keeps that honest.
 */
final class OptionSemanticsTest extends TestCase
{
    /** The flags whose value is free text. */
    private const TEXT_FLAGS = [
        '--chrome-path', '--firefox-path', '--wss-ca-file', '--session-id', '--cdp-url',
        '--bidi-url', '--user-data-dir', '--storage-state-root', '--file-root', '--out',
        '--section', '--value',
    ];

    /** The flags whose value is a number. */
    private const NUMBER_FLAGS = ['--max-depth', '--target', '--auto-outline-tokens', '--min-words', '--limit'];

    /**
     * The command that accepts each flag, for the flags the rendering command
     * would not carry itself.
     *
     * @var array<string, string>
     */
    private const OWNER = [
        '--value' => 'act',
        '--section' => 'open',
        '--auto-outline-tokens' => 'open',
        '--out' => 'open',
        '--session-id' => 'open',
        '--cdp-url' => 'open',
        '--bidi-url' => 'open',
        '--user-data-dir' => 'open',
        '--storage-state-root' => 'mcp',
        '--file-root' => 'mcp',
        '--max-depth' => 'open',
        '--target' => 'open',
        '--min-words' => 'dump',
        '--limit' => 'stats',
        '--format' => 'dump',
        '--action' => 'act',
        '--chrome' => 'setup',
    ];

    /**
     * @return iterable<string, array{string, string}>
     */
    public static function textChallenges(): iterable
    {
        foreach (self::TEXT_FLAGS as $flag) {
            foreach (['', '-x', 'a b', 'naïve', '0'] as $value) {
                yield $flag . ' ' . var_export($value, true) => [$flag, $value];
            }
        }
    }

    /**
     * A value that could read as a flag is joined to its flag, so the native
     * parser cannot mistake it for the next flag.
     */
    #[Test]
    #[DataProvider('textChallenges')]
    public function a_text_value_is_rendered_and_never_read_as_a_flag(string $flag, string $value): void
    {
        $argv = $this->argvWith('open', [$flag => $value]);
        if ($value === '' || str_starts_with($value, '-')) {
            self::assertContains($flag . '=' . $value, $argv, 'a value that could read as a flag must be joined');

            return;
        }
        $index = array_search($flag, $argv, true);
        self::assertIsInt($index, $flag . ' was not rendered: ' . implode(' ', $argv));
        self::assertSame($value, $argv[$index + 1], 'the value must be its own entry, unchanged');
    }

    /**
     * @return iterable<string, array{string, int}>
     */
    public static function numberChallenges(): iterable
    {
        foreach (self::NUMBER_FLAGS as $flag) {
            foreach ([0, -1, 2100000000] as $value) {
                yield $flag . ' ' . $value => [$flag, $value];
            }
        }
    }

    #[Test]
    #[DataProvider('numberChallenges')]
    public function a_number_is_rendered_including_zero_and_a_negative(string $flag, int $value): void
    {
        $argv = $this->argvWith('open', [$flag => $value]);
        if ($value < 0) {
            self::assertContains($flag . '=' . $value, $argv, 'a negative number must be joined');

            return;
        }
        $index = array_search($flag, $argv, true);
        self::assertIsInt($index, $flag . ' was not rendered for the value ' . $value);
        self::assertSame((string) $value, $argv[$index + 1], 'zero is a value, not an absence');
    }

    #[Test]
    public function an_explicit_boolean_is_always_joined(): void
    {
        $off = FlagPlan::argv('doctor', ['--no-sandbox' => 'false', '--allow-file' => 'false']);
        self::assertContains('--no-sandbox=false', $off);
        self::assertContains('--allow-file=false', $off);
        $on = FlagPlan::argv('doctor', ['--no-sandbox' => true, '--allow-file' => true]);
        self::assertContains('--no-sandbox=true', $on);
        self::assertContains('--allow-file=true', $on);
    }

    #[Test]
    public function an_unset_boolean_renders_nothing(): void
    {
        $argv = FlagPlan::argv('doctor');
        foreach (['--no-sandbox', '--allow-file', '--text-only', '--full-render', '--verbose', '--wss-insecure'] as $flag) {
            self::assertNotContains($flag, $argv, $flag . ' was rendered although it was never set');
        }
    }

    #[Test]
    public function the_open_argument_order_is_the_documented_one(): void
    {
        $options = new OpenOptions(
            sessionId: 'a-session',
            cdpUrl: 'http://127.0.0.1:9222',
            bidiUrl: 'ws://127.0.0.1:9223/session',
            userDataDir: '/tmp/profile',
            tree: new TreeOptions(
                geometry: true,
                maxDepth: 3,
                target: 4,
                out: '/tmp/tree.txt',
                outline: new OutlineOptions(outline: true, autoOutlineTokens: 500, section: 'main'),
            ),
        );
        self::assertSame([
            'open', 'https://example.com/',
            '--session-id', 'a-session',
            '--cdp-url', 'http://127.0.0.1:9222',
            '--bidi-url', 'ws://127.0.0.1:9223/session',
            '--user-data-dir', '/tmp/profile',
            '--geometry',
            '--max-depth', '3',
            '--target', '4',
            '--out', '/tmp/tree.txt',
            '--auto-outline-tokens', '500',
            '--section', 'main',
            '--outline',
        ], Commands::open('https://example.com/', $options));
    }

    #[Test]
    public function the_act_argument_order_is_the_documented_one(): void
    {
        $options = new ActOptions(
            sessionId: 'a-session',
            action: 'fill',
            value: 'a value',
            outline: new OutlineOptions(outline: true, autoOutlineTokens: 700, section: 'form'),
        );
        self::assertSame([
            'act', '9',
            '--session-id', 'a-session',
            '--action', 'fill',
            '--value', 'a value',
            '--auto-outline-tokens', '700',
            '--section', 'form',
            '--outline',
        ], Commands::act(9, $options));
    }

    #[Test]
    public function the_act_command_never_renders_a_tree_flag_it_does_not_accept(): void
    {
        $argv = Commands::act(1, new ActOptions(sessionId: 'a-session'));
        foreach (['--geometry', '--max-depth', '--target', '--out'] as $flag) {
            self::assertNotContains($flag, $argv);
        }
    }

    #[Test]
    public function the_dump_argument_order_is_the_documented_one(): void
    {
        $options = new DumpOptions(
            format: 'axtree',
            noPrune: true,
            strict: true,
            minWords: 2,
            tree: new TreeOptions(geometry: true, maxDepth: 5),
        );
        self::assertSame([
            'dump', 'https://example.com/',
            '--format', 'axtree',
            '--min-words', '2',
            '--no-prune',
            '--strict',
            '--geometry',
            '--max-depth', '5',
        ], Commands::dump('https://example.com/', $options));
    }

    #[Test]
    public function the_remaining_commands_render_the_documented_order(): void
    {
        self::assertSame(['bench', 'https://a.example/', 'https://b.example/', '--geometry'], Commands::bench(
            ['https://a.example/', 'https://b.example/'],
            new BenchOptions(geometry: true),
        ));
        self::assertSame(['setup', '--chrome', 'full', '--force'], Commands::setup(
            new SetupOptions(force: true, chrome: 'full'),
        ));
        self::assertSame(['doctor', '--json'], Commands::doctor(new DoctorOptions(json: true)));
        self::assertSame(['stats', '--limit', '10', '--json'], Commands::stats(new StatsOptions(limit: 10, json: true)));
        self::assertSame(['update', '--check'], Commands::updateCheck());
        self::assertSame(['close', '--session-id', 'a-session'], Commands::close('a-session'));
        self::assertSame([
            'mcp',
            '--cdp-url', 'http://127.0.0.1:9222',
            '--bidi-url', 'ws://127.0.0.1:9223/session',
            '--user-data-dir', '/tmp/profile',
            '--storage-state-root', '/tmp/state',
            '--file-root', '/tmp/files',
        ], Commands::mcp(new McpOptions(
            cdpUrl: 'http://127.0.0.1:9222',
            bidiUrl: 'ws://127.0.0.1:9223/session',
            userDataDir: '/tmp/profile',
            storageStateRoot: '/tmp/state',
            fileRoot: '/tmp/files',
        )));
    }

    #[Test]
    public function an_empty_session_id_is_a_value_the_open_forwards(): void
    {
        self::assertSame(['open', 'https://example.com/', '--session-id='], Commands::open(
            'https://example.com/',
            new OpenOptions(sessionId: ''),
        ));
    }

    #[Test]
    public function close_requires_a_session_id(): void
    {
        $this->expectException(\ValueError::class);
        $this->expectExceptionMessage('close requires a session id');
        Commands::close('');
    }

    #[Test]
    public function act_requires_a_session_id(): void
    {
        $this->expectException(\ValueError::class);
        $this->expectExceptionMessage('act requires a session id');
        Commands::act(1, new ActOptions(sessionId: ''));
    }

    #[Test]
    public function a_negative_output_limit_is_refused(): void
    {
        $this->expectException(\ValueError::class);
        $this->expectExceptionMessage('maxOutputBytes must not be negative');
        new \Nhrbuilds\Flashbrowse\Options\RunOptions(maxOutputBytes: -1);
    }

    #[Test]
    public function a_zero_timeout_is_refused_rather_than_read_as_no_timeout(): void
    {
        $this->expectException(\ValueError::class);
        $this->expectExceptionMessage('timeoutSeconds must be greater than zero');
        new \Nhrbuilds\Flashbrowse\Options\RunOptions(timeoutSeconds: 0.0);
    }

    /**
     * A choice the binary does not accept is refused before anything runs, and
     * the message names every value it does accept.
     *
     * @return iterable<string, array{string, string}>
     */
    public static function invalidChoices(): iterable
    {
        yield 'engine' => ['--engine', 'webkit'];
        yield 'chrome-variant' => ['--chrome-variant', 'headless'];
        yield 'resource-policy' => ['--resource-policy', 'everything'];
        yield 'stealth-profile' => ['--stealth-profile', 'android'];
        yield 'log-format' => ['--log-format', 'xml'];
        yield 'tree-format' => ['--tree-format', 'yaml'];
        yield 'dump format' => ['--format', 'html'];
        yield 'act action' => ['--action', 'triple_click'];
    }

    #[Test]
    #[DataProvider('invalidChoices')]
    public function an_invalid_choice_is_refused_before_spawning(string $flag, string $value): void
    {
        $allowed = FlagPlan::valueFor($flag);
        $this->expectException(\ValueError::class);
        $this->expectExceptionMessage($flag);
        foreach ($allowed as $candidate) {
            $this->expectExceptionMessage($candidate);
        }
        $this->argvWith('open', [$flag => $value]);
    }

    #[Test]
    public function a_refused_choice_names_the_value_it_received(): void
    {
        try {
            $this->argvWith('open', ['--engine' => 'webkit']);
            self::fail('an unusable engine was accepted');
        } catch (\ValueError $failure) {
            self::assertStringContainsString('webkit', $failure->getMessage());
        }
    }

    #[Test]
    public function no_process_is_started_when_a_choice_is_refused(): void
    {
        $this->fakeMode('args');
        $this->expectException(\ValueError::class);
        try {
            $this->fakeClient(['engine' => 'webkit'])->doctor();
        } finally {
            self::assertSame([], $this->recordedRuns(), 'the fake was run although no argv should have been built');
        }
    }

    /**
     * The argv of one command with the given flags set.
     *
     * @param array<string, string|int|bool> $set
     * @return list<string>
     */
    private function argvWith(string $command, array $set): array
    {
        // A flag is rendered on a command that accepts it, so a challenge case
        // never fails for a reason other than the value under test.
        $first = (string) array_key_first($set);
        $owner = self::OWNER[$first] ?? $command;

        return FlagPlan::argv($owner, $set);
    }
}
