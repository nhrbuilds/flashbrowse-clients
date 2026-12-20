<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Internal;

use Nhrbuilds\Flashbrowse\Options\GlobalOptions;

/**
 * The argv of each command, in the order the native CLI documents.
 *
 * Every builder starts with the command word and never with a global flag:
 * `Flashbrowse` puts the global flags in front, because the native parser
 * expects them before the command word.
 */
final class Commands
{
    /**
     * @return list<string>
     */
    public static function global(GlobalOptions $options): array
    {
        $args = [];
        $args = Args::choice($args, '--engine', $options->engine, Choices::engine());
        $args = Args::value($args, '--chrome-path', $options->chromePath);
        $args = Args::value($args, '--firefox-path', $options->firefoxPath);
        $args = Args::choice($args, '--chrome-variant', $options->chromeVariant, Choices::chromeVariant());
        $args = Args::choice($args, '--resource-policy', $options->resourcePolicy, Choices::resourcePolicy());
        $args = Args::value($args, '--wss-ca-file', $options->wssCaFile);
        $args = Args::flag($args, '--wss-insecure', $options->wssInsecure);
        $args = Args::flag($args, '--text-only', $options->textOnly);
        $args = Args::flag($args, '--full-render', $options->fullRender);
        $args = Args::choice($args, '--stealth-profile', $options->stealthProfile, Choices::stealthProfile());
        $args = Args::explicitBoolean($args, '--no-sandbox', $options->noSandbox);
        $args = Args::explicitBoolean($args, '--allow-file', $options->allowFile);
        $args = Args::choice($args, '--tree-format', $options->treeFormat, Choices::treeFormat());
        $args = Args::flag($args, '--verbose', $options->verbose);
        $args = Args::choice($args, '--log-format', $options->logFormat, Choices::logFormat());

        return $args;
    }

    /**
     * @param \Nhrbuilds\Flashbrowse\Options\OpenOptions $options
     * @return list<string>
     */
    public static function open(string $url, object $options): array
    {
        $args = ['open', $url];
        $args = Args::value($args, '--session-id', $options->sessionId);
        $args = Args::value($args, '--cdp-url', $options->cdpUrl);
        $args = Args::value($args, '--bidi-url', $options->bidiUrl);
        $args = Args::value($args, '--user-data-dir', $options->userDataDir);

        return array_merge($args, self::tree($options->tree));
    }

    /**
     * @param \Nhrbuilds\Flashbrowse\Options\ActOptions $options
     * @return list<string>
     */
    public static function act(int $actionId, object $options): array
    {
        if ($options->sessionId === '') {
            throw new \ValueError('act requires a session id');
        }
        $args = ['act', (string) $actionId];
        $args = Args::value($args, '--session-id', $options->sessionId);
        $args = Args::choice($args, '--action', $options->action, Choices::browserAction());
        $args = Args::value($args, '--value', $options->value);

        return array_merge($args, self::outline($options->outline));
    }

    /**
     * @param \Nhrbuilds\Flashbrowse\Options\DumpOptions $options
     * @return list<string>
     */
    public static function dump(string $url, object $options): array
    {
        $args = ['dump', $url];
        $args = Args::choice($args, '--format', $options->format, Choices::dumpFormat());
        $args = Args::value($args, '--min-words', $options->minWords);
        $args = Args::flag($args, '--no-prune', $options->noPrune);
        $args = Args::flag($args, '--strict', $options->strict);

        return array_merge($args, self::tree($options->tree));
    }

    /**
     * @param list<string> $urls
     * @param \Nhrbuilds\Flashbrowse\Options\BenchOptions $options
     * @return list<string>
     */
    public static function bench(array $urls, object $options): array
    {
        $args = array_merge(['bench'], array_values($urls));

        return Args::flag($args, '--geometry', $options->geometry);
    }

    /**
     * @param \Nhrbuilds\Flashbrowse\Options\SetupOptions $options
     * @return list<string>
     */
    public static function setup(object $options): array
    {
        $args = ['setup'];
        $args = Args::choice($args, '--chrome', $options->chrome, Choices::chromeVariant());

        return Args::flag($args, '--force', $options->force);
    }

    /**
     * @param \Nhrbuilds\Flashbrowse\Options\DoctorOptions $options
     * @return list<string>
     */
    public static function doctor(object $options): array
    {
        return Args::flag(['doctor'], '--json', $options->json);
    }

    /**
     * @param \Nhrbuilds\Flashbrowse\Options\StatsOptions $options
     * @return list<string>
     */
    public static function stats(object $options): array
    {
        $args = Args::value(['stats'], '--limit', $options->limit);

        return Args::flag($args, '--json', $options->json);
    }

    /**
     * @return list<string>
     */
    public static function updateCheck(): array
    {
        return ['update', '--check'];
    }

    /**
     * @return list<string>
     */
    public static function close(string $sessionId): array
    {
        if ($sessionId === '') {
            throw new \ValueError('close requires a session id');
        }

        return Args::value(['close'], '--session-id', $sessionId);
    }

    /**
     * @param \Nhrbuilds\Flashbrowse\Options\McpOptions $options
     * @return list<string>
     */
    public static function mcp(object $options): array
    {
        $args = ['mcp'];
        $args = Args::value($args, '--cdp-url', $options->cdpUrl);
        $args = Args::value($args, '--bidi-url', $options->bidiUrl);
        $args = Args::value($args, '--user-data-dir', $options->userDataDir);
        $args = Args::value($args, '--storage-state-root', $options->storageStateRoot);
        $args = Args::value($args, '--file-root', $options->fileRoot);

        return $args;
    }

    /**
     * @param \Nhrbuilds\Flashbrowse\Options\TreeOptions $options
     * @return list<string>
     */
    private static function tree(object $options): array
    {
        $args = Args::flag([], '--geometry', $options->geometry);
        $args = Args::value($args, '--max-depth', $options->maxDepth);
        $args = Args::value($args, '--target', $options->target);
        $args = Args::value($args, '--out', $options->out);

        return array_merge($args, self::outline($options->outline));
    }

    /**
     * @param \Nhrbuilds\Flashbrowse\Options\OutlineOptions $options
     * @return list<string>
     */
    private static function outline(object $options): array
    {
        $args = Args::value([], '--auto-outline-tokens', $options->autoOutlineTokens);
        $args = Args::value($args, '--section', $options->section);
        $args = Args::value($args, '--page', $options->page);

        return Args::flag($args, '--outline', $options->outline);
    }
}
