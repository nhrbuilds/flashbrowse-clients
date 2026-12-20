<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Internal;

use Nhrbuilds\Flashbrowse\Exception\BinaryException;

/**
 * Fetches one archive over HTTP, streaming it to a sink.
 *
 * ext-curl is used when it is loaded, because it is the only way to bound a
 * request on a host where `allow_url_fopen` is off and it reports the response
 * code without a global. The http stream wrapper is the fallback, so a plain PHP
 * install with no optional extensions can still install the pinned release.
 */
final class Downloader
{
    public const USER_AGENT = 'flashbrowse-php';

    private const CHUNK = 262144;

    /** The failure a sink raised, which must survive curl's own error path. */
    private ?\Throwable $thrown = null;

    public function __construct(private readonly float $timeoutSeconds = 120.0)
    {
    }

    /**
     * Streams the URL into the sink, which receives the body in chunks.
     *
     * @param callable(string):void $sink
     * @throws BinaryException When the request cannot be made or does not answer 200.
     */
    public function fetch(string $url, callable $sink): void
    {
        if (function_exists('curl_init')) {
            $this->fetchWithCurl($url, $sink);

            return;
        }
        $this->fetchWithStreams($url, $sink);
    }

    /**
     * Which backend this host would use, for the diagnostics the README
     * documents.
     */
    public static function backend(): string
    {
        return function_exists('curl_init') ? 'curl' : 'streams';
    }

    /**
     * @param callable(string):void $sink
     */
    private function fetchWithCurl(string $url, callable $sink): void
    {
        $handle = curl_init($url);
        if ($handle === false) {
            throw new BinaryException(sprintf('could not open a request for %s', $url));
        }
        $status = 0;
        $this->thrown = null;
        curl_setopt_array($handle, [
            CURLOPT_FOLLOWLOCATION => true,
            CURLOPT_MAXREDIRS => 3,
            CURLOPT_TIMEOUT => (int) ceil($this->timeoutSeconds),
            CURLOPT_CONNECTTIMEOUT => (int) ceil(min(20.0, $this->timeoutSeconds)),
            CURLOPT_USERAGENT => self::USER_AGENT,
            CURLOPT_HTTPHEADER => ['accept: application/octet-stream'],
            // The status is read from the response line before any body byte
            // is handed to the sink, so a 404 is reported as a 404 rather than
            // as whatever its error page does to the length check.
            CURLOPT_HEADERFUNCTION => static function ($curl, string $line) use (&$status): int {
                if (preg_match('#^HTTP/\d(?:\.\d)?\s+(\d{3})#', $line, $matches) === 1) {
                    $status = (int) $matches[1];
                }

                return strlen($line);
            },
            CURLOPT_WRITEFUNCTION => function ($curl, string $chunk) use ($sink, &$status, $url): int {
                if ($status !== 200) {
                    $this->thrown = new BinaryException(sprintf('could not download %s: HTTP %d', $url, $status));

                    return 0;
                }
                try {
                    $sink($chunk);
                } catch (\Throwable $failure) {
                    // curl would swallow this into a write error, so the sink's
                    // own failure is carried out instead.
                    $this->thrown = $failure;

                    return 0;
                }

                return strlen($chunk);
            },
        ]);
        $ok = curl_exec($handle);
        $error = curl_error($handle);
        curl_close($handle);
        if ($this->thrown !== null) {
            throw $this->thrown;
        }
        if ($ok === false) {
            throw new BinaryException(sprintf('could not download %s: %s', $url, $error === '' ? 'the request failed' : $error));
        }
    }

    /**
     * @param callable(string):void $sink
     */
    private function fetchWithStreams(string $url, callable $sink): void
    {
        $context = stream_context_create([
            'http' => [
                'method' => 'GET',
                'timeout' => $this->timeoutSeconds,
                'follow_location' => 1,
                'max_redirects' => 3,
                'ignore_errors' => true,
                'header' => "user-agent: " . self::USER_AGENT . "\r\naccept: application/octet-stream\r\n",
            ],
        ]);
        $handle = @fopen($url, 'rb', false, $context);
        if ($handle === false) {
            $reason = error_get_last()['message'] ?? 'the request failed';

            throw new BinaryException(sprintf('could not download %s: %s', $url, $reason));
        }
        $headers = $http_response_header ?? [];
        $status = 0;
        foreach ($headers as $line) {
            if (preg_match('#^HTTP/\d(?:\.\d)?\s+(\d{3})#', $line, $matches) === 1) {
                $status = (int) $matches[1];
            }
        }
        if ($status !== 200) {
            fclose($handle);

            throw new BinaryException(sprintf('could not download %s: HTTP %d', $url, $status));
        }
        while (!feof($handle)) {
            $chunk = fread($handle, self::CHUNK);
            if ($chunk === false) {
                fclose($handle);

                throw new BinaryException(sprintf('could not download %s: the connection ended', $url));
            }
            if ($chunk !== '') {
                $sink($chunk);
            }
        }
        fclose($handle);
    }
}
