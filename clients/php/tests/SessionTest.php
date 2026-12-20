<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Tests;

use Nhrbuilds\Flashbrowse\Exception\SessionException;
use Nhrbuilds\Flashbrowse\Internal\Sessions;
use Nhrbuilds\Flashbrowse\Options\CloseOptions;
use Nhrbuilds\Flashbrowse\Options\OpenOptions;
use Nhrbuilds\Flashbrowse\Options\RunOptions;
use PHPUnit\Framework\Attributes\Test;

/**
 * Persistent session records, the lock around them, and the tab of an attached
 * session.
 *
 * Every case works on a cache directory of its own, so the sessions of the
 * machine this runs on are never touched.
 */
final class SessionTest extends TestCase
{
    private ?ReleaseServer $devtools = null;

    /** @var list<array{0: resource, 1: int}> */
    private array $children = [];

    protected function tearDown(): void
    {
        foreach ($this->children as [$process, $pid]) {
            if (function_exists('posix_kill')) {
                @posix_kill($pid, 9);
            }
            if (is_resource($process)) {
                // Reaping here is what keeps a killed helper from becoming a
                // zombie of the test process.
                proc_close($process);
            }
        }
        $this->children = [];
        $this->devtools?->stop();
        $this->devtools = null;
        parent::tearDown();
    }

    #[Test]
    public function an_unusable_session_id_is_passed_through_and_not_managed(): void
    {
        $this->fakeMode('args');
        $client = $this->client();
        $client->open('https://example.com/', new OpenOptions(sessionId: 'not a session id!'));

        self::assertContains('--session-id', $this->lastArgv());
        self::assertContains('not a session id!', $this->lastArgv());
        self::assertSame([], $this->sessionFiles(), 'an id the CLI would refuse must not be managed');
        self::assertDirectoryDoesNotExist($this->work . '/xdg/flashbrowse/sessions', 'no lock or record may be created for it');
    }

    #[Test]
    public function a_live_session_refuses_a_second_open(): void
    {
        $browser = $this->startFakeBrowser();
        $this->writeRecord('work', pid: $browser);
        $this->fakeMode('session');

        try {
            $this->client()->open('https://example.com/', new OpenOptions(sessionId: 'work'));
            self::fail('a session that is already running was opened again');
        } catch (SessionException $failure) {
            self::assertStringContainsString('already exists', $failure->getMessage());
        }
        self::assertSame([], $this->recordedRuns(), 'the binary must not be spawned over a live session');
        posix_kill($browser, 9);
    }

    #[Test]
    public function a_record_naming_a_dead_process_does_not_block(): void
    {
        $this->writeRecord('work', pid: 999999);
        $this->fakeMode('session');

        self::assertSame("opened\n", $this->client()->open('https://example.com/', new OpenOptions(sessionId: 'work')));
    }

    #[Test]
    public function a_record_naming_a_process_that_is_not_a_browser_does_not_block(): void
    {
        $notABrowser = $this->startProcess([PHP_BINARY, '-r', 'sleep(30);', 'notes']);
        $this->writeRecord('work', pid: $notABrowser);
        $this->fakeMode('session');

        self::assertSame("opened\n", $this->client()->open('https://example.com/', new OpenOptions(sessionId: 'work')));
        posix_kill($notABrowser, 9);
    }

    #[Test]
    public function a_lock_left_by_a_dead_process_is_stolen(): void
    {
        $path = $this->sessionPath('work');
        $this->prepareSessionDirectory();
        file_put_contents($path . '.open.lock', json_encode(['pid' => 999999, 'token' => 'gone', 'startTime' => '']));
        touch($path . '.open.lock', time() - 600);
        $this->fakeMode('session');

        self::assertSame("opened\n", $this->client()->open('https://example.com/', new OpenOptions(sessionId: 'work')));
        self::assertFileDoesNotExist($path . '.open.lock', 'the stolen lock must be released afterwards');
    }

    #[Test]
    public function a_lock_held_by_a_live_process_is_respected(): void
    {
        $holder = $this->startProcess([PHP_BINARY, '-r', 'sleep(30);']);
        $path = $this->sessionPath('work');
        $this->prepareSessionDirectory();
        file_put_contents($path . '.open.lock', json_encode(['pid' => $holder, 'token' => 'held', 'startTime' => '']));
        $this->fakeMode('session');

        try {
            $this->client()->open('https://example.com/', new OpenOptions(sessionId: 'work'));
            self::fail('a held lock was taken over');
        } catch (SessionException $failure) {
            self::assertStringContainsString('opening in another process', $failure->getMessage());
        }
        self::assertFileExists($path . '.open.lock', 'the holder must keep its lock');
        posix_kill($holder, 9);
    }

    #[Test]
    public function an_unreadable_record_is_an_error_naming_the_file(): void
    {
        $path = $this->sessionPath('work');
        $this->prepareSessionDirectory();
        file_put_contents($path, '{not json');
        $this->fakeMode('session');

        try {
            $this->client()->open('https://example.com/', new OpenOptions(sessionId: 'work'));
            self::fail('an unreadable record was treated as an absent session');
        } catch (SessionException $failure) {
            self::assertStringContainsString($path, $failure->getMessage());
            self::assertStringContainsString('Remove it to continue', $failure->getMessage());
        }
        self::assertSame([], $this->recordedRuns(), 'nothing may be spawned over an unreadable record');
    }

    #[Test]
    public function close_removes_the_record_and_releases_the_lock(): void
    {
        $path = $this->sessionPath('work');
        $this->prepareSessionDirectory();
        $this->writeRecord('work', pid: 0, wsUrl: 'ws://browser.example.com:9222/devtools/browser/fake');
        $this->fakeMode('delete-session');
        $client = $this->client();
        self::assertFileExists($path);

        self::assertSame("closed\n", $client->close(new CloseOptions('work')));
        self::assertFileDoesNotExist($path);
        self::assertFileDoesNotExist($path . '.open.lock');
    }

    #[Test]
    public function close_closes_the_tab_of_an_attached_session(): void
    {
        $log = $this->work . '/devtools.log';
        $this->setEnv('FAKE_DEVTOOLS_LOG');
        putenv('FAKE_DEVTOOLS_LOG=' . $log);
        $this->devtools = new ReleaseServer($this->work . '/devtools', FLASHBROWSE_PHP_ROOT . '/tests/Fixtures/fake-devtools.php');
        $this->prepareSessionDirectory();
        $this->writeRecord('attached', pid: 0, wsUrl: 'ws://127.0.0.1:' . $this->devtoolsPort() . '/devtools/browser/fake', target: 'target-42');
        $this->fakeMode('delete-session');

        $this->client()->close(new CloseOptions('attached'));

        self::assertSame("/json/close/target-42\n", (string) file_get_contents($log), 'the attached tab was never asked to close');
    }

    #[Test]
    public function a_tab_that_is_already_gone_is_not_a_failure(): void
    {
        $this->setEnv('FAKE_DEVTOOLS_LOG', 'FAKE_DEVTOOLS_STATUS', 'FAKE_DEVTOOLS_BODY');
        putenv('FAKE_DEVTOOLS_LOG=' . $this->work . '/devtools.log');
        putenv('FAKE_DEVTOOLS_STATUS=404');
        putenv('FAKE_DEVTOOLS_BODY=no target with given id');
        $this->devtools = new ReleaseServer($this->work . '/devtools', FLASHBROWSE_PHP_ROOT . '/tests/Fixtures/fake-devtools.php');
        $this->prepareSessionDirectory();
        $this->writeRecord('attached', pid: 0, wsUrl: 'ws://127.0.0.1:' . $this->devtoolsPort() . '/devtools/browser/fake');
        $this->fakeMode('delete-session');

        self::assertSame("closed\n", $this->client()->close(new CloseOptions('attached')));
    }

    #[Test]
    public function a_devtools_endpoint_that_refuses_is_a_session_failure(): void
    {
        $this->setEnv('FAKE_DEVTOOLS_LOG', 'FAKE_DEVTOOLS_STATUS');
        putenv('FAKE_DEVTOOLS_LOG=' . $this->work . '/devtools.log');
        putenv('FAKE_DEVTOOLS_STATUS=500');
        $this->devtools = new ReleaseServer($this->work . '/devtools', FLASHBROWSE_PHP_ROOT . '/tests/Fixtures/fake-devtools.php');
        $this->prepareSessionDirectory();
        $this->writeRecord('attached', pid: 0, wsUrl: 'ws://127.0.0.1:' . $this->devtoolsPort() . '/devtools/browser/fake');
        $this->fakeMode('delete-session');

        try {
            $this->client()->close(new CloseOptions('attached'));
            self::fail('an endpoint that answered 500 was treated as a closed tab');
        } catch (SessionException $failure) {
            self::assertStringContainsString('HTTP 500', $failure->getMessage());
        }
        self::assertFileDoesNotExist($this->sessionPath('attached'), 'the record is removed even when the tab refuses');
    }

    #[Test]
    public function a_remote_endpoint_is_left_to_the_native_close(): void
    {
        $this->prepareSessionDirectory();
        $this->writeRecord('remote', pid: 0, wsUrl: 'ws://browser.example.com:9222/devtools/browser/fake');
        $this->fakeMode('delete-session');

        self::assertSame("closed\n", $this->client()->close(new CloseOptions('remote')));
    }

    #[Test]
    public function an_attached_session_without_target_details_is_a_failure(): void
    {
        $this->prepareSessionDirectory();
        $this->writeRecord('broken', pid: 0, target: '');
        $this->fakeMode('delete-session');

        $this->expectException(SessionException::class);
        $this->expectExceptionMessage('target details are missing');
        $this->client()->close(new CloseOptions('broken'));
    }

    #[Test]
    public function a_failed_open_removes_the_record_it_created(): void
    {
        $path = $this->sessionPath('failing');
        $this->prepareSessionDirectory();
        $this->fakeMode('fail-then-close');

        try {
            $this->client()->open('https://example.com/', new OpenOptions(sessionId: 'failing'));
            self::fail('a failing open was reported as success');
        } catch (\Nhrbuilds\Flashbrowse\Exception\FlashbrowseException $failure) {
            self::assertSame(2, $failure->exitCode);
        }
        self::assertFileDoesNotExist($path, 'a failed open must not leave a record behind');
    }

    #[Test]
    public function a_close_of_a_session_that_does_not_exist_still_runs(): void
    {
        $this->fakeMode('delete-session');

        self::assertSame("closed\n", $this->client()->close(new CloseOptions('never-opened')));
    }

    #[Test]
    public function a_close_of_a_session_that_is_opening_in_this_process_is_refused(): void
    {
        $path = $this->sessionPath('busy');
        $this->prepareSessionDirectory();
        file_put_contents($path, json_encode(['schema' => 4, 'pid' => 0]));
        $holder = $this->startProcess([PHP_BINARY, '-r', 'sleep(30);']);
        file_put_contents($path . '.open.lock', json_encode(['pid' => $holder, 'token' => 'held', 'startTime' => '']));
        $this->fakeMode('delete-session');

        try {
            $this->client()->close(new CloseOptions('busy'));
            self::fail('a session that another process is opening was closed');
        } catch (SessionException $failure) {
            self::assertStringContainsString('opening in another process', $failure->getMessage());
        }
        posix_kill($holder, 9);
    }

    #[Test]
    public function the_record_path_follows_the_cache_home(): void
    {
        $this->setEnv('XDG_CACHE_HOME');
        putenv('XDG_CACHE_HOME=' . $this->work . '/xdg');
        $path = Sessions::path('work', ['XDG_CACHE_HOME' => $this->work . '/xdg']);

        self::assertSame($this->work . '/xdg/flashbrowse/sessions/work.json', $path);
    }

    #[Test]
    public function the_record_path_honours_a_per_call_cache_home(): void
    {
        $this->fakeMode('session');
        $client = $this->client();
        $client->open('https://example.com/', new OpenOptions(
            sessionId: 'elsewhere',
            run: new RunOptions(env: ['XDG_CACHE_HOME' => $this->work . '/other']),
        ));

        self::assertFileExists($this->work . '/other/flashbrowse/sessions/elsewhere.json');
    }

    #[Test]
    public function the_record_path_uses_local_app_data_on_windows(): void
    {
        \Nhrbuilds\Flashbrowse\Internal\Platform::override('windows', 'x86_64');
        $root = Sessions::root(['LOCALAPPDATA' => 'C:\\Users\\tester\\AppData\\Local']);

        self::assertStringContainsString('AppData', $root);
        self::assertStringEndsWith('flashbrowse', $root);
    }

    /**
     * @return iterable<string, array{string, bool}>
     */
    public static function sessionIds(): iterable
    {
        yield 'a plain id' => ['work', true];
        yield 'dashes and underscores' => ['a-b_c-1', true];
        yield '64 characters' => [str_repeat('a', 64), true];
        yield '65 characters' => [str_repeat('a', 65), false];
        yield 'a space' => ['a b', false];
        yield 'a slash' => ['../etc/passwd', false];
        yield 'a dot' => ['a.b', false];
        yield 'empty' => ['', false];
    }

    #[Test]
    #[\PHPUnit\Framework\Attributes\DataProvider('sessionIds')]
    public function a_session_id_is_managed_only_when_the_cli_would_accept_it(string $id, bool $managed): void
    {
        self::assertSame($managed, Sessions::isValidId($id));
        self::assertSame($managed, Sessions::path($id, ['XDG_CACHE_HOME' => '/tmp/x']) !== null);
    }

    #[Test]
    public function a_lock_is_released_only_by_its_own_holder(): void
    {
        $path = $this->sessionPath('work');
        $this->prepareSessionDirectory();
        $lock = Sessions::acquireLock($path);
        self::assertFileExists($lock->path());
        file_put_contents($lock->path(), json_encode(['pid' => getmypid(), 'token' => 'another-token', 'startTime' => '']));

        $lock->release();
        self::assertFileExists($lock->path(), 'a lock that changed hands must not be removed');
    }

    #[Test]
    public function a_held_lock_is_restamped(): void
    {
        $path = $this->sessionPath('work');
        $this->prepareSessionDirectory();
        $lock = Sessions::acquireLock($path);
        touch($lock->path(), time() - 20);
        clearstatcache();
        $before = (int) filemtime($lock->path());

        $lock->touch();
        clearstatcache();

        self::assertGreaterThan($before, (int) filemtime($lock->path()));
        $lock->release();
    }

    #[Test]
    public function a_restamp_of_a_lock_that_changed_hands_does_nothing(): void
    {
        $path = $this->sessionPath('work');
        $this->prepareSessionDirectory();
        $lock = Sessions::acquireLock($path);
        file_put_contents($lock->path(), json_encode(['pid' => getmypid(), 'token' => 'another', 'startTime' => '']));
        touch($lock->path(), time() - 20);
        clearstatcache();
        $before = (int) filemtime($lock->path());

        $lock->touch();
        clearstatcache();

        self::assertSame($before, (int) filemtime($lock->path()));
    }

    /**
     * @return iterable<string, array{string, string|null}>
     */
    public static function devtoolsUrls(): iterable
    {
        yield 'loopback' => ['ws://127.0.0.1:9222/devtools/browser/abc', 'http://127.0.0.1:9222'];
        yield 'localhost' => ['ws://localhost:9223/devtools/browser/abc', 'http://localhost:9223'];
        yield 'ipv6 loopback' => ['ws://[::1]:9224/devtools/browser/abc', 'http://[::1]:9224'];
        yield 'no port' => ['ws://127.0.0.1/devtools/browser/abc', 'http://127.0.0.1:80'];
        yield 'a remote host' => ['ws://browser.example.com:9222/devtools/browser/abc', null];
        yield 'an encrypted endpoint' => ['wss://127.0.0.1:9222/devtools/browser/abc', null];
        yield 'not a url' => ['not a url', null];
    }

    #[Test]
    #[\PHPUnit\Framework\Attributes\DataProvider('devtoolsUrls')]
    public function the_devtools_endpoint_is_derived_only_from_a_loopback_websocket(string $url, ?string $expected): void
    {
        self::assertSame($expected, Sessions::devtoolsHttpBase($url));
    }

    /**
     * A client whose cache home keeps the records inside this case.
     */
    private function client(): \Nhrbuilds\Flashbrowse\Flashbrowse
    {
        $this->setEnv('XDG_CACHE_HOME');
        putenv('XDG_CACHE_HOME=' . $this->work . '/xdg');

        return $this->fakeClient();
    }

    private function prepareSessionDirectory(): void
    {
        $directory = dirname($this->sessionPath('work'));
        if (!is_dir($directory)) {
            mkdir($directory, 0700, true);
        }
    }

    private function sessionPath(string $id): string
    {
        return $this->work . '/xdg/flashbrowse/sessions/' . $id . '.json';
    }

    /**
     * @return list<string>
     */
    private function sessionFiles(): array
    {
        $directory = $this->work . '/xdg/flashbrowse/sessions';
        if (!is_dir($directory)) {
            return [];
        }

        return array_values(array_diff(scandir($directory) ?: [], ['.', '..']));
    }

    private function writeRecord(string $id, int $pid, string $wsUrl = 'ws://127.0.0.1:9/devtools/browser/fake', string $target = 'target-1'): void
    {
        $directory = dirname($this->sessionPath($id));
        if (!is_dir($directory)) {
            mkdir($directory, 0700, true);
        }
        file_put_contents($this->sessionPath($id), json_encode([
            'schema' => 4,
            'engine' => 'chrome',
            'browser_ws_url' => $wsUrl,
            'target_id' => $target,
            'pid' => $pid,
            'user_data_dir' => '/tmp/profile',
            'created_at' => time(),
        ], JSON_UNESCAPED_SLASHES));
    }

    /**
     * A process whose command line names a browser, which is what makes a
     * session record count as live.
     */
    private function startFakeBrowser(): int
    {
        return $this->startProcess([PHP_BINARY, '-r', 'sleep(30);', 'chrome'], 'chrome');
    }

    /**
     * @param list<string> $command
     * @param string|null $appears What the command line must show before the
     *                             process counts as started.
     */
    private function startProcess(array $command, ?string $appears = null): int
    {
        $descriptors = [0 => ['pipe', 'r'], 1 => ['pipe', 'w'], 2 => ['pipe', 'w']];
        $pipes = [];
        $process = proc_open($command, $descriptors, $pipes);
        self::assertIsResource($process);
        foreach ($pipes as $pipe) {
            fclose($pipe);
        }
        $status = proc_get_status($process);
        self::assertTrue($status['running']);
        $pid = (int) $status['pid'];
        $this->children[] = [$process, $pid];
        // The pid exists before the child's own exec, so the command line is
        // what says this process is the one a record names.
        $deadline = microtime(true) + 5.0;
        while (microtime(true) < $deadline) {
            $command_line = (string) @file_get_contents('/proc/' . $pid . '/cmdline');
            if ($command_line !== '' && ($appears === null || str_contains($command_line, $appears))) {
                break;
            }
            usleep(10000);
        }

        return $pid;
    }

    private function devtoolsPort(): int
    {
        self::assertNotNull($this->devtools);

        return $this->devtools->port();
    }
}
