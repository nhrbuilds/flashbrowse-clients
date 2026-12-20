<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Tests;

use Nhrbuilds\Flashbrowse\Exception\BinaryException;
use Nhrbuilds\Flashbrowse\Exception\DependencyException;
use Nhrbuilds\Flashbrowse\Exception\FlashbrowseException;
use Nhrbuilds\Flashbrowse\Exception\McpException;
use Nhrbuilds\Flashbrowse\Exception\McpTimeoutException;
use Nhrbuilds\Flashbrowse\Exception\OutputLimitException;
use Nhrbuilds\Flashbrowse\Exception\SessionException;
use Nhrbuilds\Flashbrowse\Exception\TimeoutException;
use Nhrbuilds\Flashbrowse\Exception\VerificationException;
use Nhrbuilds\Flashbrowse\Options\RunOptions;
use PHPUnit\Framework\Attributes\Test;

/**
 * The failure surface: what each failure is, and what it carries.
 */
final class ErrorsTest extends TestCase
{
    /**
     * @return iterable<string, array{FlashbrowseException}>
     */
    public static function failures(): iterable
    {
        yield 'base' => [new FlashbrowseException('base')];
        yield 'binary' => [new BinaryException('binary')];
        yield 'verification' => [new VerificationException('verification')];
        yield 'timeout' => [new TimeoutException('timeout')];
        yield 'output limit' => [new OutputLimitException('output')];
        yield 'session' => [new SessionException('session')];
        yield 'dependency' => [new DependencyException('dependency')];
        yield 'mcp' => [new McpException('mcp')];
        yield 'mcp timeout' => [new McpTimeoutException('mcp timeout')];
    }

    #[Test]
    #[\PHPUnit\Framework\Attributes\DataProvider('failures')]
    public function every_failure_is_one_the_caller_can_catch_together(FlashbrowseException $failure): void
    {
        self::assertInstanceOf(FlashbrowseException::class, $failure);
        self::assertSame([], $failure->command);
        self::assertNull($failure->binaryPath);
        self::assertNull($failure->exitCode);
        self::assertNull($failure->signal);
        self::assertSame('', $failure->stderr);
    }

    #[Test]
    public function a_verification_failure_is_a_binary_failure(): void
    {
        self::assertInstanceOf(BinaryException::class, new VerificationException('v'));
    }

    #[Test]
    public function a_timeout_failure_is_a_mcp_failure_too(): void
    {
        $failure = new McpTimeoutException('slow', method: 'tools/call');

        self::assertInstanceOf(McpException::class, $failure);
        self::assertInstanceOf(FlashbrowseException::class, $failure);
        self::assertSame('tools/call', $failure->method);
    }

    #[Test]
    public function every_field_of_a_real_failure_is_filled_in(): void
    {
        $this->fakeMode('exit', ['FAKE_EXIT' => '7', 'FAKE_STDERR' => "detail\n"]);
        try {
            $this->fakeClient()->run(['act', '3']);
            self::fail('a failing command was reported as success');
        } catch (FlashbrowseException $failure) {
            self::assertSame(['act', '3'], $failure->command);
            self::assertSame(self::fakeBinary(), $failure->binaryPath);
            self::assertSame(7, $failure->exitCode);
            self::assertNull($failure->signal);
            self::assertSame("detail\n", $failure->stderr);
        }
    }

    #[Test]
    public function a_signal_is_a_field_and_not_an_exit_code(): void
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
            self::assertSame(0, $failure->exitCode ?? 0, 'a signalled child has no exit code');
        }
    }

    #[Test]
    public function the_summary_carries_the_evidence_in_one_line(): void
    {
        $failure = new FlashbrowseException(
            'flashbrowse exited with code 3',
            command: ['open', 'a b'],
            binaryPath: '/usr/bin/flashbrowse',
            exitCode: 3,
            stderr: "boom\n",
        );

        self::assertSame(
            "flashbrowse exited with code 3 (exit code 3) (command: open 'a b') (stderr: boom)",
            $failure->summary(),
        );
    }

    #[Test]
    public function the_command_line_quotes_what_holds_a_space(): void
    {
        self::assertSame(
            "act 3 --value 'a value' --section=-dash",
            FlashbrowseException::renderCommand(['act', '3', '--value', 'a value', "--section=-dash"]),
        );
    }

    #[Test]
    public function the_command_line_quotes_a_single_quote(): void
    {
        self::assertSame("open 'it'\\''s'", FlashbrowseException::renderCommand(['open', "it's"]));
    }

    #[Test]
    public function an_mcp_failure_carries_the_server_error(): void
    {
        $failure = new McpException('bad params', errorCode: -32602, method: 'tools/call', data: ['reason' => 'x']);

        self::assertSame(-32602, $failure->errorCode);
        self::assertSame(-32602, $failure->getCode(), 'the JSON-RPC code is also what getCode returns');
        self::assertSame('tools/call', $failure->method);
        self::assertSame(['reason' => 'x'], $failure->data);
    }

    #[Test]
    public function an_mcp_failure_without_a_code_reports_zero(): void
    {
        $failure = new McpException('framing broke');

        self::assertNull($failure->errorCode);
        self::assertSame(0, $failure->getCode());
    }

    #[Test]
    public function a_failure_keeps_the_failure_it_wraps(): void
    {
        $cause = new \RuntimeException('the cause');
        $failure = new FlashbrowseException('the effect', previous: $cause);

        self::assertSame($cause, $failure->getPrevious());
    }

    #[Test]
    public function a_timeout_names_the_argv_that_ran_too_long(): void
    {
        $this->fakeMode('hang', ['FAKE_SECONDS' => '30']);
        try {
            $this->fakeClient()->run(['dump', 'https://example.com/'], new RunOptions(timeoutSeconds: 0.3));
            self::fail('a timeout was reported as success');
        } catch (TimeoutException $failure) {
            self::assertStringContainsString('dump https://example.com/', $failure->getMessage());
            self::assertSame(['dump', 'https://example.com/'], $failure->command);
        }
    }

    #[Test]
    public function an_output_limit_names_the_limit_it_passed(): void
    {
        $this->fakeMode('flood', ['FAKE_BYTES' => '1000000']);
        try {
            $this->fakeClient()->run(['doctor'], new RunOptions(maxOutputBytes: 2048));
            self::fail('output past the limit was accepted');
        } catch (OutputLimitException $failure) {
            self::assertStringContainsString('2048', $failure->getMessage());
        }
    }

    #[Test]
    public function the_output_of_a_command_that_failed_is_carried(): void
    {
        $this->fakeMode('args', ['FAKE_EXIT' => '1']);
        try {
            $this->fakeClient()->run(['open', 'https://example.com/']);
            self::fail('a failure was reported as success');
        } catch (FlashbrowseException $failure) {
            self::assertSame('["open","https://example.com/"]', $failure->output, 'the answer a failing command printed was thrown away');
        }
    }

    #[Test]
    public function a_failure_without_output_carries_an_empty_string(): void
    {
        $this->fakeMode('exit', ['FAKE_EXIT' => '1', 'FAKE_STDERR' => "only stderr\n"]);
        try {
            $this->fakeClient()->run(['doctor']);
            self::fail('a failure was reported as success');
        } catch (FlashbrowseException $failure) {
            self::assertSame('', $failure->output);
            self::assertSame("only stderr\n", $failure->stderr);
        }
    }

    #[Test]
    public function the_terminal_status_of_a_child_is_read_once(): void
    {
        $this->fakeMode('exit', ['FAKE_EXIT' => '5']);
        $child = $this->fakeClient()->spawn(['doctor'], new \Nhrbuilds\Flashbrowse\Options\SpawnOptions());
        $pid = (int) $child->pid();
        $deadline = microtime(true) + 5.0;
        while (microtime(true) < $deadline && $child->isRunning()) {
            usleep(10000);
        }
        self::assertFalse($child->isRunning());
        // PHP answers proc_get_status once after an exit and reports -1 later,
        // so the answer must not be asked for a second time.
        self::assertSame(5, $child->exitCode());
        self::assertSame(5, $child->exitCode());
        self::assertSame(5, $child->wait());
        self::assertNull($child->signalNumber());
        self::assertSame($pid, $child->pid());
        $child->close();
    }

    #[Test]
    public function a_pin_failure_is_a_dependency_failure(): void
    {
        $this->expectException(DependencyException::class);
        \Nhrbuilds\Flashbrowse\Pin::fromJson('{ broken');
    }
}
