<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Internal;

/**
 * The one place an option becomes argv entries.
 *
 * Two rules matter here, and both are about what "set" means in PHP:
 *
 * - Absence is `null` and nothing else. A value that is set always renders,
 *   even when it is `''`, `0`, `'0'` or `false`, which PHP would otherwise read
 *   as absent under a truthiness test.
 * - A value that is empty or that starts with "-" is joined to its flag with
 *   "=", so the native parser cannot read it as the next flag. Everything else
 *   is two entries, which stays two entries because the child is spawned with
 *   an argv array and never through a shell.
 */
final class Args
{
    /**
     * Appends a flag with a value, or nothing when the value is unset.
     *
     * @param list<string> $args
     * @return list<string>
     */
    public static function value(array $args, string $flag, int|float|string|null $value): array
    {
        if ($value === null) {
            return $args;
        }
        $rendered = self::scalar($value);
        if ($rendered === '' || str_starts_with($rendered, '-')) {
            $args[] = $flag . '=' . $rendered;

            return $args;
        }
        $args[] = $flag;
        $args[] = $rendered;

        return $args;
    }

    /**
     * Appends a flag that takes no value, when it is enabled.
     *
     * @param list<string> $args
     * @return list<string>
     */
    public static function flag(array $args, string $flag, bool $enabled): array
    {
        if ($enabled) {
            $args[] = $flag;
        }

        return $args;
    }

    /**
     * Appends a flag whose value is an explicit true or false.
     *
     * The value is always joined: `--no-sandbox false` would leave the native
     * parser reading a stray positional, and the flag's whole purpose is that
     * an explicit false reaches the browser.
     *
     * @param list<string> $args
     * @return list<string>
     */
    public static function explicitBoolean(array $args, string $flag, ?bool $value): array
    {
        if ($value === null) {
            return $args;
        }
        $args[] = $flag . '=' . ($value ? 'true' : 'false');

        return $args;
    }

    /**
     * Appends a flag whose value the binary constrains to a set.
     *
     * @param \BackedEnum|string|null $value
     * @param list<string> $allowed
     * @param list<string> $args
     * @return list<string>
     * @throws \ValueError When the value is not one the binary accepts.
     */
    public static function choice(array $args, string $flag, \BackedEnum|string|null $value, array $allowed): array
    {
        $resolved = Choices::resolve($flag, $value, $allowed);

        return self::value($args, $flag, $resolved);
    }

    /**
     * Renders one scalar as the text a flag carries. Integers and floats are
     * rendered so that 0 and 0.0 survive as "0" and "0".
     */
    private static function scalar(int|float|string $value): string
    {
        if (is_int($value)) {
            return (string) $value;
        }
        if (is_float($value)) {
            if ($value === floor($value) && is_finite($value)) {
                return (string) (int) $value;
            }

            return (string) $value;
        }

        return $value;
    }
}
