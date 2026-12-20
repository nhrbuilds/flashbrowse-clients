<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Tests;

use Nhrbuilds\Flashbrowse\Exception\BinaryException;
use Nhrbuilds\Flashbrowse\Exception\VerificationException;
use Nhrbuilds\Flashbrowse\Internal\Downloader;
use PHPUnit\Framework\Attributes\Test;

/**
 * The two download backends.
 *
 * ext-curl is used when it is loaded, so the stream fallback is exercised
 * directly here: a host without curl is a real host, and the fallback is the
 * only thing between it and an installable package.
 */
final class DownloaderTest extends TestCase
{
    private ?ReleaseServer $server = null;

    protected function tearDown(): void
    {
        $this->server?->stop();
        $this->server = null;
        parent::tearDown();
    }

    #[Test]
    public function a_backend_is_named(): void
    {
        self::assertContains(Downloader::backend(), ['curl', 'streams']);
    }

    #[Test]
    public function the_stream_backend_fetches_a_body(): void
    {
        $this->server = new ReleaseServer($this->work . '/release');
        $this->server->put('archive.tar.gz', str_repeat('payload', 1000));
        $received = '';

        $this->fetchWithStreams($this->server->baseUrl() . '/archive.tar.gz', static function (string $chunk) use (&$received): void {
            $received .= $chunk;
        });

        self::assertSame(str_repeat('payload', 1000), $received);
    }

    #[Test]
    public function the_stream_backend_reports_a_missing_archive(): void
    {
        $this->server = new ReleaseServer($this->work . '/release');

        try {
            $this->fetchWithStreams($this->server->baseUrl() . '/nothing.tar.gz', static function (string $chunk): void {
            });
            self::fail('a 404 was accepted as an archive');
        } catch (BinaryException $failure) {
            self::assertStringContainsString('HTTP 404', $failure->getMessage());
        }
    }

    #[Test]
    public function the_stream_backend_reports_an_unreachable_host(): void
    {
        $this->expectException(BinaryException::class);
        $this->expectExceptionMessage('could not download');
        $this->fetchWithStreams('http://127.0.0.1:' . ReleaseServer::freePort() . '/a.tar.gz', static function (string $chunk): void {
        });
    }

    #[Test]
    public function the_stream_backend_delivers_a_large_body_in_chunks(): void
    {
        $this->server = new ReleaseServer($this->work . '/release');
        $this->server->put('big.bin', str_repeat('x', 700000));
        $chunks = 0;
        $bytes = 0;

        $this->fetchWithStreams($this->server->baseUrl() . '/big.bin', static function (string $chunk) use (&$chunks, &$bytes): void {
            $chunks++;
            $bytes += strlen($chunk);
        });

        self::assertSame(700000, $bytes);
        self::assertGreaterThan(1, $chunks, 'a download must stream, not buffer the whole body first');
    }

    #[Test]
    public function a_failure_from_the_sink_keeps_its_own_type(): void
    {
        $this->server = new ReleaseServer($this->work . '/release');
        $this->server->put('archive.tar.gz', str_repeat('payload', 1000));

        try {
            (new Downloader(5.0))->fetch($this->server->baseUrl() . '/archive.tar.gz', static function (string $chunk): void {
                throw new VerificationException('the stream does not match the pin');
            });
            self::fail('a sink failure was swallowed');
        } catch (VerificationException $failure) {
            self::assertSame('the stream does not match the pin', $failure->getMessage());
        }
    }

    #[Test]
    public function the_real_backend_reports_a_missing_archive(): void
    {
        $this->server = new ReleaseServer($this->work . '/release');

        $this->expectException(BinaryException::class);
        $this->expectExceptionMessage('HTTP 404');
        (new Downloader(5.0))->fetch($this->server->baseUrl() . '/nothing.tar.gz', static function (string $chunk): void {
        });
    }

    #[Test]
    public function the_real_backend_streams_a_body(): void
    {
        $this->server = new ReleaseServer($this->work . '/release');
        $this->server->put('archive.tar.gz', str_repeat('payload', 1000));
        $bytes = 0;

        (new Downloader(5.0))->fetch($this->server->baseUrl() . '/archive.tar.gz', static function (string $chunk) use (&$bytes): void {
            $bytes += strlen($chunk);
        });

        self::assertSame(7000, $bytes);
    }

    /**
     * Calls the stream backend directly, which is the backend a host without
     * ext-curl would use.
     */
    private function fetchWithStreams(string $url, callable $sink): void
    {
        $downloader = new Downloader(5.0);
        $method = new \ReflectionMethod(Downloader::class, 'fetchWithStreams');
        $method->invoke($downloader, $url, $sink);
    }
}
