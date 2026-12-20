<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Options;

/**
 * The flags that shape a rendered tree, shared by `open` and `dump`.
 *
 * Every property is nullable, and null is the only thing that means "unset":
 * `0` for maxDepth, target or autoOutlineTokens, and '' for section or out, are
 * values the native CLI receives.
 */
final class TreeOptions
{
    /**
     * @param bool $geometry Renders the viewport geometry of each element.
     * @param int|null $maxDepth Limits how deep the tree is read.
     * @param int|null $target Renders one action id's subtree.
     * @param string|null $out Writes the tree to a file instead of standard output.
     */
    public function __construct(
        public readonly bool $geometry = false,
        public readonly ?int $maxDepth = null,
        public readonly ?int $target = null,
        public readonly ?string $out = null,
        public readonly OutlineOptions $outline = new OutlineOptions(),
    ) {
    }
}
