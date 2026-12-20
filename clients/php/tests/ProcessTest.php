<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Tests;

use Nhrbuilds\Flashbrowse\Exception\BinaryException;
use Nhrbuilds\Flashbrowse\Exception\FlashbrowseException;
use Nhrbuilds\Flashbrowse\Exception\OutputLimitException;
use Nhrbuilds\Flashbrowse\Exception\TimeoutException;
use Nhrbuilds\Flashbrowse\Internal\Sessions;
use Nhrbuilds\Flashbrowse\Options\RunOptions;
use Nhrbuilds\Flashbrowse\Options\SpawnOptions;
use PHPUnit\Framework\Attributes\DataProvider;
use PHPUnit\Framework\Attributes\Test;

/**
 * Running one command: what comes back, and what is left behind.
 */
final class ProcessTest extends TestCase
{
    #[Test]
    public function standard_output_is_returned_untouched(): void
    {
        $this->fakeMode('raw');
        $output = $this->fakeClient()->run(['--version']);

        self::assertSame("flashbrowse 1.13.0 \n\n", $output, 'no trim, no split, no parsing');
    }

    #[Test]
    public function a_failing_command_raises_a_typed_failure_with_its_evidence(): void
    {
        $this->fakeMode('exit', ['FAKE_EXIT' => '3', 'FAKE_STDERR' => "boom: the page could not be opened\n"]);

        try {
            $this->fakeClient()->run(['open', 'https://example.com/']);
            self::fail('a non zero exit was reported as success');
        } catch (FlashbrowseException $failure) {
            self::assertSame(3, $failure->exitCode);
            self::assertStringContainsString('boom', $failure->stderr);
            self::assertSame(['open', 'https://example.com/'], $failure->command);
            self::assertNotNull($failure->binaryPath);
            self::assertSame('flashbrowse exited with code 3', $failure->getMessage());
        }
    }

    /**
     * Every exit code the fault matrix names, carried as the number the child
     * really exited with.
     *
     * @return iterable<string, array{int}>
     */
    public static function exitCodes(): iterable
    {
        foreach ([1, 2, 64, 126, 127, 130, 137] as $code) {
            yield 'exit ' . $code => [$code];
        }
    }

    #[Test]
    #[DataProvider('exitCodes')]
    public function an_exit_code_is_reported_exactly(int $code): void
    {
        $this->fakeMode('exit', ['FAKE_EXIT' => (string) $code]);
        try {
            $this->fakeClient()->run(['doctor']);
            self::fail('exit code ' . $code . ' was reported as success');
        } catch (FlashbrowseException $failure) {
            self::assertSame($code, $failure->exitCode);
            self::assertNull($failure->signal);
        }
    }

    #[Test]
    public function a_signal_that_ended_the_child_is_reported_as_a_signal(): void
    {
        if (PHP_OS_FAMILY === 'Windows') {
            self::markTestSkipped('signals are a POSIX behaviour');
        }
        $this->fakeMode('signal');
        try {
            $this->fakeClient()->run(['doctor']);
            self::fail('a signalled child was reported as success');
        } catch (FlashbrowseException $failure) {
            self::assertSame(15, $failure->signal);
            self::assertStringContainsString('signal 15', $failure->getMessage());
        }
    }

    #[Test]
    public function output_past_the_limit_stops_the_child(): void
    {
        $this->fakeMode('flood', ['FAKE_BYTES' => '4000000']);
        $started = microtime(true);
        try {
            $this->fakeClient()->run(['doctor'], new RunOptions(maxOutputBytes: 4096));
            self::fail('output past the limit was accepted');
        } catch (OutputLimitException $failure) {
            self::assertStringContainsString('4096 byte output limit', $failure->getMessage());
        }
        self::assertLessThan(10.0, microtime(true) - $started, 'the child was drained instead of stopped');
        $pid = (int) $this->recordedRuns()[0]['pid'];
        self::assertFalse(Sessions::processAlive($pid), 'the child survived the output limit');
    }

    #[Test]
    public function output_below_the_limit_is_never_truncated(): void
    {
        $this->fakeMode('flood', ['FAKE_BYTES' => '2000000', 'FAKE_CHUNK' => '65536']);
        $output = $this->fakeClient()->run(['doctor'], new RunOptions(maxOutputBytes: 4000000));

        self::assertSame(2000000, strlen($output), 'reading output must not truncate it');
    }

    #[Test]
    public function output_exactly_at_the_limit_is_returned(): void
    {
        $this->fakeMode('flood', ['FAKE_BYTES' => '65536', 'FAKE_CHUNK' => '65536']);
        $output = $this->fakeClient()->run(['doctor'], new RunOptions(maxOutputBytes: 65536));

        self::assertSame(65536, strlen($output));
    }

    #[Test]
    public function a_stderr_flood_does_not_block_standard_output(): void
    {
        $this->fakeMode('stderr-flood', ['FAKE_BYTES' => '2000000']);
        $output = $this->fakeClient()->run(['doctor']);

        self::assertSame("done\n", $output, 'a full stderr pipe must not stall the child');
    }

    #[Test]
    public function a_stderr_tail_is_marked_when_earlier_output_was_dropped(): void
    {
        $this->fakeMode('stderr-flood', ['FAKE_BYTES' => '2000000', 'FAKE_EXIT' => '2']);
        try {
            $this->fakeClient()->run(['doctor']);
            self::fail('a successful run cannot carry a stderr excerpt');
        } catch (FlashbrowseException $failure) {
            self::assertStringStartsWith('[stderr excerpt truncated]', $failure->stderr);
            self::assertLessThanOrEqual(FlashbrowseException::STDERR_TAIL_BYTES + 64, strlen($failure->stderr));
        }
    }

    #[Test]
    public function a_timeout_ends_the_process(): void
    {
        $this->fakeMode('hang', ['FAKE_SECONDS' => '30']);
        $started = microtime(true);
        try {
            $this->fakeClient()->run(['doctor'], new RunOptions(timeoutSeconds: 0.5));
            self::fail('a command that ran past its timeout was reported as success');
        } catch (TimeoutException $failure) {
            self::assertStringContainsString('did not finish within 0.5 seconds', $failure->getMessage());
        }
        self::assertLessThan(10.0, microtime(true) - $started);
        $pid = (int) $this->recordedRuns()[0]['pid'];
        self::assertFalse(Sessions::processAlive($pid), 'the child survived its timeout');
    }

    #[Test]
    public function a_child_that_ignores_sigterm_is_escalated(): void
    {
        if (PHP_OS_FAMILY === 'Windows') {
            self::markTestSkipped('signals are a POSIX behaviour');
        }
        $this->fakeMode('ignore-term', ['FAKE_SECONDS' => '60']);
        $started = microtime(true);
        try {
            $this->fakeClient()->run(['doctor'], new RunOptions(timeoutSeconds: 0.4));
            self::fail('a child that ignored SIGTERM was left running');
        } catch (TimeoutException) {
            // The escalation is what makes this return at all.
        }
        self::assertLessThan(10.0, microtime(true) - $started, 'the child had to be killed, not waited for');
        $pid = (int) $this->recordedRuns()[0]['pid'];
        self::assertFalse(Sessions::processAlive($pid));
    }

    #[Test]
    public function a_child_left_behind_by_the_command_is_ended_too(): void
    {
        if (PHP_OS_FAMILY === 'Windows') {
            self::markTestSkipped('descendant collection is a POSIX behaviour here');
        }
        $marker = $this->work . '/grandchild.pid';
        $this->fakeMode('grandchild', ['FAKE_MARKER' => $marker, 'FAKE_SECONDS' => '60']);
        try {
            $this->fakeClient()->run(['doctor'], new RunOptions(timeoutSeconds: 1.0));
            self::fail('the command was reported as success');
        } catch (TimeoutException) {
            // Expected: the fixture never finishes.
        }
        $deadline = microtime(true) + 5.0;
        $content = '';
        while (microtime(true) < $deadline) {
            $content = is_file($marker) ? trim((string) file_get_contents($marker)) : '';
            if ($content !== '') {
                break;
            }
            usleep(20000);
        }
        self::assertNotSame('', $content, 'the fixture never started a grandchild');
        $grandchild = (int) $content;
        $gone = microtime(true) + 5.0;
        while (microtime(true) < $gone && Sessions::processAlive($grandchild)) {
            usleep(20000);
        }
        self::assertFalse(Sessions::processAlive($grandchild), 'the grandchild survived the run');
    }

    #[Test]
    public function a_missing_executable_is_named_with_the_remedy(): void
    {
        $this->isolatedPath();
        putenv('FLASHBROWSE_BIN');
        putenv('FLASHBROWSE_DOWNLOAD_BASE_URL=http://127.0.0.1:' . ReleaseServer::freePort());
        $client = $this->fakeClient(['binaryPath' => null]);

        $this->expectException(BinaryException::class);
        $client->run(['doctor']);
    }

    #[Test]
    public function a_non_executable_configured_file_cannot_start(): void
    {
        $path = $this->work . '/not-executable';
        file_put_contents($path, "#!/usr/bin/env php\n<?php echo 'hi';\n");
        chmod($path, 0644);
        $this->fakeMode('args');

        try {
            $this->fakeClient(['binaryPath' => $path])->run(['doctor']);
            self::fail('a non executable file was started');
        } catch (FlashbrowseException $failure) {
            self::assertStringContainsString('could not start', $failure->getMessage());
            self::assertSame($path, $failure->binaryPath);
        }
    }

    #[Test]
    public function the_environment_reaches_the_child(): void
    {
        $this->fakeMode('env');
        $client = $this->fakeClient(['env' => ['FAKE_EXTRA' => 'from the client']]);
        $decoded = json_decode($client->run(['doctor'], new RunOptions(env: ['EXTRA' => 'from the call'])), true);

        self::assertSame('from the client', $decoded['env']['FAKE_EXTRA']);
        self::assertSame('from the call', $decoded['env']['EXTRA']);
    }

    #[Test]
    public function the_working_directory_is_the_one_configured(): void
    {
        $this->fakeMode('env');
        $directory = $this->work . '/elsewhere';
        mkdir($directory, 0755, true);
        $decoded = json_decode($this->fakeClient()->run(['doctor'], new RunOptions(cwd: $directory)), true);

        self::assertSame(realpath($directory), realpath($decoded['cwd']));
    }

    #[Test]
    public function a_command_word_value_is_never_mistaken_for_the_command(): void
    {
        $this->fakeMode('args');
        $this->fakeClient(['engine' => 'firefox'])->run(['open', 'https://example.com/']);

        self::assertSame(['--engine', 'firefox', 'open', 'https://example.com/'], $this->lastArgv());
    }

    #[Test]
    public function a_spawned_child_hands_its_streams_to_the_caller(): void
    {
        $this->fakeMode('args');
        $child = $this->fakeClient()->spawn(['doctor'], new SpawnOptions());
        self::assertIsResource($child->stdout());
        self::assertIsResource($child->stderr());
        self::assertIsResource($child->stdin());
        self::assertSame(0, $child->wait(), 'a successful child exits with 0');
        $child->close();
    }

    #[Test]
    public function a_spawned_child_that_is_stopped_reports_a_signal(): void
    {
        if (PHP_OS_FAMILY === 'Windows') {
            self::markTestSkipped('signals are a POSIX behaviour');
        }
        $this->fakeMode('hang', ['FAKE_SECONDS' => '30']);
        $child = $this->fakeClient()->spawn(['doctor'], new SpawnOptions());
        $pid = $child->pid();
        self::assertNotNull($pid);
        $child->signal(15);
        self::assertNull($child->wait(), 'a signalled child has no exit code');
        $child->close();
        self::assertFalse(Sessions::processAlive($pid));
    }

    #[Test]
    public function the_passthrough_mode_returns_the_child_exit_code(): void
    {
        $this->fakeMode('exit', ['FAKE_EXIT' => '2']);
        $child = $this->fakeClient()->spawn(['doctor'], new SpawnOptions(inherit: true));
        self::assertSame(2, $child->wait());
        $child->close();
    }
}
