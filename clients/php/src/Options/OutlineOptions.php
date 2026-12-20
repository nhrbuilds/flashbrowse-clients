<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Options;

/**
 * The opt-in structural outline the tree commands render.
 *
 * `open`, `dump` and `act` all accept these three flags and nothing else of the
 * tree group, which is why they are their own object.
 */
final class OutlineOptions
{
    /**
     * @param bool $outline Renders the outline instead of the whole tree.
     * @param int|null $autoOutlineTokens Renders an outline once the tree passes this size.
     * @param string|null $section Renders one section of the outline.
     * @param int|null $page Starts at this line of the untruncated tree, which is the cursor a paged report returned.
     */
    public function __construct(
        public readonly bool $outline = false,
        public readonly ?int $autoOutlineTokens = null,
        public readonly ?string $section = null,
        public readonly ?int $page = null,
    ) {
    }
}
