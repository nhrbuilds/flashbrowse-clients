#!/usr/bin/env php
<?php

declare(strict_types=1);

/**
 * A stand-in for the flashbrowse executable, driven by FAKE_MODE.
 *
 * Tests run this instead of the native binary so they can assert on argv, exit
 * codes, stderr, output volume, and timing without a browser. Every mode is a
 * behaviour the client has to survive; none of them is a stub.
 *
 *   FAKE_RECORD   a file every run appends its argv, cwd, pid and env to
 *   FAKE_MODE     args | raw | version | version-mismatch | exit | flood |
 *                 stderr-flood | hang | sleep | ignore-term | signal | marker |
 *                 env | grandchild | session | delete-session
 *   FAKE_EXIT     the exit code of the exit mode (default 3)
 *   FAKE_STDERR   the standard error of the exit mode
 *   FAKE_BYTES    how much the flood modes write (default 2000000)
 *   FAKE_SECONDS  how long the hang and sleep modes last (default 60)
 *   FAKE_MARKER   the file the marker mode appends to
 *   FAKE_CHUNK    the chunk size of the flood modes (default 65536)
 */

$argvWithoutProgram = array_slice($argv, 1);
$record = getenv('FAKE_RECORD');
if (is_string($record) && $record !== '') {
    file_put_contents(
        $record,
        json_encode([
            'argv' => $argvWithoutProgram,
            'cwd' => getcwd(),
            'pid' => getmypid(),
            'stdin_is_tty' => false,
            'env' => [
                'FLASHBROWSE_FAKE_MARKER' => getenv('FAKE_MARKER') ?: null,
                'FAKE_EXTRA' => getenv('FAKE_EXTRA') ?: null,
            ],
        ], JSON_UNESCAPED_SLASHES) . "\n",
        FILE_APPEND,
    );
}

$plan = getenv('FAKE_PLAN');
if (is_string($plan) && $plan !== '' && is_file($plan)) {
    // A plan file lets one client run several behaviours in a row without its
    // environment changing between them.
    $decoded = json_decode((string) file_get_contents($plan), true);
    if (is_array($decoded)) {
        foreach ($decoded as $name => $value) {
            putenv('FAKE_' . strtoupper((string) $name) . '=' . (string) $value);
        }
    }
}
$mode = getenv('FAKE_MODE');
$mode = is_string($mode) && $mode !== '' ? $mode : 'args';

/** Writes a session record the way the native `open --session-id` does. */
$writeSession = static function (): void {
    $sessionId = null;
    global $argvWithoutProgram;
    foreach ($argvWithoutProgram as $index => $argument) {
        if ($argument === '--session-id') {
            $sessionId = $argvWithoutProgram[$index + 1] ?? null;
            break;
        }
        if (str_starts_with($argument, '--session-id=')) {
            $sessionId = substr($argument, strlen('--session-id='));
            break;
        }
    }
    if ($sessionId === null) {
        return;
    }
    $cache = getenv('XDG_CACHE_HOME');
    $root = $cache !== false && $cache !== ''
        ? $cache . '/flashbrowse'
        : (getenv('HOME') ?: '.') . '/.cache/flashbrowse';
    $directory = $root . '/sessions';
    if (!is_dir($directory)) {
        mkdir($directory, 0700, true);
    }
    file_put_contents($directory . '/' . $sessionId . '.json', json_encode([
        'schema' => 4,
        'engine' => 'chrome',
        'browser_ws_url' => 'ws://browser.example.com:9222/devtools/browser/fake',
        'target_id' => 'fake-target',
        'pid' => 0,
        'user_data_dir' => '/tmp/fake-profile',
        'created_at' => time(),
    ], JSON_UNESCAPED_SLASHES));
};

/** Removes the session record the way the native `close` does. */
$deleteSession = static function (): void {
    $sessionId = null;
    global $argvWithoutProgram;
    foreach ($argvWithoutProgram as $index => $argument) {
        if ($argument === '--session-id') {
            $sessionId = $argvWithoutProgram[$index + 1] ?? null;
            break;
        }
        if (str_starts_with($argument, '--session-id=')) {
            $sessionId = substr($argument, strlen('--session-id='));
            break;
        }
    }
    if ($sessionId === null) {
        return;
    }
    $cache = getenv('XDG_CACHE_HOME');
    $root = $cache !== false && $cache !== ''
        ? $cache . '/flashbrowse'
        : (getenv('HOME') ?: '.') . '/.cache/flashbrowse';
    @unlink($root . '/sessions/' . $sessionId . '.json');
};

switch ($mode) {
    case 'args':
        fwrite(STDOUT, json_encode($argvWithoutProgram, JSON_UNESCAPED_SLASHES));
        $argsExit = getenv('FAKE_EXIT');
        exit($argsExit === false || $argsExit === '' ? 0 : (int) $argsExit);

    case 'raw':
        fwrite(STDOUT, "flashbrowse 1.13.0 \n\n");
        exit(0);

    case 'version':
        fwrite(STDOUT, "flashbrowse 1.13.0\n");
        exit(0);

    case 'version-mismatch':
        fwrite(STDOUT, "flashbrowse 9.9.9\n");
        exit(0);

    case 'exit':
        $code = (int) (getenv('FAKE_EXIT') ?: 3);
        $stderr = getenv('FAKE_STDERR');
        if (is_string($stderr) && $stderr !== '') {
            fwrite(STDERR, $stderr);
        }
        exit($code);

    case 'flood':
        $total = (int) (getenv('FAKE_BYTES') ?: 2000000);
        $chunk = (int) (getenv('FAKE_CHUNK') ?: 65536);
        $written = 0;
        while ($written < $total) {
            $piece = str_repeat('x', min($chunk, $total - $written));
            fwrite(STDOUT, $piece);
            fflush(STDOUT);
            $written += strlen($piece);
        }
        exit(0);

    case 'stderr-flood':
        $total = (int) (getenv('FAKE_BYTES') ?: 2000000);
        $chunk = (int) (getenv('FAKE_CHUNK') ?: 65536);
        $written = 0;
        while ($written < $total) {
            $piece = str_repeat('e', min($chunk, $total - $written));
            fwrite(STDERR, $piece);
            fflush(STDERR);
            $written += strlen($piece);
        }
        fwrite(STDOUT, "done\n");
        $code = getenv('FAKE_EXIT');
        exit($code === false || $code === '' ? 0 : (int) $code);

    case 'hang':
        fwrite(STDOUT, "started\n");
        fflush(STDOUT);
        sleep((int) (getenv('FAKE_SECONDS') ?: 60));
        exit(0);

    case 'sleep':
        sleep((int) (getenv('FAKE_SECONDS') ?: 5));
        fwrite(STDOUT, "done\n");
        exit(0);

    case 'ignore-term':
        // The signal numbers are written out because pcntl, which defines the
        // SIG* constants, is optional and this fixture must run without it.
        if (function_exists('pcntl_signal')) {
            pcntl_signal(15, SIG_IGN);
            pcntl_signal(2, SIG_IGN);
        }
        fwrite(STDOUT, "started\n");
        fflush(STDOUT);
        $until = microtime(true) + (float) (getenv('FAKE_SECONDS') ?: 60);
        while (microtime(true) < $until) {
            usleep(100000);
        }
        exit(0);

    case 'signal':
        if (function_exists('posix_kill')) {
            posix_kill(getmypid(), 15);
        }
        sleep(2);
        exit(1);

    case 'marker':
        $marker = getenv('FAKE_MARKER');
        if (is_string($marker) && $marker !== '') {
            file_put_contents($marker, "ran\n", FILE_APPEND);
        }
        exit(0);

    case 'env':
        fwrite(STDOUT, json_encode([
            'cwd' => getcwd(),
            'env' => getenv(),
        ], JSON_UNESCAPED_SLASHES));
        exit(0);

    case 'grandchild':
        // A long lived process below this one, which the client has to end
        // along with its own child.
        $command = [PHP_BINARY, '-r', 'sleep(300);'];
        $descriptors = [0 => ['pipe', 'r'], 1 => ['pipe', 'w'], 2 => ['pipe', 'w']];
        $pipes = [];
        $grandchild = proc_open($command, $descriptors, $pipes);
        if (is_resource($grandchild)) {
            $status = proc_get_status($grandchild);
            $grandchildPid = $status['pid'];
            $marker = getenv('FAKE_MARKER');
            if (is_string($marker) && $marker !== '') {
                file_put_contents($marker, $grandchildPid . "\n", FILE_APPEND);
            }
            fwrite(STDOUT, "started\n");
            fflush(STDOUT);
            if (function_exists('pcntl_signal')) {
                pcntl_signal(15, SIG_IGN);
            }
            $until = microtime(true) + (float) (getenv('FAKE_SECONDS') ?: 60);
            while (microtime(true) < $until) {
                usleep(100000);
            }
            exit(0);
        }
        fwrite(STDERR, "could not start a grandchild\n");
        exit(1);

    case 'session':
        $writeSession();
        fwrite(STDOUT, "opened\n");
        exit(0);

    case 'delete-session':
        $deleteSession();
        fwrite(STDOUT, "closed\n");
        exit(0);

    case 'fail-then-close':
        if (($argvWithoutProgram[0] ?? '') === 'close') {
            $deleteSession();
            fwrite(STDOUT, "closed\n");
            exit(0);
        }
        $writeSession();
        fwrite(STDERR, "the page could not be opened\n");
        exit(2);

    default:
        fwrite(STDERR, 'unknown FAKE_MODE ' . $mode . "\n");
        exit(64);
}
