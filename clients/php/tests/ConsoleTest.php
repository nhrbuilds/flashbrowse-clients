<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Tests;

use Nhrbuilds\Flashbrowse\Console;
use PHPUnit\Framework\Attributes\Test;

/**
 * The `flashbrowse-php` command line: a passthrough that keeps its promises.
 *
 * Each case runs the real script in its own process, which is how a user runs
 * it, so the exit code and the streams are the ones a shell would see.
 */
final class ConsoleTest extends TestCase
{
    #[Test]
    public function the_version_is_the_natives(): void
    {
        $this->fakeMode('version');
        $result = $this->console(['--version']);

        self::assertSame(0, $result['code']);
        self::assertSame("flashbrowse 1.13.0\n", $result['stdout']);
    }

    #[Test]
    public function the_exit_code_is_the_childs(): void
    {
        $this->fakeMode('exit', ['FAKE_EXIT' => '7', 'FAKE_STDERR' => "nope\n"]);
        $result = $this->console(['doctor']);

        self::assertSame(7, $result['code']);
        self::assertSame("nope\n", $result['stderr']);
    }

    #[Test]
    public function the_arguments_are_forwarded_unchanged(): void
    {
        $this->fakeMode('args');
        $this->console(['dump', 'https://example.com/a b', '--format', 'raw', '--section', '-dash']);

        // The passthrough forwards and never re-renders, so a dash-led value
        // stays exactly where the caller put it.
        self::assertSame(['dump', 'https://example.com/a b', '--format', 'raw', '--section', '-dash'], $this->lastArgv());
    }

    #[Test]
    public function a_flag_before_the_command_word_is_forwarded(): void
    {
        $this->fakeMode('args');
        $this->console(['--engine', 'firefox', '--verbose', 'doctor']);

        self::assertSame(['--engine', 'firefox', '--verbose', 'doctor'], $this->lastArgv());
    }

    #[Test]
    public function an_unguarded_update_is_refused(): void
    {
        $this->fakeMode('version');
        $result = $this->console(['update']);

        self::assertSame(1, $result['code']);
        self::assertStringContainsString('only checks the release channel', $result['stderr']);
        self::assertSame([], $this->recordedRuns(), 'nothing may be spawned for a refused update');
    }

    #[Test]
    public function an_update_with_check_is_forwarded(): void
    {
        $this->fakeMode('args');
        $result = $this->console(['update', '--check']);

        self::assertSame(0, $result['code']);
        self::assertSame(['update', '--check'], $this->lastArgv());
    }

    #[Test]
    public function a_help_request_is_never_refused(): void
    {
        $this->fakeMode('args');
        $result = $this->console(['update', '--help']);

        self::assertSame(0, $result['code']);
        self::assertSame(['update', '--help'], $this->lastArgv());
    }

    #[Test]
    public function the_command_word_is_found_after_a_value(): void
    {
        self::assertTrue(Console::isUpdateCommand(['--engine', 'firefox', 'update']));
        self::assertFalse(Console::isUpdateCommand(['--engine', 'firefox', 'doctor']));
        self::assertFalse(Console::isUpdateCommand(['open', 'update']));
        self::assertFalse(Console::isUpdateCommand([]));
    }

    #[Test]
    public function a_missing_binary_exits_with_a_message(): void
    {
        $this->isolatedPath();
        $this->setEnv('FLASHBROWSE_DOWNLOAD_BASE_URL');
        putenv('FLASHBROWSE_BIN');
        putenv('FLASHBROWSE_DOWNLOAD_BASE_URL=http://127.0.0.1:' . ReleaseServer::freePort());
        $result = $this->console(['doctor'], false);

        self::assertSame(1, $result['code']);
        self::assertNotSame('', $result['stderr']);
    }

    /**
     * Runs the script as a user would, with this case's environment.
     *
     * @param list<string> $arguments
     * @return array{code: int, stdout: string, stderr: string}
     */
    private function console(array $arguments, bool $withBinary = true): array
    {
        $this->setEnv('FLASHBROWSE_BIN');
        putenv($withBinary ? 'FLASHBROWSE_BIN=' . self::fakeBinary() : 'FLASHBROWSE_BIN');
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

        return ['code' => proc_close($process), 'stdout' => $stdout, 'stderr' => $stderr];
    }

}
