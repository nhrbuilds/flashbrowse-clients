<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Tests;

use Nhrbuilds\Flashbrowse\Flashbrowse;
use Nhrbuilds\Flashbrowse\Options\ClientOptions;

/**
 * The base of every case: a temporary directory of its own, an environment it
 * puts back, and the fixtures the client is driven with.
 */
abstract class TestCase extends \PHPUnit\Framework\TestCase
{
    /** Files the process opened, so a failed case does not leak them. */
    private array $pipes = [];

    protected string $work;

    /** @var array<string, string|false> */
    private array $savedEnvironment = [];

    protected function setUp(): void
    {
        $this->work = self::makeTempDir('fbphp');
    }

    protected function tearDown(): void
    {
        \Nhrbuilds\Flashbrowse\Internal\Platform::reset();
        $this->restoreEnvironment();
        self::removeTree($this->work);
    }

    /**
     * The executable fixture, run by the client exactly as a real binary would
     * be: it is a file on disk with a shebang and the execute bit.
     */
    public static function fakeBinary(): string
    {
        $path = FLASHBROWSE_PHP_ROOT . '/tests/Fixtures/fake-flashbrowse.php';
        if (!is_executable($path)) {
            @chmod($path, 0755);
        }

        return $path;
    }

    /**
     * The MCP server fixture.
     */
    public static function fakeServer(): string
    {
        $path = FLASHBROWSE_PHP_ROOT . '/tests/Fixtures/fake-mcp-server.php';
        if (!is_executable($path)) {
            @chmod($path, 0755);
        }

        return $path;
    }

    /**
     * A client that runs the fake executable, in this case's directory.
     */
    protected function fakeClient(array $options = []): Flashbrowse
    {
        return new Flashbrowse(new ClientOptions(
            binaryPath: array_key_exists('binaryPath', $options) ? $options['binaryPath'] : self::fakeBinary(),
            cacheDir: array_key_exists('cacheDir', $options) ? $options['cacheDir'] : $this->work . '/cache',
            downloadBaseUrl: $options['downloadBaseUrl'] ?? null,
            cwd: array_key_exists('cwd', $options) ? $options['cwd'] : $this->work,
            pin: $options['pin'] ?? null,
            env: $options['env'] ?? [],
            engine: $options['engine'] ?? null,
            chromePath: $options['chromePath'] ?? null,
            firefoxPath: $options['firefoxPath'] ?? null,
            chromeVariant: $options['chromeVariant'] ?? null,
            textOnly: $options['textOnly'] ?? false,
            fullRender: $options['fullRender'] ?? false,
            resourcePolicy: $options['resourcePolicy'] ?? null,
            stealthProfile: $options['stealthProfile'] ?? null,
            wssCaFile: $options['wssCaFile'] ?? null,
            wssInsecure: $options['wssInsecure'] ?? false,
            noSandbox: $options['noSandbox'] ?? null,
            allowFile: $options['allowFile'] ?? null,
            verbose: $options['verbose'] ?? false,
            logFormat: $options['logFormat'] ?? null,
            treeFormat: $options['treeFormat'] ?? null,
        ));
    }

    /**
     * The file the fake appends its argv to.
     */
    protected function recordFile(): string
    {
        return $this->work . '/record.jsonl';
    }

    /**
     * What the fake was asked to run, as a list of argv arrays.
     *
     * @return list<array{argv: list<string>, cwd: string, pid: int, env: array<string, mixed>}>
     */
    protected function recordedRuns(): array
    {
        $file = $this->recordFile();
        if (!is_file($file)) {
            return [];
        }
        $runs = [];
        foreach (explode("\n", (string) file_get_contents($file)) as $line) {
            if (trim($line) === '') {
                continue;
            }
            $decoded = json_decode($line, true);
            if (is_array($decoded)) {
                $runs[] = $decoded;
            }
        }

        return $runs;
    }

    /**
     * The last argv the fake received.
     *
     * @return list<string>
     */
    protected function lastArgv(): array
    {
        $runs = $this->recordedRuns();
        self::assertNotSame([], $runs, 'the fake executable was never run');

        return $runs[count($runs) - 1]['argv'];
    }

    /**
     * Sets environment variables for the rest of this case, and remembers what
     * to put back.
     */
    protected function setEnv(string ...$names): void
    {
        foreach ($names as $name) {
            if (!array_key_exists($name, $this->savedEnvironment)) {
                $this->savedEnvironment[$name] = getenv($name);
            }
        }
    }

    /**
     * Gives the fake a mode and its settings.
     *
     * @param array<string, string|null> $values
     */
    protected function fakeMode(string $mode, array $values = []): void
    {
        $this->setEnv('FAKE_MODE', 'FAKE_RECORD', 'FAKE_EXTRA');
        foreach ($values as $name => $value) {
            $this->setEnv($name);
            if ($value === null) {
                putenv($name);

                continue;
            }
            putenv($name . '=' . $value);
        }
        putenv('FAKE_MODE=' . $mode);
        putenv('FAKE_RECORD=' . $this->recordFile());
    }

    /**
     * Gives the offline resolution chain a PATH of its own, so the real
     * flashbrowse on this machine is never found.
     */
    protected function isolatedPath(): string
    {
        $this->setEnv('PATH', 'FLASHBROWSE_BIN', 'XDG_CACHE_HOME', 'FLASHBROWSE_PHP_CACHE', 'FLASHBROWSE_DOWNLOAD_BASE_URL', 'FLASHBROWSE_PHP_PLATFORM', 'HOME');
        putenv('PATH=' . $this->phpOnPath());

        return $this->phpOnPath();
    }

    /**
     * A directory holding a `php` symlink and nothing else.
     *
     * The fixtures are PHP scripts with a `#!/usr/bin/env php` shebang, so an
     * isolated PATH still has to let them start; what it must not contain is a
     * flashbrowse.
     */
    protected function phpOnPath(): string
    {
        $directory = $this->work . '/php-bin';
        if (!is_dir($directory)) {
            mkdir($directory, 0755, true);
        }
        $link = $directory . '/php';
        if (!file_exists($link)) {
            symlink(PHP_BINARY, $link);
        }

        return $directory;
    }

    /**
     * A PATH made of the given directories, after the one that holds php.
     */
    protected function pathWith(string ...$directories): string
    {
        return implode(PATH_SEPARATOR, array_merge([$this->phpOnPath()], $directories));
    }

    /**
     * A JSON contract file from spec/.
     *
     * @return array<string, mixed>
     */
    public static function spec(string $name): array
    {
        $path = FLASHBROWSE_REPO_ROOT . '/spec/' . $name;
        self::assertFileExists($path, 'the shared spec file is missing');
        $decoded = json_decode((string) file_get_contents($path), true);
        self::assertIsArray($decoded, $path . ' is not valid JSON');

        return $decoded;
    }

    /**
     * The shared pin.
     *
     * @return array<string, mixed>
     */
    public static function pinFile(): array
    {
        $path = FLASHBROWSE_REPO_ROOT . '/pins/native.json';
        self::assertFileExists($path);
        $decoded = json_decode((string) file_get_contents($path), true);
        self::assertIsArray($decoded);

        return $decoded;
    }

    /**
     * A binary for the cases that need a real one: FLASHBROWSE_TEST_BINARY, or
     * the ordinary resolution chain. With FLASHBROWSE_REQUIRE_TEST_DEPS set, a
     * missing one is a failure rather than a skip.
     */
    protected static function requireBinary(): string
    {
        $configured = getenv('FLASHBROWSE_TEST_BINARY');
        if (is_string($configured) && $configured !== '' && is_executable($configured)) {
            return $configured;
        }
        $found = null;
        foreach (explode(PATH_SEPARATOR, (string) getenv('PATH')) as $directory) {
            $candidate = $directory . DIRECTORY_SEPARATOR . 'flashbrowse';
            if ($directory !== '' && is_file($candidate) && is_executable($candidate)) {
                $found = $candidate;
                break;
            }
        }
        if ($found === null && getenv('FLASHBROWSE_REQUIRE_TEST_DEPS') === '1') {
            self::fail('FLASHBROWSE_REQUIRE_TEST_DEPS=1 but no flashbrowse binary was found');
        }
        if ($found === null) {
            self::markTestSkipped('needs a flashbrowse binary: set FLASHBROWSE_TEST_BINARY or put one on PATH');
        }

        return $found;
    }

    protected static function makeTempDir(string $prefix): string
    {
        $path = sys_get_temp_dir() . DIRECTORY_SEPARATOR . $prefix . '-' . bin2hex(random_bytes(6));
        if (!mkdir($path, 0755, true) && !is_dir($path)) {
            self::fail('could not create a temporary directory');
        }

        return $path;
    }

    protected static function removeTree(string $path): void
    {
        if ($path === '' || !file_exists($path)) {
            return;
        }
        if (is_dir($path) && !is_link($path)) {
            foreach (scandir($path) ?: [] as $entry) {
                if ($entry === '.' || $entry === '..') {
                    continue;
                }
                self::removeTree($path . DIRECTORY_SEPARATOR . $entry);
            }
            @rmdir($path);

            return;
        }
        @unlink($path);
    }

    private function restoreEnvironment(): void
    {
        foreach ($this->savedEnvironment as $name => $value) {
            if ($value === false) {
                putenv($name);

                continue;
            }
            putenv($name . '=' . $value);
        }
        $this->savedEnvironment = [];
    }
}
