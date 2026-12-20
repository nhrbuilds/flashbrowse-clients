<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Internal;

use Nhrbuilds\Flashbrowse\BrowserAction;
use Nhrbuilds\Flashbrowse\ChromeVariant;
use Nhrbuilds\Flashbrowse\DumpFormat;
use Nhrbuilds\Flashbrowse\Engine;
use Nhrbuilds\Flashbrowse\LogFormat;
use Nhrbuilds\Flashbrowse\ResourcePolicy;
use Nhrbuilds\Flashbrowse\StealthProfile;
use Nhrbuilds\Flashbrowse\TreeFormat;

/**
 * The values each constrained option accepts, read from its enum so the two
 * cannot disagree.
 *
 * An option may also be passed as a plain string, because the value can come
 * from configuration; that string is checked against this list before anything
 * is spawned, and an unusable one raises \ValueError naming every value the
 * native CLI accepts.
 */
final class Choices
{
    /** @return list<string> */
    public static function engine(): array
    {
        return self::values(Engine::cases());
    }

    /** @return list<string> */
    public static function chromeVariant(): array
    {
        return self::values(ChromeVariant::cases());
    }

    /** @return list<string> */
    public static function resourcePolicy(): array
    {
        return self::values(ResourcePolicy::cases());
    }

    /** @return list<string> */
    public static function stealthProfile(): array
    {
        return self::values(StealthProfile::cases());
    }

    /** @return list<string> */
    public static function logFormat(): array
    {
        return self::values(LogFormat::cases());
    }

    /** @return list<string> */
    public static function treeFormat(): array
    {
        return self::values(TreeFormat::cases());
    }

    /** @return list<string> */
    public static function dumpFormat(): array
    {
        return self::values(DumpFormat::cases());
    }

    /** @return list<string> */
    public static function browserAction(): array
    {
        return self::values(BrowserAction::cases());
    }

    /**
     * Returns the rendered value of a constrained option, or null when it is
     * unset.
     *
     * @param \BackedEnum|string|null $value
     * @param list<string> $allowed
     * @throws \ValueError When the value is not one the binary accepts.
     */
    public static function resolve(string $field, \BackedEnum|string|null $value, array $allowed): ?string
    {
        if ($value === null) {
            return null;
        }
        $rendered = $value instanceof \BackedEnum ? (string) $value->value : $value;
        if (!in_array($rendered, $allowed, true)) {
            throw new \ValueError(sprintf(
                '%s must be one of %s; received "%s"',
                $field,
                implode(', ', $allowed),
                $rendered,
            ));
        }

        return $rendered;
    }

    /**
     * @param list<\BackedEnum> $cases
     * @return list<string>
     */
    private static function values(array $cases): array
    {
        return array_map(static fn (\BackedEnum $case): string => (string) $case->value, $cases);
    }
}
