#!/usr/bin/env php
<?php

declare(strict_types=1);

/**
 * A minimal MCP stdio server, enough to exercise the client without a browser.
 *
 * It speaks the real framing: one JSON-RPC 2.0 message per line, a handshake
 * that negotiates a revision, cursor paged tools/list, and tools/call results.
 * Every misbehaviour the client must survive is a mode.
 *
 *   FAKE_MCP_TOOLS      a tool-surface.json whose tools this server serves
 *   FAKE_MCP_PAGE       "1" answers tools/list in two pages with a cursor
 *   FAKE_MCP_PROTOCOL   the revision to answer initialize with
 *   FAKE_MCP_REFUSE     comma separated revisions to refuse with an error
 *   FAKE_MCP_LOG        a file every notification is appended to
 *   FAKE_MCP_MODE       normal | invalid-json | unknown-id | duplicate-id |
 *                       no-id | notify | request | big | error | crash |
 *                       slow-initialize | exit-on-initialize |
 *                       invalid-initialize | stderr-flood | partial-line |
 *                       crash-on-tools | crlf | blank-lines
 *   FAKE_MCP_BYTES      the size of the big result (default 200000)
 *   FAKE_MCP_SECONDS    how long the slow modes take
 */

$input = fopen('php://stdin', 'r');
$log = getenv('FAKE_MCP_LOG');
$log = is_string($log) && $log !== '' ? $log : null;
$mode = getenv('FAKE_MCP_MODE');
$mode = is_string($mode) && $mode !== '' ? $mode : 'normal';
$page = getenv('FAKE_MCP_PAGE') === '1';
$refused = array_values(array_filter(explode(',', (string) (getenv('FAKE_MCP_REFUSE') ?: ''))));

/** @var list<array<string, mixed>> */
$tools = [];
$surfacePath = getenv('FAKE_MCP_TOOLS');
if (is_string($surfacePath) && $surfacePath !== '' && is_file($surfacePath)) {
    $surface = json_decode((string) file_get_contents($surfacePath), true);
    if (is_array($surface['tools'] ?? null)) {
        $tools = $surface['tools'];
    }
}

/**
 * @param array<string, mixed> $payload
 */
$emit = static function (array $payload) use ($mode): void {
    $terminator = $mode === 'crlf' ? "\r\n" : "\n";
    $prefix = $mode === 'blank-lines' ? "\n" : '';
    fwrite(STDOUT, $prefix . json_encode($payload, JSON_UNESCAPED_SLASHES) . $terminator);
    fflush(STDOUT);
};

$result = static function (mixed $id, array $payload) use ($emit): void {
    $emit(['jsonrpc' => '2.0', 'id' => $id, 'result' => $payload]);
};

$failure = static function (mixed $id, int $code, string $message, mixed $data = null) use ($emit): void {
    $error = ['code' => $code, 'message' => $message];
    if ($data !== null) {
        $error['data'] = $data;
    }
    $emit(['jsonrpc' => '2.0', 'id' => $id, 'error' => $error]);
};

$text = static function (mixed $id, string $body, bool $isError = false) use ($result): void {
    $result($id, ['content' => [['type' => 'text', 'text' => $body]], 'isError' => $isError]);
};

$note = static function (string $kind, mixed $payload) use ($log): void {
    if ($log === null) {
        return;
    }
    file_put_contents($log, json_encode([$kind => $payload]) . "\n", FILE_APPEND);
};

if ($log !== null) {
    $note('startup', array_slice($argv, 1));
}

$initialised = false;

/**
 * Handles one message and returns; the loop owns the lifetime.
 *
 * @param array<string, mixed> $message
 */
$handle = static function (array $message) use (
    &$initialised,
    $mode,
    $page,
    $refused,
    $tools,
    $emit,
    $result,
    $failure,
    $text,
    $note,
): void {
    $method = (string) ($message['method'] ?? '');
    $id = $message['id'] ?? null;
    $params = is_array($message['params'] ?? null) ? $message['params'] : [];

    switch ($method) {
        case 'initialize':
            if ($mode === 'exit-on-initialize') {
                fwrite(STDERR, "the server died during the handshake\n");
                exit(1);
            }
            if ($mode === 'slow-initialize') {
                sleep((int) (getenv('FAKE_MCP_SECONDS') ?: 5));
            }
            $offered = (string) ($params['protocolVersion'] ?? '');
            if ($refused !== [] && in_array($offered, $refused, true)) {
                $failure($id, -32602, sprintf('refused protocol revision %s', $offered), ['offered' => $offered]);

                return;
            }
            if ($mode === 'invalid-initialize') {
                $result($id, ['capabilities' => [], 'serverInfo' => ['name' => 'fake']]);

                return;
            }
            $version = (string) (getenv('FAKE_MCP_PROTOCOL') ?: '2025-06-18');
            $result($id, [
                'protocolVersion' => $version,
                'capabilities' => ['tools' => ['listChanged' => false]],
                'serverInfo' => ['name' => 'fake-flashbrowse', 'version' => '9.9.9'],
                'instructions' => 'offered ' . $offered,
            ]);
            $initialised = true;

            return;

        case 'notifications/initialized':
            $note('method', ['method' => $method, 'params' => $params]);

            return;

        case 'tools/list':
            if (!$initialised) {
                $failure($id, -32002, 'Server not initialized');

                return;
            }
            if ($mode === 'stderr-flood') {
                fwrite(STDERR, str_repeat("log line\n", 40000));
                fflush(STDERR);
            }
            if ($mode === 'partial-line') {
                fwrite(STDOUT, '{"jsonrpc":"2.0","id":' . json_encode($id));
                fflush(STDOUT);
                exit(0);
            }
            if ($mode === 'crash-on-tools') {
                fwrite(STDERR, "the server died before answering\n");
                exit(1);
            }
            if ($mode === 'invalid-json') {
                fwrite(STDOUT, "{this is not json}\n");
                fflush(STDOUT);

                return;
            }
            if ($mode === 'no-id') {
                $emit(['jsonrpc' => '2.0', 'result' => ['tools' => []]]);
            }
            if ($mode === 'unknown-id') {
                $emit(['jsonrpc' => '2.0', 'id' => 'not-a-request', 'result' => ['tools' => []]]);
            }
            if ($mode === 'notify') {
                $emit(['jsonrpc' => '2.0', 'method' => 'notifications/message', 'params' => ['level' => 'info', 'data' => 'busy']]);
            }
            if ($mode === 'request') {
                $emit(['jsonrpc' => '2.0', 'id' => 9001, 'method' => 'ping', 'params' => []]);
            }
            if ($mode === 'loop-cursor') {
                $result($id, ['tools' => [], 'nextCursor' => 'always-the-same']);

                return;
            }
            if ($page && !isset($params['cursor'])) {
                $result($id, ['tools' => array_slice($tools, 0, 2), 'nextCursor' => 'page-2']);

                return;
            }
            $result($id, ['tools' => $page ? array_slice($tools, 2) : $tools]);
            if ($mode === 'duplicate-id') {
                $result($id, ['tools' => []]);
            }

            return;

        case 'tools/call':
            if (!$initialised) {
                $failure($id, -32002, 'Server not initialized');

                return;
            }
            $name = (string) ($params['name'] ?? '');
            $arguments = is_array($params['arguments'] ?? null) ? $params['arguments'] : [];
            switch ($name) {
                case 'slow':
                    sleep((int) ($arguments['seconds'] ?? 5));
                    $text($id, 'done');

                    return;

                case 'fail':
                    $failure($id, -32602, "invalid params for tool 'fail'", ['tool' => 'fail', 'reason' => 'deliberate']);

                    return;

                case 'isfailure':
                    $text($id, 'the page did not load', true);

                    return;

                case 'big':
                    $text($id, str_repeat('x', (int) ($arguments['bytes'] ?? (getenv('FAKE_MCP_BYTES') ?: 200000))));

                    return;

                case 'crash':
                    exit(1);
            }
            if ($mode === 'error') {
                $failure($id, -32603, 'the tool blew up', ['tool' => $name]);

                return;
            }
            $text($id, json_encode(['name' => $name, 'arguments' => $arguments], JSON_UNESCAPED_SLASHES));

            return;

        case 'shutdown':
            if ($id !== null) {
                $result($id, []);
            }
            exit(0);
    }

    if ($id === null) {
        $note('method', ['method' => $method, 'params' => $params]);

        return;
    }
    $failure($id, -32601, 'no method ' . $method);
};

while (($line = fgets($input)) !== false) {
    $line = rtrim($line, "\r\n");
    if (trim($line) === '') {
        continue;
    }
    $message = json_decode($line, true);
    if (!is_array($message)) {
        $failure(null, -32700, 'parse error', ['raw' => $line]);
        continue;
    }
    $handle($message);
}

exit(0);
