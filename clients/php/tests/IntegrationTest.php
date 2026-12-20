<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Tests;

use Nhrbuilds\Flashbrowse\Flashbrowse;
use Nhrbuilds\Flashbrowse\Options\ClientOptions;
use Nhrbuilds\Flashbrowse\Options\DoctorOptions;
use Nhrbuilds\Flashbrowse\Options\McpClientOptions;
use Nhrbuilds\Flashbrowse\Pin;
use PHPUnit\Framework\Attributes\Test;

/**
 * The published release, driven for real.
 *
 * These cases need the native binary: FLASHBROWSE_TEST_BINARY, or one on PATH.
 * With FLASHBROWSE_REQUIRE_TEST_DEPS=1 a missing binary is a failure instead of
 * a skip, which is what CI sets. The download and the one page load are opt in,
 * because they need the network and a browser.
 */
final class IntegrationTest extends TestCase
{
    private string $binary = '';

    protected function setUp(): void
    {
        parent::setUp();
        $this->binary = self::requireBinary();
    }

    #[Test]
    public function the_binary_reports_the_pinned_version(): void
    {
        $client = $this->client();

        self::assertSame('flashbrowse ' . $client->nativeVersion() . "\n", $client->run(['--version']));
    }

    /**
     * The report of the checks this environment allows.
     *
     * A container with no browser reports fewer checks than a desktop, so the
     * cases below assert the ones no environment can lack, and the browser ones
     * only where a browser exists.
     */
    #[Test]
    public function doctor_answers_a_json_report(): void
    {
        $client = $this->client();
        try {
            $output = $client->doctor(new DoctorOptions(json: true));
        } catch (\Nhrbuilds\Flashbrowse\Exception\FlashbrowseException $failure) {
            // doctor exits non-zero when a check fails, and its JSON is still
            // the answer: the report is read from the failure's own output.
            $output = $failure->output;
        }
        $decoded = json_decode($output, true);

        self::assertIsArray($decoded, 'doctor --json did not answer a JSON object');
        self::assertArrayHasKey('checks', $decoded);
        $names = array_column($decoded['checks'], 'check');
        foreach (['cache-dir', 'temp-space', 'memory', 'tls-backend', 'sessions', 'orphan-browsers'] as $expected) {
            self::assertContains($expected, $names, 'doctor stopped reporting ' . $expected);
        }
        foreach ($decoded['checks'] as $check) {
            self::assertArrayHasKey('check', $check);
            self::assertArrayHasKey('level', $check);
            self::assertArrayHasKey('ok', $check);
        }
        if ($this->browserIsInstalled()) {
            self::assertContains('chromium', $names, 'doctor stopped reporting the browser it found');
        }
    }

    #[Test]
    public function the_mcp_handshake_negotiates_the_pinned_revision(): void
    {
        $mcp = $this->client()->startMcpClient(null, new McpClientOptions(requestTimeoutSeconds: 60.0));
        try {
            self::assertSame('2025-06-18', $mcp->protocolVersion());
            self::assertSame('flashbrowse', $mcp->serverInfo()['name']);
            self::assertSame($this->client()->nativeVersion(), $mcp->serverInfo()['version']);
            self::assertGreaterThan(0, (int) $mcp->pid());
        } finally {
            $mcp->close();
        }
    }

    #[Test]
    public function the_mcp_server_exposes_the_whole_documented_surface(): void
    {
        $mcp = $this->client()->startMcpClient(null, new McpClientOptions(requestTimeoutSeconds: 60.0));
        try {
            $tools = $mcp->listTools();
            $spec = self::spec('tool-surface.json');

            self::assertCount(25, $tools);
            self::assertSame(array_column($spec['tools'], 'name'), array_map(static fn ($tool) => $tool->name, $tools));
            foreach ($tools as $tool) {
                self::assertNotSame('', $tool->description, $tool->name . ' lost its description');
            }
        } finally {
            $mcp->close();
        }
    }

    #[Test]
    public function one_page_can_be_opened_over_mcp(): void
    {
        if (getenv('FLASHBROWSE_INTEGRATION_PAGE') !== '1') {
            self::markTestSkipped('set FLASHBROWSE_INTEGRATION_PAGE=1 to load one real page');
        }
        $mcp = $this->client()->startMcpClient(null, new McpClientOptions(requestTimeoutSeconds: 120.0));
        try {
            $result = $mcp->callTool('browser_open', ['url' => 'https://example.com/']);

            self::assertArrayHasKey('content', $result);
            self::assertStringContainsString('Example Domain', $result['content'][0]['text']);
        } finally {
            $mcp->close();
        }
    }

    #[Test]
    public function the_pinned_release_installs_and_verifies(): void
    {
        if (getenv('FLASHBROWSE_INTEGRATION_DOWNLOAD') !== '1') {
            self::markTestSkipped('set FLASHBROWSE_INTEGRATION_DOWNLOAD=1 to install the published release');
        }
        $cache = $this->work . '/cache';
        $this->setEnv('PATH', 'FLASHBROWSE_BIN', 'XDG_CACHE_HOME', 'FLASHBROWSE_PHP_CACHE');
        putenv('PATH=' . $this->pathWith());
        putenv('XDG_CACHE_HOME=' . $this->work . '/xdg');
        putenv('FLASHBROWSE_BIN');
        putenv('FLASHBROWSE_PHP_CACHE');
        $client = new Flashbrowse(new ClientOptions(cacheDir: $cache, cwd: $this->work));

        $installed = $client->ensureBinary();
        $asset = Pin::bundled()->assetFor('linux', 'x86_64');
        self::assertNotNull($asset);
        self::assertSame($asset->binarySha256, hash_file('sha256', $installed), 'the installed binary does not match the pin');
        self::assertSame('flashbrowse ' . $client->nativeVersion() . "\n", $client->run(['--version']));

        $started = microtime(true);
        self::assertSame($installed, $client->resolveBinary());
        self::assertLessThan(1.0, microtime(true) - $started, 'a cached binary must not be downloaded again');
    }

    private function browserIsInstalled(): bool
    {
        foreach (['google-chrome-stable', 'google-chrome', 'chromium', 'chromium-browser'] as $name) {
            foreach (explode(PATH_SEPARATOR, (string) getenv('PATH')) as $directory) {
                if ($directory !== '' && is_file($directory . DIRECTORY_SEPARATOR . $name)) {
                    return true;
                }
            }
        }

        return false;
    }

    private function client(): Flashbrowse
    {
        return new Flashbrowse(new ClientOptions(binaryPath: $this->binary, cwd: $this->work));
    }
}
