"""The platform this package is running on, as a plain value.

`sys.platform` is typed as a literal by some type checkers for the machine they
run on, which makes every other platform's branch look unreachable. Reading it
once into a `str` keeps the cross-platform code checkable.
"""

from __future__ import annotations

import sys

PLATFORM: str = sys.platform
