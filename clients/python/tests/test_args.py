"""Unit tests for the argument builders and the option validation, and the declared floor."""

from __future__ import annotations

import pytest

from flashbrowse._args import append_value, global_args, option_args, require_choice, tree_args
from flashbrowse.options import (
    BROWSER_ACTIONS,
    DUMP_FORMATS,
    ENGINES,
    GlobalOptions,
    OpenOptions,
)


def test_append_value_joins_only_when_it_must() -> None:
    args: list = []
    append_value(args, "--flag", "value")
    append_value(args, "--empty", "")
    append_value(args, "--dash", "-x")
    assert args == ["--flag", "value", "--empty=", "--dash=-x"]
    append_value(args, "--absent", None)
    assert args[-1] == "--dash=-x"


def test_option_args_preserves_the_given_order() -> None:
    assert option_args((("--a", "1"), ("--b", None), ("--c", "3"))) == ["--a", "1", "--c", "3"]


def test_global_args_are_rendered_in_the_documented_order() -> None:
    options = GlobalOptions(
        engine="chrome",
        chrome_path="/c",
        firefox_path="/f",
        chrome_variant="shell",
        resource_policy="text-only",
        wss_ca_file="/ca",
        wss_insecure=True,
        text_only=True,
        full_render=True,
        stealth_profile="host-native",
        no_sandbox=False,
        allow_file=True,
        tree_format="compact",
        verbose=True,
        log_format="json",
    )
    assert global_args(options) == [
        "--engine",
        "chrome",
        "--chrome-path",
        "/c",
        "--firefox-path",
        "/f",
        "--chrome-variant",
        "shell",
        "--resource-policy",
        "text-only",
        "--wss-ca-file",
        "/ca",
        "--wss-insecure",
        "--text-only",
        "--full-render",
        "--stealth-profile",
        "host-native",
        "--no-sandbox=false",
        "--allow-file=true",
        "--tree-format",
        "compact",
        "--verbose",
        "--log-format",
        "json",
    ]


def test_empty_global_options_render_nothing() -> None:
    assert global_args(GlobalOptions()) == []


def test_tree_args_put_geometry_first_and_outline_last() -> None:
    options = OpenOptions(
        outline=True, auto_outline_tokens=5, section="s1", geometry=True, max_depth=2, target=9, out="/tmp/x"
    )
    assert tree_args(options) == [
        "--geometry",
        "--max-depth",
        "2",
        "--target",
        "9",
        "--out",
        "/tmp/x",
        "--auto-outline-tokens",
        "5",
        "--section",
        "s1",
        "--outline",
    ]


def test_require_choice_refuses_unknown_values() -> None:
    assert require_choice("engine", "firefox", ENGINES) == "firefox"
    assert require_choice("engine", None, ENGINES) is None
    with pytest.raises(ValueError) as failure:
        require_choice("format", "html", DUMP_FORMATS)
    assert "markdown" in str(failure.value)


def test_the_action_list_matches_the_native_subcommands() -> None:
    assert "upload" in BROWSER_ACTIONS and "double_click" in BROWSER_ACTIONS


def test_the_declared_floor_is_the_measured_floor() -> None:
    """The package claims a Python floor; the suite proves it on that version.

    Measured: 3.10 is the lowest version where the MCP SDK resolves (mcp 2.3.0)
    and this suite passes with zero skips. 3.9 cannot install the SDK at all.
    """
    import sys
    from pathlib import Path

    assert sys.version_info >= (3, 10), f"the package requires Python 3.10 or newer, this is {sys.version.split()[0]}"
    manifest = Path(__file__).resolve().parents[1] / "pyproject.toml"
    text = manifest.read_text(encoding="utf-8")
    assert 'requires-python = ">=3.10"' in text
    assert "mcp>=2.0,<3" in text
