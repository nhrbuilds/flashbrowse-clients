<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Tests;

use Nhrbuilds\Flashbrowse\Exception\FlashbrowseException;
use Nhrbuilds\Flashbrowse\Internal\Sessions;
use Nhrbuilds\Flashbrowse\Options\CloseOptions;
use Nhrbuilds\Flashbrowse\Options\OpenOptions;
use Nhrbuilds\Flashbrowse\Options\RunOptions;
use Nhrbuilds\Flashbrowse\Options\SpawnOptions;
use PHPUnit\Framework\Attributes\Test;

/**
 * What a client leaves behind.
 *
 * PHP is request scoped, so the failure mode this file is about is not a leaked
 * thread but a leaked process and a leaked file descriptor.
 */
final class LifecycleTest extends TestCase
{
    #[Test]
    public function twelve_runs_leave_nothing_running(): void
    {
        $this->fakeMode('args');
        $client = $this->fakeClient();
        $pids = [];
        for ($run = 0; $run < 12; $run++) {
            self::assertSame('["doctor"]', $client->run(['doctor']));
        }
        foreach ($this->recordedRuns() as $entry) {
            $pids[] = (int) $entry['pid'];
        }
        self::assertCount(12, $pids);
        foreach ($pids as $pid) {
            self::assertFalse(Sessions::processAlive($pid), 'a run left a process behind');
        }
    }

    #[Test]
    public function twenty_runs_do_not_leak_file_descriptors(): void
    {
        $this->fakeMode('args');
        $client = $this->fakeClient();
        $client->run(['doctor']);
        $before = count(scandir('/proc/self/fd') ?: []);
        for ($run = 0; $run < 20; $run++) {
            $client->run(['doctor']);
        }
        $after = count(scandir('/proc/self/fd') ?: []);

        self::assertLessThan($before + 4, $after, 'each run leaked a pipe');
    }

    #[Test]
    public function a_client_still_works_after_a_timeout(): void
    {
        $client = $this->plannedClient();
        $this->plan(['mode' => 'hang', 'seconds' => 30]);
        try {
            $client->run(['doctor'], new RunOptions(timeoutSeconds: 0.3));
            self::fail('a timeout was reported as success');
        } catch (\Nhrbuilds\Flashbrowse\Exception\TimeoutException) {
            // Expected.
        }
        $this->plan(['mode' => 'args']);
        self::assertSame('["doctor"]', $client->run(['doctor']));
    }

    #[Test]
    public function a_client_still_works_after_an_output_limit(): void
    {
        $client = $this->plannedClient();
        $this->plan(['mode' => 'flood', 'bytes' => 500000]);
        try {
            $client->run(['doctor'], new RunOptions(maxOutputBytes: 1024));
            self::fail('output past the limit was accepted');
        } catch (\Nhrbuilds\Flashbrowse\Exception\OutputLimitException) {
            // Expected.
        }
        $this->plan(['mode' => 'args']);
        self::assertSame('["doctor"]', $client->run(['doctor']));
    }

    #[Test]
    public function a_client_still_works_after_a_failed_command(): void
    {
        $client = $this->plannedClient();
        $this->plan(['mode' => 'exit', 'exit' => 9]);
        try {
            $client->run(['doctor']);
            self::fail('a failure was reported as success');
        } catch (FlashbrowseException) {
            // Expected.
        }
        $this->plan(['mode' => 'args']);
        self::assertSame('["doctor"]', $client->run(['doctor']));
    }

    /**
     * A client whose fixture reads its behaviour from a file, so one client can
     * fail and then succeed without its environment changing.
     */
    private function plannedClient(): \Nhrbuilds\Flashbrowse\Flashbrowse
    {
        $plan = $this->planFile();
        $this->setEnv('FAKE_PLAN', 'FAKE_RECORD');
        putenv('FAKE_PLAN=' . $plan);
        putenv('FAKE_RECORD=' . $this->recordFile());
        $this->plan(['mode' => 'args']);

        return $this->fakeClient();
    }

    /**
     * @param array<string, mixed> $plan
     */
    private function plan(array $plan): void
    {
        file_put_contents($this->planFile(), json_encode($plan));
    }

    private function planFile(): string
    {
        return $this->work . '/plan.json';
    }

    #[Test]
    public function repeated_open_and_close_cycles_leave_no_records_or_locks(): void
    {
        $this->setEnv('XDG_CACHE_HOME');
        putenv('XDG_CACHE_HOME=' . $this->work . '/xdg');
        $client = $this->plannedClient();
        for ($cycle = 0; $cycle < 5; $cycle++) {
            $this->plan(['mode' => 'session']);
            $client->open('https://example.com/', new OpenOptions(sessionId: 'cycle'));
            $this->plan(['mode' => 'delete-session']);
            $client->close(new CloseOptions('cycle'));
        }
        $files = is_dir($this->work . '/xdg/flashbrowse/sessions')
            ? array_values(array_diff(scandir($this->work . '/xdg/flashbrowse/sessions') ?: [], ['.', '..']))
            : [];

        self::assertSame([], $files);
    }

    #[Test]
    public function a_disposed_child_is_gone(): void
    {
        $this->fakeMode('hang', ['FAKE_SECONDS' => '30']);
        $child = $this->fakeClient()->spawn(['doctor'], new SpawnOptions());
        $pid = (int) $child->pid();
        self::assertTrue(Sessions::processAlive($pid));

        $child->dispose();
        $deadline = microtime(true) + 5.0;
        while (microtime(true) < $deadline && Sessions::processAlive($pid)) {
            usleep(20000);
        }
        self::assertFalse(Sessions::processAlive($pid));
    }

    #[Test]
    public function no_child_is_left_defunct(): void
    {
        if (PHP_OS_FAMILY === 'Windows') {
            self::markTestSkipped('process states are a POSIX behaviour');
        }
        $this->fakeMode('exit', ['FAKE_EXIT' => '4']);
        try {
            $this->fakeClient()->run(['doctor']);
            self::fail('a failure was reported as success');
        } catch (FlashbrowseException) {
            // Expected.
        }
        $pid = (string) $this->recordedRuns()[0]['pid'];
        $output = (string) shell_exec('ps -A -o pid=,ppid=,stat= 2>/dev/null');
        $state = null;
        foreach (explode("\n", $output) as $line) {
            $fields = preg_split('/\s+/', trim($line)) ?: [];
            if (count($fields) >= 3 && $fields[0] === $pid) {
                $state = $fields[2];
            }
        }

        self::assertNull($state, 'the child this run started is still in the process table');
    }

    #[Test]
    public function the_same_client_can_be_used_for_every_command(): void
    {
        $this->fakeMode('args');
        $client = $this->fakeClient();
        foreach ([
            ['doctor'],
            ['stats', '--json'],
            ['dump', 'https://example.com/'],
            ['bench'],
            ['close', '--session-id', 'x'],
        ] as $args) {
            $output = $client->run($args);
            self::assertNotSame('', $output);
        }
        self::assertCount(5, $this->recordedRuns());
    }
}
