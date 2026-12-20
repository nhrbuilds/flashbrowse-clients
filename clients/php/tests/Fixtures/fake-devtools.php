<?php

declare(strict_types=1);

/**
 * A stand-in for Chrome's loopback DevTools HTTP endpoint, used by the session
 * cases to prove that closing an attached session closes its tab.
 *
 *   FAKE_DEVTOOLS_LOG     a file every request path is appended to
 *   FAKE_DEVTOOLS_STATUS  the status code to answer with (default 200)
 *   FAKE_DEVTOOLS_BODY    the body to answer with
 */

$log = getenv('FAKE_DEVTOOLS_LOG');
if (is_string($log) && $log !== '') {
    file_put_contents($log, ($_SERVER['REQUEST_URI'] ?? '') . "\n", FILE_APPEND);
}
$status = (int) (getenv('FAKE_DEVTOOLS_STATUS') ?: 200);
$body = getenv('FAKE_DEVTOOLS_BODY');
http_response_code($status);
header('content-type: text/plain');
echo $body === false || $body === '' ? 'Target is closing' : $body;
