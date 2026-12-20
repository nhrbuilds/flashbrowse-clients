<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Tests;

use Nhrbuilds\Flashbrowse\Exception\BinaryException;
use Nhrbuilds\Flashbrowse\Exception\VerificationException;
use Nhrbuilds\Flashbrowse\Internal\Platform;
use Nhrbuilds\Flashbrowse\Pin;
use PHPUnit\Framework\Attributes\Test;

/**
 * Finding, verifying, and installing the native executable.
 *
 * Every case here runs the resolution chain for real: a fake release server on
 * a loopback port, a pin written from the archive that server holds, and a
 * cache directory of its own. Nothing resolves to the flashbrowse installed on
 * this machine.
 */
final class ResolutionTest extends TestCase
{
    /** A tiny executable that announces itself, used as the released binary. */
    private const RELEASED = "#!/usr/bin/env php\n<?php fwrite(STDOUT, \"flashbrowse 9.9.9\\n\");\n";

    private ?ReleaseServer $server = null;

    protected function tearDown(): void
    {
        $this->server?->stop();
        $this->server = null;
        Platform::reset();
        parent::tearDown();
    }

    #[Test]
    public function a_configured_executable_wins(): void
    {
        $this->fakeMode('args');
        $configured = $this->work . '/configured-flashbrowse';
        copy(self::fakeBinary(), $configured);
        chmod($configured, 0755);
        $other = $this->work . '/environment-flashbrowse';
        copy(self::fakeBinary(), $other);
        chmod($other, 0755);
        $this->isolatedPath();
        putenv('FLASHBROWSE_BIN=' . $other);
        putenv('FLASHBROWSE_DOWNLOAD_BASE_URL=' . 'http://127.0.0.1:' . ReleaseServer::freePort());
        $client = $this->fakeClient([
            'binaryPath' => $configured,
            'cacheDir' => $this->work . '/cache',
        ]);

        self::assertSame("[\"doctor\"]", $client->run(['doctor']));
        self::assertSame($configured, $client->resolveBinary());
    }

    #[Test]
    public function the_environment_variable_is_the_fallback(): void
    {
        $this->fakeMode('args');
        $fromEnvironment = $this->work . '/env-flashbrowse';
        copy(self::fakeBinary(), $fromEnvironment);
        chmod($fromEnvironment, 0755);
        $this->isolatedPath();
        putenv('FLASHBROWSE_BIN=' . $fromEnvironment);
        $client = $this->fakeClient(['binaryPath' => null]);

        self::assertSame($fromEnvironment, $client->resolveBinary());
        $configured = $this->work . '/configured-flashbrowse';
        copy(self::fakeBinary(), $configured);
        chmod($configured, 0755);
        self::assertSame($configured, $this->fakeClient(['binaryPath' => $configured])->resolveBinary());
    }

    #[Test]
    public function path_is_searched_and_a_non_executable_is_skipped(): void
    {
        $first = $this->work . '/first';
        $second = $this->work . '/second';
        mkdir($first, 0755, true);
        mkdir($second, 0755, true);
        copy(self::fakeBinary(), $first . '/flashbrowse');
        chmod($first . '/flashbrowse', 0644);
        copy(self::fakeBinary(), $second . '/flashbrowse');
        chmod($second . '/flashbrowse', 0755);
        $this->setEnv('PATH', 'FLASHBROWSE_BIN', 'XDG_CACHE_HOME');
        putenv('PATH=' . $this->pathWith($first, $second));
        putenv('FLASHBROWSE_BIN');
        putenv('XDG_CACHE_HOME=' . $this->work . '/xdg');
        $client = $this->fakeClient(['binaryPath' => null]);

        self::assertSame($second . '/flashbrowse', $client->resolveBinary());
    }

    #[Test]
    public function a_javascript_shim_on_path_is_refused(): void
    {
        $directory = $this->work . '/npm-bin';
        mkdir($directory, 0755, true);
        file_put_contents($directory . '/flashbrowse', "#!/usr/bin/env node\nconsole.log('shim');\n");
        chmod($directory . '/flashbrowse', 0755);
        $this->setEnv('PATH', 'FLASHBROWSE_BIN', 'XDG_CACHE_HOME');
        putenv('PATH=' . $directory);
        putenv('FLASHBROWSE_BIN');
        putenv('XDG_CACHE_HOME=' . $this->work . '/xdg');
        $this->fakeMode('args');

        try {
            $this->fakeClient(['binaryPath' => null])->run(['doctor']);
            self::fail('a JavaScript shim was spawned');
        } catch (BinaryException $failure) {
            self::assertStringContainsString('JavaScript shim', $failure->getMessage());
            self::assertStringContainsString('platform package', $failure->getMessage());
            self::assertStringContainsString('FLASHBROWSE_BIN', $failure->getMessage());
        }
        self::assertSame([], $this->recordedRuns(), 'the shim must never be spawned');
    }

    #[Test]
    public function a_verified_cache_entry_is_reused_without_downloading(): void
    {
        $this->server = new ReleaseServer($this->work . '/release');
        $pin = $this->installFixture(self::RELEASED, $this->server);
        $cache = $this->work . '/cache';
        $asset = Pin::fromJson($pin)->assets[0];
        $directory = $cache . '/' . Pin::fromJson($pin)->tag . '/' . $asset->os . '-' . $asset->arch;
        mkdir($directory, 0755, true);
        file_put_contents($directory . '/flashbrowse', self::RELEASED);
        chmod($directory . '/flashbrowse', 0755);
        $this->setEnv('XDG_CACHE_HOME', 'PATH', 'FLASHBROWSE_BIN');
        putenv('PATH=' . $this->pathWith());
        putenv('XDG_CACHE_HOME=' . $this->work . '/xdg');
        putenv('FLASHBROWSE_BIN');
        $client = $this->fakeClient([
            'binaryPath' => null,
            'cacheDir' => $cache,
            'pin' => Pin::fromJson($pin),
            'downloadBaseUrl' => 'http://127.0.0.1:' . ReleaseServer::freePort(),
        ]);

        self::assertSame("flashbrowse 9.9.9\n", $client->run(['--version']));
    }

    #[Test]
    public function a_corrupted_cache_entry_is_replaced_never_run(): void
    {
        $this->server = new ReleaseServer($this->work . '/release');
        $pin = $this->installFixture(self::RELEASED, $this->server);
        $parsed = Pin::fromJson($pin);
        $asset = $parsed->assets[0];
        $cache = $this->work . '/cache';
        $directory = $cache . '/' . $parsed->tag . '/' . $asset->os . '-' . $asset->arch;
        mkdir($directory, 0755, true);
        file_put_contents($directory . '/flashbrowse', "#!/usr/bin/env php\n<?php fwrite(STDOUT, \"corrupted copy\\n\");\n");
        chmod($directory . '/flashbrowse', 0755);
        $this->setEnv('XDG_CACHE_HOME', 'PATH', 'FLASHBROWSE_BIN');
        putenv('PATH=' . $this->pathWith());
        putenv('XDG_CACHE_HOME=' . $this->work . '/xdg');
        putenv('FLASHBROWSE_BIN');
        $client = $this->fakeClient([
            'binaryPath' => null,
            'cacheDir' => $cache,
            'pin' => $parsed,
            'downloadBaseUrl' => $this->server->baseUrl(),
        ]);

        self::assertSame("flashbrowse 9.9.9\n", $client->run(['--version']), 'the verified release must be what runs');
        self::assertSame(hash('sha256', self::RELEASED), hash_file('sha256', $directory . '/flashbrowse'));
    }

    #[Test]
    public function an_archive_with_the_wrong_digest_is_refused(): void
    {
        $this->server = new ReleaseServer($this->work . '/release');
        $pin = $this->installFixture(self::RELEASED, $this->server, overrides: ['sha256' => str_repeat('a', 64)]);
        $client = $this->unconfiguredClient($pin);

        try {
            $client->ensureBinary();
            self::fail('an archive with the wrong digest was installed');
        } catch (VerificationException $failure) {
            self::assertStringContainsString('hashes to', $failure->getMessage());
            self::assertStringContainsString(str_repeat('a', 64), $failure->getMessage());
        }
        self::assertSame([], self::installedExecutables($this->work . '/cache'), 'nothing may be left in the cache');
    }

    #[Test]
    public function an_archive_of_the_wrong_length_is_refused_before_extraction(): void
    {
        $this->server = new ReleaseServer($this->work . '/release');
        $pin = $this->installFixture(self::RELEASED, $this->server, overrides: ['size' => 999999999]);
        $client = $this->unconfiguredClient($pin);

        try {
            $client->ensureBinary();
            self::fail('a truncated archive was installed');
        } catch (VerificationException $failure) {
            self::assertStringContainsString('999999999', $failure->getMessage());
        }
        self::assertSame([], self::installedExecutables($this->work . '/cache'), 'nothing may be left in the cache');
    }

    #[Test]
    public function a_short_archive_is_refused(): void
    {
        $this->server = new ReleaseServer($this->work . '/release');
        $archive = ArchiveBuilder::tarGz(['flashbrowse' => self::RELEASED]);
        $this->server->put('flashbrowse-linux-x86_64.tar.gz', substr($archive, 0, (int) (strlen($archive) / 2)));
        $client = $this->unconfiguredClient(ArchiveBuilder::pin($archive, self::RELEASED));

        try {
            $client->ensureBinary();
            self::fail('a short archive was installed');
        } catch (VerificationException $failure) {
            self::assertStringContainsString('arrived with', $failure->getMessage());
        }
        self::assertSame([], self::installedExecutables($this->work . '/cache'));
    }

    #[Test]
    public function an_unsupported_platform_is_named(): void
    {
        Platform::override('plan9', 'riscv64');
        $this->isolatedPath();
        $client = $this->fakeClient(['binaryPath' => null]);

        try {
            $client->resolveBinary();
            self::fail('an unsupported platform was served');
        } catch (BinaryException $failure) {
            self::assertStringContainsString('plan9', $failure->getMessage());
            self::assertStringContainsString('riscv64', $failure->getMessage());
        }
    }

    #[Test]
    public function an_old_glibc_is_refused_with_both_versions(): void
    {
        if (Platform::os() !== 'linux') {
            self::markTestSkipped('the glibc floor is a Linux rule');
        }
        $detected = Platform::glibc();
        self::assertNotNull($detected, 'this host reports no glibc, so the case cannot run');
        $this->server = new ReleaseServer($this->work . '/release');
        $pin = $this->installFixture(self::RELEASED, $this->server, minGlibc: '99.0');
        $client = $this->unconfiguredClient($pin);

        try {
            $client->ensureBinary();
            self::fail('an archive this host cannot run was installed');
        } catch (BinaryException $failure) {
            self::assertStringContainsString('glibc 99.0', $failure->getMessage());
            self::assertStringContainsString($detected, $failure->getMessage());
        }
        self::assertSame([], self::installedExecutables($this->work . '/cache'));
    }

    #[Test]
    public function a_missing_archive_is_a_binary_failure(): void
    {
        $this->server = new ReleaseServer($this->work . '/release');
        $pin = ArchiveBuilder::pin(
            ArchiveBuilder::tarGz(['flashbrowse' => self::RELEASED]),
            self::RELEASED,
        );
        @unlink($this->work . '/release/flashbrowse-linux-x86_64.tar.gz');
        $client = $this->unconfiguredClient($pin);

        $this->expectException(BinaryException::class);
        $this->expectExceptionMessage('HTTP 404');
        $client->ensureBinary();
    }

    #[Test]
    public function an_unreachable_download_is_a_binary_failure(): void
    {
        $pin = ArchiveBuilder::pin(ArchiveBuilder::tarGz(['flashbrowse' => self::RELEASED]), self::RELEASED);
        $this->setEnv('PATH', 'FLASHBROWSE_BIN', 'XDG_CACHE_HOME');
        putenv('PATH=' . $this->pathWith());
        putenv('XDG_CACHE_HOME=' . $this->work . '/xdg');
        putenv('FLASHBROWSE_BIN');
        $client = $this->fakeClient([
            'binaryPath' => null,
            'cacheDir' => $this->work . '/cache',
            'pin' => Pin::fromJson($pin),
            'downloadBaseUrl' => 'http://127.0.0.1:' . ReleaseServer::freePort(),
        ]);

        $this->expectException(BinaryException::class);
        $client->ensureBinary();
    }

    #[Test]
    public function the_configured_cache_directory_wins_over_the_environment(): void
    {
        $this->setEnv('FLASHBROWSE_PHP_CACHE', 'XDG_CACHE_HOME');
        putenv('FLASHBROWSE_PHP_CACHE=' . $this->work . '/from-environment');
        putenv('XDG_CACHE_HOME=' . $this->work . '/xdg');
        $client = $this->fakeClient(['cacheDir' => $this->work . '/configured']);

        self::assertSame($this->work . '/configured', $client->cacheDir());
    }

    #[Test]
    public function the_environment_names_the_cache_directory_when_none_is_configured(): void
    {
        $this->setEnv('FLASHBROWSE_PHP_CACHE', 'XDG_CACHE_HOME');
        putenv('FLASHBROWSE_PHP_CACHE=' . $this->work . '/from-environment');
        putenv('XDG_CACHE_HOME=' . $this->work . '/xdg');

        self::assertSame($this->work . '/from-environment', $this->fakeClient(['cacheDir' => null])->cacheDir());
    }

    #[Test]
    public function the_xdg_cache_home_is_the_default_cache_root(): void
    {
        $this->setEnv('FLASHBROWSE_PHP_CACHE', 'XDG_CACHE_HOME');
        putenv('FLASHBROWSE_PHP_CACHE');
        putenv('XDG_CACHE_HOME=' . $this->work . '/xdg');

        self::assertSame($this->work . '/xdg/flashbrowse-php', $this->fakeClient(['cacheDir' => null])->cacheDir());
    }

    #[Test]
    public function the_windows_cache_root_is_local_app_data(): void
    {
        Platform::override('windows', 'x86_64');
        $this->setEnv('FLASHBROWSE_PHP_CACHE', 'XDG_CACHE_HOME', 'LOCALAPPDATA');
        putenv('FLASHBROWSE_PHP_CACHE');
        putenv('XDG_CACHE_HOME');
        putenv('LOCALAPPDATA=C:\\Users\\tester\\AppData\\Local');

        self::assertStringContainsString('flashbrowse-php', $this->fakeClient(['cacheDir' => null])->cacheDir());
        self::assertStringContainsString('AppData', $this->fakeClient(['cacheDir' => null])->cacheDir());
    }

    #[Test]
    public function a_windows_release_installs_its_exe_from_a_zip(): void
    {
        Platform::override('windows', 'x86_64');
        $this->server = new ReleaseServer($this->work . '/release');
        $archive = ArchiveBuilder::zip(['flashbrowse.exe' => self::RELEASED]);
        $this->server->put('flashbrowse-windows-x86_64.zip', $archive);
        $pin = ArchiveBuilder::pin($archive, self::RELEASED, format: 'zip', os: 'windows', arch: 'x86_64');
        $this->setEnv('PATH', 'FLASHBROWSE_BIN', 'XDG_CACHE_HOME');
        putenv('PATH=' . $this->pathWith());
        putenv('XDG_CACHE_HOME=' . $this->work . '/xdg');
        putenv('FLASHBROWSE_BIN');
        $client = $this->fakeClient([
            'binaryPath' => null,
            'cacheDir' => $this->work . '/cache',
            'pin' => Pin::fromJson($pin),
            'downloadBaseUrl' => $this->server->baseUrl(),
        ]);

        $installed = $client->ensureBinary();
        self::assertStringEndsWith('flashbrowse.exe', $installed);
        self::assertSame(hash('sha256', self::RELEASED), hash_file('sha256', $installed));
    }

    #[Test]
    public function an_empty_environment_path_is_not_a_configured_binary(): void
    {
        $this->isolatedPath();
        putenv('FLASHBROWSE_BIN=');
        $this->fakeMode('args');
        $client = $this->fakeClient([
            'binaryPath' => '',
            'downloadBaseUrl' => 'http://127.0.0.1:' . ReleaseServer::freePort(),
        ]);

        // An empty value is not a configured binary, so the chain moves on and
        // finds nothing: the failure names what it looked for.
        try {
            $client->run(['doctor']);
            self::fail('an empty binary path was treated as configured');
        } catch (BinaryException $failure) {
            self::assertStringContainsString('could not download', $failure->getMessage());
        }
    }

    #[Test]
    public function a_relative_configured_path_is_resolved_against_the_working_directory(): void
    {
        copy(self::fakeBinary(), $this->work . '/local-flashbrowse');
        chmod($this->work . '/local-flashbrowse', 0755);
        $client = $this->fakeClient([
            'binaryPath' => './local-flashbrowse',
            'cwd' => $this->work,
        ]);

        self::assertSame(realpath($this->work . '/local-flashbrowse'), $client->resolveBinary());
    }

    #[Test]
    public function a_bare_configured_name_is_left_to_path_lookup(): void
    {
        $client = $this->fakeClient(['binaryPath' => 'flashbrowse-php-test-nonexistent']);

        self::assertSame('flashbrowse-php-test-nonexistent', $client->resolveBinary());
    }

    #[Test]
    public function the_pin_the_package_ships_is_the_shared_pin(): void
    {
        $bundled = Pin::bundled();
        $shared = self::pinFile();
        self::assertSame($shared['tag'], $bundled->tag);
        self::assertSame($shared['commit'], $bundled->commit);
        self::assertCount(count($shared['assets']), $bundled->assets);
    }

    /**
     * Puts an archive on the release server and returns the pin describing it.
     */
    private function installFixture(
        string $binary,
        ReleaseServer $server,
        ?string $minGlibc = null,
        array $overrides = [],
    ): string {
        $archive = ArchiveBuilder::tarGz(['flashbrowse' => $binary]);
        $name = 'flashbrowse-linux-x86_64.tar.gz';
        $server->put($name, $archive);
        $pin = ArchiveBuilder::pin($archive, $binary, minGlibc: $minGlibc, overrides: $overrides);
        self::assertNotEmpty($archive);

        return $pin;
    }

    /**
     * A client with nothing configured: no binary path, no PATH entry, an empty
     * cache, and the given pin.
     */
    private function unconfiguredClient(string $pin): \Nhrbuilds\Flashbrowse\Flashbrowse
    {
        $this->setEnv('PATH', 'FLASHBROWSE_BIN', 'XDG_CACHE_HOME', 'FLASHBROWSE_DOWNLOAD_BASE_URL');
        putenv('PATH=' . $this->pathWith());
        putenv('XDG_CACHE_HOME=' . $this->work . '/xdg');
        putenv('FLASHBROWSE_BIN');
        putenv('FLASHBROWSE_DOWNLOAD_BASE_URL=' . ($this->server?->baseUrl() ?? 'http://127.0.0.1:1'));

        return $this->fakeClient([
            'binaryPath' => null,
            'cacheDir' => $this->work . '/cache',
            'pin' => Pin::fromJson($pin),
        ]);
    }

    /**
     * Every executable a cache directory holds.
     *
     * @return list<string>
     */
    private function installedExecutables(string $root): array
    {
        if (!is_dir($root)) {
            return [];
        }
        $found = [];
        $iterator = new \RecursiveIteratorIterator(new \RecursiveDirectoryIterator($root, \FilesystemIterator::SKIP_DOTS));
        foreach ($iterator as $file) {
            if ($file->isFile() && !str_contains($file->getFilename(), '.flashbrowse-')) {
                $found[] = $file->getPathname();
            }
        }

        return $found;
    }
}
