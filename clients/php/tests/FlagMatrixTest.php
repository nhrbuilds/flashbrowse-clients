<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Tests;

use PHPUnit\Framework\Attributes\DataProvider;
use PHPUnit\Framework\Attributes\Test;

/**
 * Every flag of every command, derived from spec/cli-flags.json.
 *
 * Each (command, flag) pair is two cases: set, where the flag has to appear in
 * that command's argv exactly once with the value it was given, and unset,
 * where it must not appear at all. The unset direction is not decoration: a
 * builder that sends a flag nobody asked for (a default --json, an implicit
 * --outline) is a real class of bug that only this direction catches.
 */
final class FlagMatrixTest extends TestCase
{
    /**
     * @return iterable<string, array{string, string}>
     */
    public static function cases(): iterable
    {
        $spec = self::spec('cli-flags.json');
        foreach ($spec['commands'] as $command => $definition) {
            foreach ($definition['flags'] as $flag) {
                $name = $command . ' ' . $flag['name'];
                yield $name => [(string) $command, (string) $flag['name']];
            }
        }
    }

    #[Test]
    #[DataProvider('cases')]
    public function a_set_flag_appears_once_with_its_value(string $command, string $flag): void
    {
        if (in_array($flag, FlagPlan::PASSTHROUGH_FLAGS, true)) {
            $argv = FlagPlan::client()->argvFor(array_merge([$command], [$flag]));
            self::assertContains($flag, $argv, 'the passthrough did not forward ' . $flag);
            self::assertSame([$flag], self::occurrences($argv, $flag), 'the passthrough rewrote ' . $flag);

            return;
        }
        $sample = FlagPlan::sampleValue($flag);
        $argv = FlagPlan::argv($command, [$flag => $sample]);
        $takesValue = !in_array($flag, FlagPlan::SWITCHES, true);
        $values = self::renderedValues($argv, $flag, $takesValue);
        self::assertCount(1, $values, sprintf('%s %s must appear exactly once in %s', $command, $flag, self::render($argv)));
        self::assertSame(self::expectedRendered($flag, $sample, $takesValue), $values[0], sprintf(
            '%s %s carried the wrong value in %s',
            $command,
            $flag,
            self::render($argv),
        ));
        if (self::isGlobal($flag)) {
            self::assertLessThan(
                (int) array_search($command, $argv, true),
                (int) array_search($flag, $argv, true),
                sprintf('the global flag %s must come before the command word in %s', $flag, self::render($argv)),
            );
        } else {
            self::assertGreaterThan(
                (int) array_search($command, $argv, true),
                (int) array_search($flag, $argv, true),
                sprintf('the command flag %s came before the command word in %s', $flag, self::render($argv)),
            );
        }
    }

    #[Test]
    #[DataProvider('cases')]
    public function an_unset_flag_is_absent(string $command, string $flag): void
    {
        if (in_array($flag, FlagPlan::PASSTHROUGH_FLAGS, true)) {
            self::assertSame([], self::renderedValues(FlagPlan::argv($command), $flag), $flag . ' appeared when nothing asked for it');

            return;
        }
        if (in_array($flag, FlagPlan::requiredFlags($command), true)) {
            // A required flag cannot be left out: the only honest unset case
            // is that the client refuses to build the command without it.
            $this->expectException(\ValueError::class);
            $this->expectExceptionMessage('session id');
            FlagPlan::argvWithEmpty($command, $flag);

            return;
        }
        if (in_array($flag, FlagPlan::ALWAYS_FLAGS, true)) {
            // `update` is only ever reachable as a check, so the flag cannot be
            // absent: what can fail is an extra argument or a missing check.
            self::assertSame([$flag], self::occurrences(FlagPlan::argv($command), $flag));
            self::assertSame(['--check'], array_slice(FlagPlan::argv($command), -1), 'update rendered something besides --check');

            return;
        }
        self::assertSame(
            [],
            self::renderedValues(FlagPlan::argv($command), $flag),
            sprintf('%s %s was sent although nothing asked for it: %s', $command, $flag, self::render(FlagPlan::argv($command))),
        );
    }

    /**
     * Every value of every constrained flag is accepted, and the flag carries
     * it.
     *
     * @return iterable<string, array{string, string, string}>
     */
    public static function enumValues(): iterable
    {
        $spec = self::spec('cli-flags.json');
        $seen = [];
        foreach ($spec['commands'] as $command => $definition) {
            foreach ($definition['flags'] as $flag) {
                if ($flag['possible_values'] === []) {
                    continue;
                }
                foreach ($flag['possible_values'] as $value) {
                    $key = $flag['name'] . '|' . $value;
                    if (isset($seen[$key])) {
                        continue;
                    }
                    $seen[$key] = true;
                    yield $flag['name'] . ' ' . $value => [(string) $command, (string) $flag['name'], (string) $value];
                }
            }
        }
    }

    #[Test]
    #[DataProvider('enumValues')]
    public function a_documented_choice_is_rendered(string $command, string $flag, string $value): void
    {
        $argv = FlagPlan::argv($command, [$flag => $value]);
        self::assertSame([$value], self::renderedValues($argv, $flag), sprintf('%s %s did not carry "%s"', $command, $flag, $value));
    }

    private static function isGlobal(string $flag): bool
    {
        return in_array($flag, FlagPlan::globalFlags(), true);
    }

    /**
     * Every value rendered for a flag, in either the joined or the separate
     * form.
     *
     * @param list<string> $argv
     * @return list<string>
     */
    private static function renderedValues(array $argv, string $flag, bool $takesValue = true): array
    {
        $values = [];
        foreach ($argv as $index => $entry) {
            if ($entry === $flag) {
                $next = $argv[$index + 1] ?? null;
                $values[] = $takesValue && $next !== null && !str_starts_with($next, '--') ? $next : '';

                continue;
            }
            if (str_starts_with($entry, $flag . '=')) {
                $values[] = substr($entry, strlen($flag) + 1);
            }
        }

        return $values;
    }

    /**
     * Every entry that names a flag, in either form.
     *
     * @param list<string> $argv
     * @return list<string>
     */
    private static function occurrences(array $argv, string $flag): array
    {
        $found = [];
        foreach ($argv as $entry) {
            if ($entry === $flag || str_starts_with($entry, $flag . '=')) {
                $found[] = $entry === $flag ? $flag : $flag;
            }
        }

        return $found;
    }

    private static function expectedRendered(string $flag, string|int|bool $value, bool $takesValue): string
    {
        return match (true) {
            $flag === '--no-sandbox', $flag === '--allow-file' => 'true',
            !$takesValue => '',
            default => (string) $value,
        };
    }

    /**
     * @param list<string> $argv
     */
    private static function render(array $argv): string
    {
        return implode(' ', $argv);
    }
}
