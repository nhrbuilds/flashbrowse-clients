<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Tests;

use Nhrbuilds\Flashbrowse\Console;
use Nhrbuilds\Flashbrowse\Exception\BinaryException;
use Nhrbuilds\Flashbrowse\Exception\FlashbrowseException;
use Nhrbuilds\Flashbrowse\Exception\McpException;
use Nhrbuilds\Flashbrowse\Exception\McpTimeoutException;
use Nhrbuilds\Flashbrowse\Exception\OutputLimitException;
use Nhrbuilds\Flashbrowse\Exception\SessionException;
use Nhrbuilds\Flashbrowse\Exception\TimeoutException;
use Nhrbuilds\Flashbrowse\Exception\VerificationException;
use Nhrbuilds\Flashbrowse\Flashbrowse;
use Nhrbuilds\Flashbrowse\Internal\Commands;
use Nhrbuilds\Flashbrowse\Internal\Platform;
use Nhrbuilds\Flashbrowse\Internal\Sessions;
use Nhrbuilds\Flashbrowse\Mcp\McpClient;
use Nhrbuilds\Flashbrowse\Options\ActOptions;
use Nhrbuilds\Flashbrowse\Options\CloseOptions;
use Nhrbuilds\Flashbrowse\Options\McpClientOptions;
use Nhrbuilds\Flashbrowse\Options\OpenOptions;
use Nhrbuilds\Flashbrowse\Options\OutlineOptions;
use Nhrbuilds\Flashbrowse\Options\RunOptions;
use Nhrbuilds\Flashbrowse\Options\TreeOptions;
use Nhrbuilds\Flashbrowse\Pin;
use PHPUnit\Framework\Attributes\Test;

/**
 * spec/conformance.json: one case per promise, implemented here.
 *
 * The last test of this file fails when the contract gains a case with no
 * implementation, so the contract cannot drift away from the suite.
 */
final class ConformanceTest extends TestCase
{
    private ?ReleaseServer $server = null;

    private ?McpClient $mcp = null;

    /** @var list<array{0: resource, 1: int}> */
    private array $children = [];

    protected function tearDown(): void
    {
        foreach ($this->children as [$process, $pid]) {
            if (function_exists('posix_kill')) {
                @posix_kill($pid, 9);
            }
            if (is_resource($process)) {
                proc_close($process);
            }
        }
        $this->children = [];
        $this->mcp?->close();
        $this->mcp = null;
        $this->server?->stop();
        $this->server = null;
        parent::tearDown();
    }

    #[Test]
    public function every_case_in_the_contract_has_an_implementation(): void
    {
        $missing = [];
        foreach (self::spec('conformance.json')['cases'] as $case) {
            if (!method_exists($this, 'case' . $case['id'])) {
                $missing[] = $case['id'] . ' ' . $case['title'];
            }
        }

        self::assertSame([], $missing, 'the contract has cases this suite does not implement');
    }

    #[Test]
    public function caseC01(): void
    {
        $this->fakeMode('args');
        $configured = $this->work . '/configured';
        copy(self::fakeBinary(), $configured);
        chmod($configured, 0755);
        $this->setEnv('FLASHBROWSE_BIN', 'PATH', 'XDG_CACHE_HOME');
        putenv('FLASHBROWSE_BIN=' . self::fakeBinary());
        putenv('PATH=' . $this->pathWith());
        putenv('XDG_CACHE_HOME=' . $this->work . '/xdg');
        $client = $this->fakeClient([
            'binaryPath' => $configured,
            'downloadBaseUrl' => 'http://127.0.0.1:' . ReleaseServer::freePort(),
        ]);

        self::assertSame($configured, $client->resolveBinary());
        $client->run(['doctor']);
        self::assertCount(1, $this->recordedRuns());
    }

    #[Test]
    public function caseC02(): void
    {
        $this->fakeMode('args');
        $this->isolatedPath();
        putenv('FLASHBROWSE_BIN=' . self::fakeBinary());

        self::assertSame(self::fakeBinary(), $this->fakeClient(['binaryPath' => null])->resolveBinary());
        $configured = $this->work . '/explicit';
        copy(self::fakeBinary(), $configured);
        chmod($configured, 0755);
        self::assertSame($configured, $this->fakeClient(['binaryPath' => $configured])->resolveBinary());
    }

    #[Test]
    public function caseC03(): void
    {
        $directory = $this->work . '/on-path';
        mkdir($directory, 0755, true);
        copy(self::fakeBinary(), $directory . '/flashbrowse');
        chmod($directory . '/flashbrowse', 0755);
        $skipped = $this->work . '/skipped';
        mkdir($skipped, 0755, true);
        copy(self::fakeBinary(), $skipped . '/flashbrowse');
        chmod($skipped . '/flashbrowse', 0644);
        $this->setEnv('PATH', 'FLASHBROWSE_BIN', 'XDG_CACHE_HOME');
        putenv('PATH=' . $this->pathWith($skipped, $directory));
        putenv('FLASHBROWSE_BIN');
        putenv('XDG_CACHE_HOME=' . $this->work . '/xdg');

        self::assertSame($directory . '/flashbrowse', $this->fakeClient(['binaryPath' => null])->resolveBinary());
    }

    #[Test]
    public function caseC04(): void
    {
        $directory = $this->work . '/shim-bin';
        mkdir($directory, 0755, true);
        file_put_contents($directory . '/flashbrowse', "#!/usr/bin/env node\nconsole.log(1);\n");
        chmod($directory . '/flashbrowse', 0755);
        $this->setEnv('PATH', 'FLASHBROWSE_BIN', 'XDG_CACHE_HOME');
        putenv('PATH=' . $this->pathWith($directory));
        putenv('FLASHBROWSE_BIN');
        putenv('XDG_CACHE_HOME=' . $this->work . '/xdg');
        $this->fakeMode('args');

        try {
            $this->fakeClient(['binaryPath' => null])->run(['doctor']);
            self::fail('a JavaScript shim was spawned');
        } catch (BinaryException $failure) {
            self::assertStringContainsString('platform package', $failure->getMessage());
            self::assertStringContainsString('FLASHBROWSE_BIN', $failure->getMessage());
        }
        self::assertSame([], $this->recordedRuns());
    }

    #[Test]
    public function caseC05(): void
    {
        $this->server = new ReleaseServer($this->work . '/release');
        $binary = $this->releasedBinary();
        $pin = $this->publish($binary);
        $directory = $this->work . '/cache/v9.9.9/linux-x86_64';
        mkdir($directory, 0755, true);
        file_put_contents($directory . '/flashbrowse', $binary);
        chmod($directory . '/flashbrowse', 0755);
        $this->servedOnly();
        $client = $this->fakeClient([
            'binaryPath' => null,
            'cacheDir' => $this->work . '/cache',
            'pin' => Pin::fromJson($pin),
            'downloadBaseUrl' => 'http://127.0.0.1:' . ReleaseServer::freePort(),
        ]);

        self::assertSame("flashbrowse 9.9.9\n", $client->run(['--version']));
    }

    #[Test]
    public function caseC06(): void
    {
        $this->server = new ReleaseServer($this->work . '/release');
        $binary = $this->releasedBinary();
        $pin = $this->publish($binary);
        $directory = $this->work . '/cache/v9.9.9/linux-x86_64';
        mkdir($directory, 0755, true);
        file_put_contents($directory . '/flashbrowse', "#!/usr/bin/env php\n<?php echo 'corrupted';\n");
        chmod($directory . '/flashbrowse', 0755);
        $this->servedOnly();
        $client = $this->fakeClient([
            'binaryPath' => null,
            'cacheDir' => $this->work . '/cache',
            'pin' => Pin::fromJson($pin),
            'downloadBaseUrl' => $this->server->baseUrl(),
        ]);

        self::assertSame("flashbrowse 9.9.9\n", $client->run(['--version']));
        self::assertSame(hash('sha256', $binary), hash_file('sha256', $directory . '/flashbrowse'));
    }

    #[Test]
    public function caseC07(): void
    {
        $this->server = new ReleaseServer($this->work . '/release');
        $pin = $this->publish($this->releasedBinary(), ['sha256' => str_repeat('b', 64)]);
        $this->servedOnly();
        $client = $this->fakeClient([
            'binaryPath' => null,
            'cacheDir' => $this->work . '/cache',
            'pin' => Pin::fromJson($pin),
            'downloadBaseUrl' => $this->server->baseUrl(),
        ]);

        try {
            $client->ensureBinary();
            self::fail('an archive with the wrong digest was installed');
        } catch (VerificationException) {
            self::assertSame([], $this->cacheExecutables());
        }
    }

    #[Test]
    public function caseC08(): void
    {
        $this->server = new ReleaseServer($this->work . '/release');
        $pin = $this->publish($this->releasedBinary(), ['size' => 1]);
        $this->servedOnly();
        $client = $this->fakeClient([
            'binaryPath' => null,
            'cacheDir' => $this->work . '/cache',
            'pin' => Pin::fromJson($pin),
            'downloadBaseUrl' => $this->server->baseUrl(),
        ]);

        try {
            $client->ensureBinary();
            self::fail('an archive of the wrong length was extracted');
        } catch (VerificationException) {
            self::assertSame([], $this->cacheExecutables());
        }
    }

    #[Test]
    public function caseC09(): void
    {
        Platform::override('haiku', 'sparc');
        $this->isolatedPath();

        try {
            $this->fakeClient(['binaryPath' => null])->resolveBinary();
            self::fail('an unpublished platform was served');
        } catch (BinaryException $failure) {
            self::assertStringContainsString('haiku', $failure->getMessage());
            self::assertStringContainsString('sparc', $failure->getMessage());
        }
    }

    #[Test]
    public function caseC10(): void
    {
        if (Platform::os() !== 'linux') {
            self::markTestSkipped('the glibc floor is a Linux rule');
        }
        $detected = Platform::glibc();
        self::assertNotNull($detected);
        $this->server = new ReleaseServer($this->work . '/release');
        $pin = $this->publish($this->releasedBinary(), [], '99.0');
        $this->servedOnly();
        $client = $this->fakeClient([
            'binaryPath' => null,
            'cacheDir' => $this->work . '/cache',
            'pin' => Pin::fromJson($pin),
            'downloadBaseUrl' => $this->server->baseUrl(),
        ]);

        try {
            $client->ensureBinary();
            self::fail('an archive this host cannot run was installed');
        } catch (BinaryException $failure) {
            self::assertStringContainsString('99.0', $failure->getMessage());
            self::assertStringContainsString($detected, $failure->getMessage());
        }
    }

    #[Test]
    public function caseC11(): void
    {
        $this->fakeMode('raw');

        self::assertSame("flashbrowse 1.13.0 \n\n", $this->fakeClient()->run(['--version']));
    }

    #[Test]
    public function caseC12(): void
    {
        $this->fakeMode('exit', ['FAKE_EXIT' => '3', 'FAKE_STDERR' => "boom\n"]);
        try {
            $this->fakeClient()->run(['open', 'https://example.com/']);
            self::fail('a failure was reported as success');
        } catch (FlashbrowseException $failure) {
            self::assertSame(3, $failure->exitCode);
            self::assertStringContainsString('boom', $failure->stderr);
            self::assertSame(['open', 'https://example.com/'], $failure->command);
            self::assertNotFalse(array_search('https://example.com/', $failure->command, true));
        }
    }

    #[Test]
    public function caseC13(): void
    {
        $this->fakeMode('flood', ['FAKE_BYTES' => '4000000']);
        $this->expectException(OutputLimitException::class);
        $this->fakeClient()->run(['doctor'], new RunOptions(maxOutputBytes: 1024));
    }

    #[Test]
    public function caseC14(): void
    {
        $this->fakeMode('hang', ['FAKE_SECONDS' => '30']);
        try {
            $this->fakeClient()->run(['doctor'], new RunOptions(timeoutSeconds: 0.4));
            self::fail('a timeout was reported as success');
        } catch (TimeoutException) {
            $pid = (int) $this->recordedRuns()[0]['pid'];
            self::assertFalse(Sessions::processAlive($pid));
        }
    }

    #[Test]
    public function caseC15(): void
    {
        $this->fakeMode('args');
        $this->fakeClient(['engine' => 'firefox'])->run(['open', 'https://example.com/']);

        self::assertSame(['--engine', 'firefox', 'open', 'https://example.com/'], $this->lastArgv());
    }

    #[Test]
    public function caseC16(): void
    {
        $argv = FlagPlan::argv('open', ['--out' => '', '--section' => '-dashed']);

        self::assertContains('--out=', $argv);
        self::assertContains('--section=-dashed', $argv);
    }

    #[Test]
    public function caseC17(): void
    {
        self::assertContains('--no-sandbox=true', FlagPlan::argv('doctor', ['--no-sandbox' => true]));
        self::assertContains('--no-sandbox=false', FlagPlan::argv('doctor', ['--no-sandbox' => false]));
        self::assertNotContains('--no-sandbox', FlagPlan::argv('doctor'));
        self::assertNotContains('--no-sandbox=false', FlagPlan::argv('doctor'));
    }

    #[Test]
    public function caseC18(): void
    {
        $options = new OpenOptions(
            sessionId: 's',
            cdpUrl: 'http://127.0.0.1:9222',
            bidiUrl: 'ws://127.0.0.1:9223/session',
            userDataDir: '/tmp/p',
            tree: new TreeOptions(
                geometry: true,
                maxDepth: 2,
                target: 3,
                out: '/tmp/o',
                outline: new OutlineOptions(outline: true, autoOutlineTokens: 4, section: 'x'),
            ),
        );

        self::assertSame([
            'open', 'https://example.com/', '--session-id', 's', '--cdp-url', 'http://127.0.0.1:9222',
            '--bidi-url', 'ws://127.0.0.1:9223/session', '--user-data-dir', '/tmp/p', '--geometry',
            '--max-depth', '2', '--target', '3', '--out', '/tmp/o', '--auto-outline-tokens', '4',
            '--section', 'x', '--outline',
        ], Commands::open('https://example.com/', $options));
    }

    #[Test]
    public function caseC19(): void
    {
        $argv = Commands::act(5, new ActOptions(
            sessionId: 's',
            action: 'fill',
            value: 'text',
            outline: new OutlineOptions(outline: true, autoOutlineTokens: 9, section: 'y'),
        ));

        self::assertSame([
            'act', '5', '--session-id', 's', '--action', 'fill', '--value', 'text',
            '--auto-outline-tokens', '9', '--section', 'y', '--outline',
        ], $argv);
        foreach (['--geometry', '--max-depth', '--target', '--out'] as $flag) {
            self::assertNotContains($flag, $argv);
        }
    }

    #[Test]
    public function caseC20(): void
    {
        $this->fakeMode('args');
        $client = $this->fakeClient();

        self::assertSame('update', $this->argvCommand($client->argvFor(Commands::updateCheck())));
        self::assertContains('--check', $client->argvFor(Commands::updateCheck()));

        ob_start();
        $code = Console::main(['update'], fopen('php://memory', 'w'));
        ob_end_clean();
        self::assertSame(1, $code, 'a passthrough must refuse an unguarded update');
        self::assertSame([], $this->recordedRuns(), 'nothing may be spawned for a refused update');
    }

    #[Test]
    public function caseC21(): void
    {
        $this->fakeMode('args');
        try {
            FlagPlan::client(['--engine' => 'webkit'])->argvFor(['doctor']);
            self::fail('an unusable value was accepted');
        } catch (\ValueError $failure) {
            self::assertStringContainsString('chrome', $failure->getMessage());
            self::assertStringContainsString('chromium', $failure->getMessage());
            self::assertStringContainsString('firefox', $failure->getMessage());
        }
        self::assertSame([], $this->recordedRuns());
    }

    #[Test]
    public function caseC22(): void
    {
        $this->fakeMode('session');
        $this->sessionClient()->open('https://example.com/', new OpenOptions(sessionId: 'a/b'));

        self::assertSame(['open', 'https://example.com/', '--session-id', 'a/b'], $this->lastArgv());
        self::assertFileDoesNotExist($this->work . '/xdg/flashbrowse/sessions/a/b.json');
        self::assertFileDoesNotExist($this->work . '/xdg/flashbrowse/sessions/a/b.json.open.lock');
    }

    #[Test]
    public function caseC23(): void
    {
        $browser = $this->startBrowser();
        $this->writeRecord('live', $browser);
        $this->fakeMode('session');

        try {
            $this->sessionClient()->open('https://example.com/', new OpenOptions(sessionId: 'live'));
            self::fail('a live session was opened again');
        } catch (SessionException) {
            self::assertSame([], $this->recordedRuns(), 'the binary must not be spawned over a live session');
        }
        posix_kill($browser, 9);
    }

    #[Test]
    public function caseC24(): void
    {
        $this->writeRecord('dead', 999999);
        file_put_contents($this->sessionPath('dead') . '.open.lock', json_encode(['pid' => 999999, 'token' => 'x', 'startTime' => '']));
        touch($this->sessionPath('dead') . '.open.lock', time() - 3600);
        $this->fakeMode('session');

        self::assertSame("opened\n", $this->sessionClient()->open('https://example.com/', new OpenOptions(sessionId: 'dead')));
    }

    #[Test]
    public function caseC25(): void
    {
        $path = $this->sessionPath('broken');
        mkdir(dirname($path), 0700, true);
        file_put_contents($path, 'not json at all');
        $this->fakeMode('session');

        try {
            $this->sessionClient()->open('https://example.com/', new OpenOptions(sessionId: 'broken'));
            self::fail('an unreadable record was treated as absent');
        } catch (SessionException $failure) {
            self::assertStringContainsString($path, $failure->getMessage());
        }
        self::assertSame([], $this->recordedRuns());
    }

    #[Test]
    public function caseC26(): void
    {
        $this->setEnv('FAKE_DEVTOOLS_LOG');
        $log = $this->work . '/devtools.log';
        putenv('FAKE_DEVTOOLS_LOG=' . $log);
        $endpoint = new ReleaseServer($this->work . '/devtools', FLASHBROWSE_PHP_ROOT . '/tests/Fixtures/fake-devtools.php');
        try {
            $this->writeRecord('attached', 0, 'ws://127.0.0.1:' . $endpoint->port() . '/devtools/browser/fake');
            $this->fakeMode('delete-session');
            $client = $this->sessionClient();

            self::assertSame("closed\n", $client->close(new CloseOptions('attached')));
            self::assertFileExists($log);
            self::assertSame("/json/close/target-1\n", (string) file_get_contents($log));
            self::assertFileDoesNotExist($this->sessionPath('attached'));
            self::assertFileDoesNotExist($this->sessionPath('attached') . '.open.lock');
        } finally {
            $endpoint->stop();
        }
    }

    #[Test]
    public function caseC27(): void
    {
        self::assertSame(
            $this->work . '/xdg/flashbrowse/sessions/abc.json',
            Sessions::path('abc', ['XDG_CACHE_HOME' => $this->work . '/xdg']),
        );
        Platform::override('windows', 'x86_64');
        // The separator stays the host's, because that is what a real Windows
        // host reports; the shape under it is what this case is about.
        $windows = Sessions::path('abc', ['LOCALAPPDATA' => 'C:\\Users\\tester\\AppData\\Local']);
        self::assertNotNull($windows);
        self::assertStringContainsString('AppData', $windows);
        self::assertStringEndsWith('flashbrowse' . DIRECTORY_SEPARATOR . 'sessions' . DIRECTORY_SEPARATOR . 'abc.json', $windows);
    }

    #[Test]
    public function caseC28(): void
    {
        $client = $this->mcpClient();

        self::assertSame('2025-06-18', $client->protocolVersion());
        self::assertSame('fake-flashbrowse', $client->serverInfo()['name']);
        self::assertSame('9.9.9', $client->serverInfo()['version']);
    }

    #[Test]
    public function caseC29(): void
    {
        $client = $this->mcpClient([
            'FAKE_MCP_TOOLS' => FLASHBROWSE_REPO_ROOT . '/spec/tool-surface.json',
            'FAKE_MCP_PAGE' => '1',
        ]);
        $tools = $client->listTools();
        $spec = self::spec('tool-surface.json');

        self::assertCount(count($spec['tools']), $tools);
        foreach ($spec['tools'] as $index => $entry) {
            self::assertSame($entry['name'], $tools[$index]->name);
            self::assertNotSame('', $tools[$index]->description);
            self::assertIsArray($tools[$index]->inputSchema);
        }
    }

    #[Test]
    public function caseC30(): void
    {
        $client = $this->mcpClient();

        $ok = $client->callTool('echo', ['a' => 1]);
        self::assertSame('{"name":"echo","arguments":{"a":1}}', $ok['content'][0]['text']);
        $failed = $client->callTool('isfailure');
        self::assertTrue($failed['isError']);
    }

    #[Test]
    public function caseC31(): void
    {
        $client = $this->mcpClient();
        try {
            $client->callTool('fail');
            self::fail('an error response was returned as a result');
        } catch (McpException $failure) {
            self::assertSame(-32602, $failure->errorCode);
            self::assertSame('tools/call', $failure->method);
            self::assertSame(['tool' => 'fail', 'reason' => 'deliberate'], $failure->data);
            self::assertSame("invalid params for tool 'fail'", $failure->getMessage());
        }
    }

    #[Test]
    public function caseC32(): void
    {
        $client = $this->mcpClient([], new McpClientOptions(requestTimeoutSeconds: 0.3));
        try {
            $client->callTool('slow', ['seconds' => 3]);
            self::fail('a slow tool answered inside its timeout');
        } catch (McpTimeoutException $failure) {
            self::assertSame('tools/call', $failure->method);
        }
    }

    #[Test]
    public function caseC33(): void
    {
        $client = $this->mcpClient([], new McpClientOptions(maxResponseLineBytes: 2048));
        try {
            $client->callTool('big', ['bytes' => 200000]);
            self::fail('an oversized line was buffered');
        } catch (McpException $failure) {
            self::assertStringContainsString('2048 byte line limit', $failure->getMessage());
        }
    }

    #[Test]
    public function caseC34(): void
    {
        $client = $this->mcpClient();
        $pid = (int) $client->pid();
        $client->close();
        $client->close();
        $deadline = microtime(true) + 5.0;
        while (microtime(true) < $deadline && Sessions::processAlive($pid)) {
            usleep(20000);
        }
        self::assertFalse(Sessions::processAlive($pid));
        $this->mcp = null;
    }

    #[Test]
    public function caseC35(): void
    {
        $log = $this->work . '/notifications.log';
        $client = $this->mcpClient(['FAKE_MCP_LOG' => $log]);
        $client->notify('notifications/progress', ['progressToken' => 't', 'progress' => 2]);
        usleep(100000);
        $entries = array_map(
            static fn (string $line) => json_decode($line, true),
            array_values(array_filter(explode("\n", (string) file_get_contents($log)))),
        );
        $methods = array_map(static fn (array $entry): string => (string) ($entry['method']['method'] ?? ''), $entries);
        self::assertContains('notifications/progress', $methods);
    }

    #[Test]
    public function caseC36(): void
    {
        $binary = self::requireBinary();
        $result = $this->generateSpec($binary, true);

        self::assertSame(0, $result['code'], 'spec/cli-flags.json does not match the binary: ' . $result['output']);
        self::assertStringContainsString('cli surface', $result['output']);
    }

    #[Test]
    public function caseC37(): void
    {
        $binary = self::requireBinary();
        $result = $this->generateSpec($binary, false);

        self::assertSame(0, $result['code'], 'spec/tool-surface.json does not match the server: ' . $result['output']);
        self::assertStringContainsString('tool surface', $result['output']);
    }

    #[Test]
    public function caseC38(): void
    {
        $shared = self::pinFile();
        $copy = FLASHBROWSE_PHP_ROOT . '/src/Resources/native.json';

        self::assertSame(ltrim((string) $shared['tag'], 'v'), $shared['version'], 'the tag and the version disagree');
        self::assertSame(40, strlen((string) $shared['commit']));
        self::assertSame(
            ['linux', 'macos', 'windows'],
            array_values(array_unique(array_column($shared['assets'], 'os'))),
        );
        foreach ($shared['assets'] as $asset) {
            self::assertMatchesRegularExpression('/^[0-9a-f]{64}$/', $asset['sha256'], $asset['name'] . ' has no digest');
            self::assertMatchesRegularExpression('/^[0-9a-f]{64}$/', $asset['binary_sha256'], $asset['name'] . ' has no binary digest');
            self::assertGreaterThan(0, $asset['size']);
        }
        self::assertFileEquals(FLASHBROWSE_REPO_ROOT . '/pins/native.json', $copy, 'the package pin copy drifted from the shared pin');
    }

    #[Test]
    public function caseC39(): void
    {
        $spec = self::spec('cli-flags.json');
        $missing = [];
        $checked = 0;
        foreach (FlagPlan::allSpecFlags() as $flag) {
            if (in_array($flag, FlagPlan::PASSTHROUGH_FLAGS, true) || in_array($flag, FlagPlan::ALWAYS_FLAGS, true)) {
                $checked++;
                continue;
            }
            $owner = null;
            foreach ($spec['commands'] as $command => $definition) {
                foreach ($definition['flags'] as $entry) {
                    if ($entry['name'] === $flag) {
                        $owner = (string) $command;
                        break 2;
                    }
                }
            }
            self::assertNotNull($owner, $flag . ' is not listed by any command');
            $argv = FlagPlan::argv($owner, [$flag => FlagPlan::sampleValue($flag)]);
            $rendered = array_filter(
                $argv,
                static fn (string $entry): bool => $entry === $flag || str_starts_with($entry, $flag . '='),
            );
            if ($rendered === []) {
                $missing[] = $flag . ' (' . $owner . ')';
            }
            $checked++;
        }

        self::assertSame([], $missing, 'these flags of the spec are not reachable from the client: ' . implode(', ', $missing));
        self::assertSame(count(FlagPlan::allSpecFlags()), $checked);
    }

    #[Test]
    public function caseC40(): void
    {
        $files = new \RecursiveIteratorIterator(
            new \RecursiveDirectoryIterator(FLASHBROWSE_PHP_ROOT . '/src', \FilesystemIterator::SKIP_DOTS),
        );
        $declared = 0;
        foreach ($files as $file) {
            if (!$file->isFile() || $file->getExtension() !== 'php') {
                continue;
            }
            $contents = (string) file_get_contents($file->getPathname());
            self::assertStringContainsString('declare(strict_types=1);', $contents, $file->getFilename() . ' is not strict');
            $declared++;
        }
        self::assertGreaterThan(20, $declared, 'the package has fewer files than expected');

        $untyped = [];
        $classes = 0;
        $iterator = new \RecursiveIteratorIterator(
            new \RecursiveDirectoryIterator(FLASHBROWSE_PHP_ROOT . '/src', \FilesystemIterator::SKIP_DOTS),
        );
        foreach ($iterator as $file) {
            if ($file->getExtension() !== 'php') {
                continue;
            }
            $class = $this->classOf($file->getPathname());
            if ($class === null || !class_exists($class)) {
                continue;
            }
            $classes++;
            $reflection = new \ReflectionClass($class);
            foreach ($reflection->getMethods(\ReflectionMethod::IS_PUBLIC) as $method) {
                if ($method->getDeclaringClass()->getName() !== $class || str_starts_with($method->getName(), '__')) {
                    continue;
                }
                if (!$method->hasReturnType()) {
                    $untyped[] = $class . '::' . $method->getName() . ' has no return type';
                }
                foreach ($method->getParameters() as $parameter) {
                    if (!$parameter->hasType() && !$parameter->isVariadic()) {
                        $untyped[] = $class . '::' . $method->getName() . ' $' . $parameter->getName() . ' has no type';
                    }
                }
            }
        }
        self::assertGreaterThan(15, $classes, 'the autoloader found fewer classes than the package declares');
        self::assertSame([], $untyped, 'the package does not ship a fully declared surface');
    }

    #[Test]
    public function caseC41(): void
    {
        $this->fakeMode('version');
        $this->setEnv('FLASHBROWSE_BIN');
        putenv('FLASHBROWSE_BIN=' . self::fakeBinary());
        $result = $this->console(['--engine', 'firefox', '--version']);

        self::assertSame(0, $result['code']);
        self::assertSame("flashbrowse 1.13.0\n", $result['stdout']);
        self::assertSame(['--engine', 'firefox', '--version'], $this->lastArgv());
    }

    /**
     * Runs the console script as a caller would.
     *
     * @param list<string> $arguments
     * @return array{code: int, stdout: string, stderr: string}
     */
    private function console(array $arguments): array
    {
        $command = array_merge([PHP_BINARY, FLASHBROWSE_PHP_ROOT . '/bin/flashbrowse-php'], $arguments);
        $descriptors = [0 => ['pipe', 'r'], 1 => ['pipe', 'w'], 2 => ['pipe', 'w']];
        $pipes = [];
        $process = proc_open($command, $descriptors, $pipes, FLASHBROWSE_PHP_ROOT, null);
        self::assertIsResource($process);
        fclose($pipes[0]);
        $stdout = (string) stream_get_contents($pipes[1]);
        $stderr = (string) stream_get_contents($pipes[2]);
        fclose($pipes[1]);
        fclose($pipes[2]);
        $code = proc_close($process);

        return ['code' => $code, 'stdout' => $stdout, 'stderr' => $stderr];
    }

    /**
     * Runs the spec generator in check mode.
     *
     * @return array{code: int, output: string}
     */
    private function generateSpec(string $binary, bool $skipTools): array
    {
        if (!self::pythonIsAvailable()) {
            self::fail('the spec generator needs python3 on PATH, and C36/C37 verify the contract with it');
        }
        $command = ['python3', FLASHBROWSE_REPO_ROOT . '/tools/generate_spec.py', '--binary', $binary, '--check'];
        if ($skipTools) {
            $command[] = '--skip-tools';
        }
        $descriptors = [0 => ['pipe', 'r'], 1 => ['pipe', 'w'], 2 => ['pipe', 'w']];
        $pipes = [];
        $process = proc_open($command, $descriptors, $pipes, FLASHBROWSE_REPO_ROOT, null);
        self::assertIsResource($process);
        fclose($pipes[0]);
        $stdout = (string) stream_get_contents($pipes[1]);
        $stderr = (string) stream_get_contents($pipes[2]);
        fclose($pipes[1]);
        fclose($pipes[2]);
        $code = proc_close($process);

        return ['code' => $code, 'output' => $stdout . $stderr];
    }

    private static function pythonIsAvailable(): bool
    {
        $output = \Nhrbuilds\Flashbrowse\Internal\Exec::output(['python3', '--version'], 5.0);

        return $output !== null && str_contains($output, 'Python');
    }

    private function classOf(string $path): ?string
    {
        $contents = (string) file_get_contents($path);
        if (preg_match('/^namespace\s+([^;]+);/m', $contents, $namespace) !== 1) {
            return null;
        }
        if (preg_match('/^(?:final\s+|abstract\s+|readonly\s+)*(?:class|enum|interface|trait)\s+(\w+)/m', $contents, $name) !== 1) {
            return null;
        }

        return trim($namespace[1]) . '\\' . $name[1];
    }

    private function releasedBinary(): string
    {
        return "#!/usr/bin/env php\n<?php fwrite(STDOUT, \"flashbrowse 9.9.9\\n\");\n";
    }

    /**
     * @param array<string, mixed> $overrides
     */
    private function publish(string $binary, array $overrides = [], ?string $minGlibc = null): string
    {
        $archive = ArchiveBuilder::tarGz(['flashbrowse' => $binary]);
        $this->server?->put('flashbrowse-linux-x86_64.tar.gz', $archive);

        return ArchiveBuilder::pin($archive, $binary, minGlibc: $minGlibc, overrides: $overrides);
    }

    /**
     * Puts the resolution chain in a state where only the returned pin can
     * serve a binary.
     */
    private function servedOnly(): void
    {
        $this->setEnv('PATH', 'FLASHBROWSE_BIN', 'XDG_CACHE_HOME', 'FLASHBROWSE_DOWNLOAD_BASE_URL');
        putenv('PATH=' . $this->pathWith());
        putenv('XDG_CACHE_HOME=' . $this->work . '/xdg');
        putenv('FLASHBROWSE_BIN');
        putenv('FLASHBROWSE_DOWNLOAD_BASE_URL=' . ($this->server?->baseUrl() ?? 'http://127.0.0.1:1'));
    }

    /**
     * A client whose session records stay inside this case.
     */
    private function sessionClient(): Flashbrowse
    {
        $this->setEnv('XDG_CACHE_HOME');
        putenv('XDG_CACHE_HOME=' . $this->work . '/xdg');

        return $this->fakeClient();
    }

    /**
     * @param array<string, string> $environment
     */
    private function mcpClient(array $environment = [], ?McpClientOptions $options = null): McpClient
    {
        $environment += ['FAKE_MCP_LOG' => $this->work . '/notifications.log'];
        $this->setEnv('FAKE_MCP_TOOLS', 'FAKE_MCP_PAGE', 'FAKE_MCP_LOG');
        putenv('FAKE_MCP_TOOLS');
        putenv('FAKE_MCP_PAGE');
        foreach ($environment as $name => $value) {
            putenv($name . '=' . $value);
        }
        $this->mcp = $this->fakeClient(['binaryPath' => self::fakeServer()])->startMcpClient(null, $options ?? new McpClientOptions(requestTimeoutSeconds: 10.0));

        return $this->mcp;
    }

    private function sessionPath(string $id): string
    {
        return $this->work . '/xdg/flashbrowse/sessions/' . $id . '.json';
    }

    private function writeRecord(string $id, int $pid, string $wsUrl = 'ws://127.0.0.1:9/devtools/browser/fake'): void
    {
        $directory = dirname($this->sessionPath($id));
        if (!is_dir($directory)) {
            mkdir($directory, 0700, true);
        }
        file_put_contents($this->sessionPath($id), json_encode([
            'schema' => 4,
            'engine' => 'chrome',
            'browser_ws_url' => $wsUrl,
            'target_id' => 'target-1',
            'pid' => $pid,
            'user_data_dir' => '/tmp/profile',
            'created_at' => time(),
        ], JSON_UNESCAPED_SLASHES));
    }

    private function startBrowser(): int
    {
        $descriptors = [0 => ['pipe', 'r'], 1 => ['pipe', 'w'], 2 => ['pipe', 'w']];
        $pipes = [];
        $process = proc_open([PHP_BINARY, '-r', 'sleep(30);', 'chrome'], $descriptors, $pipes);
        self::assertIsResource($process);
        foreach ($pipes as $pipe) {
            fclose($pipe);
        }
        $pid = (int) proc_get_status($process)['pid'];
        $this->children[] = [$process, $pid];
        // proc_open reports the pid before the child's own exec, so the command
        // line is what says the process is the browser a record names.
        $deadline = microtime(true) + 5.0;
        while (microtime(true) < $deadline) {
            if (str_contains((string) @file_get_contents('/proc/' . $pid . '/cmdline'), 'chrome')) {
                break;
            }
            usleep(10000);
        }

        return $pid;
    }

    /**
     * @return list<string>
     */
    private function cacheExecutables(): array
    {
        $root = $this->work . '/cache';
        if (!is_dir($root)) {
            return [];
        }
        $found = [];
        foreach (new \RecursiveIteratorIterator(new \RecursiveDirectoryIterator($root, \FilesystemIterator::SKIP_DOTS)) as $file) {
            if ($file->isFile()) {
                $found[] = $file->getPathname();
            }
        }

        return $found;
    }

    /**
     * @param list<string> $argv
     */
    private function argvCommand(array $argv): string
    {
        foreach ($argv as $entry) {
            if (in_array($entry, Console::COMMANDS, true)) {
                return $entry;
            }
        }

        return '';
    }
}
