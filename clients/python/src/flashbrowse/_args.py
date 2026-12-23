"""Command-line argument assembly, shared by every typed method."""

from __future__ import annotations

from typing import Iterable, List, Optional, Sequence, Tuple, TypeVar

from .options import GlobalOptions, TreeRenderOptions

ChoiceT = TypeVar("ChoiceT", bound=str)


def require_choice(name: str, value: Optional[str], allowed: Sequence[str]) -> Optional[str]:
    """Refuse a value the binary would reject, before anything is spawned."""
    if value is None:
        return None
    if value not in allowed:
        raise ValueError(f"{name} must be one of {', '.join(allowed)}; received {value!r}.")
    return value


def append_value(args: List[str], flag: str, value: Optional[str]) -> None:
    """Append a flag and its value, joining when the value could read as a flag."""
    if value is None:
        return
    if len(value) == 0 or value.startswith("-"):
        args.append(f"{flag}={value}")
    else:
        args.append(flag)
        args.append(value)


def option_args(pairs: Iterable[Tuple[str, Optional[str]]]) -> List[str]:
    args: List[str] = []
    for flag, value in pairs:
        append_value(args, flag, value)
    return args


def global_args(options: GlobalOptions) -> List[str]:
    """The global flags, which go before the command word."""
    args: List[str] = []
    append_value(args, "--engine", require_choice("engine", options.engine, ("chrome", "chromium", "firefox")))
    append_value(args, "--chrome-path", options.chrome_path)
    append_value(args, "--firefox-path", options.firefox_path)
    append_value(args, "--chrome-variant", require_choice("chrome_variant", options.chrome_variant, ("shell", "full")))
    append_value(
        args,
        "--resource-policy",
        require_choice("resource_policy", options.resource_policy, ("agent-default", "text-only", "full-render")),
    )
    append_value(args, "--wss-ca-file", options.wss_ca_file)
    if options.wss_insecure:
        args.append("--wss-insecure")
    if options.text_only:
        args.append("--text-only")
    if options.full_render:
        args.append("--full-render")
    append_value(
        args,
        "--stealth-profile",
        require_choice("stealth_profile", options.stealth_profile, ("host-native", "windows")),
    )
    # An explicit boolean only reaches the browser in the joined form, so the
    # value is always spelled out: `--no-sandbox=false` keeps the sandbox on.
    if options.no_sandbox is not None:
        args.append(f"--no-sandbox={'true' if options.no_sandbox else 'false'}")
    if options.allow_file is not None:
        args.append(f"--allow-file={'true' if options.allow_file else 'false'}")
    if options.allow_link_local is not None:
        args.append(f"--allow-link-local={'true' if options.allow_link_local else 'false'}")
    append_value(args, "--tree-format", require_choice("tree_format", options.tree_format, ("text", "compact")))
    if options.verbose:
        args.append("--verbose")
    append_value(args, "--log-format", require_choice("log_format", options.log_format, ("text", "json")))
    return args


def tree_args(options: TreeRenderOptions) -> List[str]:
    """The flags that shape a rendered tree, shared by `open` and `dump`."""
    args: List[str] = []
    if options.geometry:
        args.append("--geometry")
    args.extend(
        option_args(
            (
                ("--max-depth", None if options.max_depth is None else str(options.max_depth)),
                ("--target", None if options.target is None else str(options.target)),
                ("--out", options.out),
                (
                    "--auto-outline-tokens",
                    None if options.auto_outline_tokens is None else str(options.auto_outline_tokens),
                ),
                ("--section", options.section),
                ("--page", None if options.page is None else str(options.page)),
            )
        )
    )
    if options.outline:
        args.append("--outline")
    return args


def command_args(command: str, pairs: Iterable[Tuple[str, Optional[str]]]) -> List[str]:
    return [command, *option_args(pairs)]
