"""Option semantics: unset, zero, empty, and False are four different things.

Each case pins one distinction the CLI makes: an unset flag is absent, a flag
set to zero or an empty value is still sent, and an explicitly false boolean is
sent as false rather than dropped. These are the cases a dataclass default
tends to erase, so each one is asserted on argv rather than on the object.
"""

from __future__ import annotations

from pathlib import Path
from typing import Any, Dict, List

import pytest

from flagtable import build_client, build_options, invoke
from support import last_argv, write_script


def run(workdir: Path, env: Dict[str, str], command: str, **fields: Any) -> List[str]:
    recorder = workdir / "record.jsonl"
    recorder.write_text("", encoding="utf-8")
    script = workdir / "bin" / "flashbrowse"
    client = build_client(script, dict(env, FAKE_RECORD=str(recorder)))
    invoke(client, command, build_options(command, fields))
    return last_argv(recorder)


@pytest.fixture(scope="module")
def case_dir(tmp_path_factory: pytest.TempPathFactory) -> Path:
    directory = tmp_path_factory.mktemp("option-semantics")
    write_script(directory / "bin")
    return directory


def test_an_unset_integer_is_absent(case_dir: Path, isolated_env: Dict[str, str]) -> None:
    argv = run(case_dir, isolated_env, "open")
    assert "--max-depth" not in argv


def test_a_zero_integer_is_sent(case_dir: Path, isolated_env: Dict[str, str]) -> None:
    argv = run(case_dir, isolated_env, "open", max_depth=0)
    assert "--max-depth" in argv and argv[argv.index("--max-depth") + 1] == "0"


def test_an_unset_target_differs_from_target_zero(case_dir: Path, isolated_env: Dict[str, str]) -> None:
    unset = run(case_dir, isolated_env, "open")
    zero = run(case_dir, isolated_env, "open", target=0)
    assert "--target" not in unset
    assert "--target" in zero


def test_an_unset_string_is_absent(case_dir: Path, isolated_env: Dict[str, str]) -> None:
    argv = run(case_dir, isolated_env, "open")
    assert "--out" not in argv


def test_an_empty_string_is_sent_as_an_empty_value(case_dir: Path, isolated_env: Dict[str, str]) -> None:
    argv = run(case_dir, isolated_env, "open", out="")
    assert "--out=" in argv


def test_an_unset_boolean_is_absent(case_dir: Path, isolated_env: Dict[str, str]) -> None:
    argv = run(case_dir, isolated_env, "open")
    assert "--geometry" not in argv
    assert "--outline" not in argv


def test_a_false_boolean_is_not_sent_for_a_plain_switch(case_dir: Path, isolated_env: Dict[str, str]) -> None:
    argv = run(case_dir, isolated_env, "open", geometry=False, outline=False)
    assert "--geometry" not in argv
    assert "--outline" not in argv


def test_a_true_boolean_is_sent_for_a_plain_switch(case_dir: Path, isolated_env: Dict[str, str]) -> None:
    argv = run(case_dir, isolated_env, "open", geometry=True, outline=True)
    assert "--geometry" in argv and "--outline" in argv


@pytest.mark.parametrize("value,expected", [(True, "--no-sandbox=true"), (False, "--no-sandbox=false")])
def test_an_optional_boolean_is_always_explicit(
    case_dir: Path, isolated_env: Dict[str, str], value: bool, expected: str
) -> None:
    recorder = case_dir / "record-optional.jsonl"
    recorder.write_text("", encoding="utf-8")
    script = case_dir / "bin" / "flashbrowse"
    client = build_client(script, dict(isolated_env, FAKE_RECORD=str(recorder)), {"no_sandbox": value})
    client.run(["--version"])
    assert expected in last_argv(recorder)


@pytest.mark.parametrize("value,expected", [(True, "--allow-file=true"), (False, "--allow-file=false")])
def test_allow_file_is_always_explicit(
    case_dir: Path, isolated_env: Dict[str, str], value: bool, expected: str
) -> None:
    recorder = case_dir / "record-allow.jsonl"
    recorder.write_text("", encoding="utf-8")
    script = case_dir / "bin" / "flashbrowse"
    client = build_client(script, dict(isolated_env, FAKE_RECORD=str(recorder)), {"allow_file": value})
    client.run(["--version"])
    assert expected in last_argv(recorder)


@pytest.mark.parametrize(
    "value,expected", [(True, "--allow-link-local=true"), (False, "--allow-link-local=false")]
)
def test_allow_link_local_is_always_explicit(
    case_dir: Path, isolated_env: Dict[str, str], value: bool, expected: str
) -> None:
    """The 1.14.0 metadata opt-in reaches the binary in the joined form."""
    recorder = case_dir / "record-allow-link-local.jsonl"
    recorder.write_text("", encoding="utf-8")
    script = case_dir / "bin" / "flashbrowse"
    client = build_client(
        script, dict(isolated_env, FAKE_RECORD=str(recorder)), {"allow_link_local": value}
    )
    client.run(["--version"])
    assert expected in last_argv(recorder)


def test_an_unset_optional_boolean_renders_nothing(
    case_dir: Path, isolated_env: Dict[str, str]
) -> None:
    recorder = case_dir / "record-unset.jsonl"
    recorder.write_text("", encoding="utf-8")
    script = case_dir / "bin" / "flashbrowse"
    build_client(script, dict(isolated_env, FAKE_RECORD=str(recorder))).run(["--version"])
    argv = last_argv(recorder)
    assert not [argument for argument in argv if argument.startswith("--no-sandbox")]
    assert not [argument for argument in argv if argument.startswith("--allow-file")]
    assert not [argument for argument in argv if argument.startswith("--allow-link-local")]


def test_a_zero_min_words_reaches_the_binary(case_dir: Path, isolated_env: Dict[str, str]) -> None:
    argv = run(case_dir, isolated_env, "dump", min_words=0)
    assert argv[argv.index("--min-words") + 1] == "0"


def test_a_zero_outline_budget_reaches_the_binary(case_dir: Path, isolated_env: Dict[str, str]) -> None:
    argv = run(case_dir, isolated_env, "open", auto_outline_tokens=0)
    assert argv[argv.index("--auto-outline-tokens") + 1] == "0"


def test_a_zero_limit_reaches_the_binary(case_dir: Path, isolated_env: Dict[str, str]) -> None:
    argv = run(case_dir, isolated_env, "stats", limit=0)
    assert argv[argv.index("--limit") + 1] == "0"


def test_an_empty_section_is_not_confused_with_unset(case_dir: Path, isolated_env: Dict[str, str]) -> None:
    unset = run(case_dir, isolated_env, "open")
    empty = run(case_dir, isolated_env, "open", section="")
    assert "--section" not in unset
    assert "--section=" in empty


def test_each_option_reaches_argv_exactly_once(case_dir: Path, isolated_env: Dict[str, str]) -> None:
    argv = run(case_dir, isolated_env, "open", max_depth=2, target=3, section="s1", outline=True, geometry=True)
    for flag in ("--max-depth", "--target", "--section", "--outline", "--geometry"):
        assert argv.count(flag) == 1, f"{flag} appeared {argv.count(flag)} times: {argv}"


def test_a_global_option_is_rendered_once_per_command(
    case_dir: Path, isolated_env: Dict[str, str]
) -> None:
    recorder = case_dir / "record-global.jsonl"
    recorder.write_text("", encoding="utf-8")
    script = case_dir / "bin" / "flashbrowse"
    client = build_client(script, dict(isolated_env, FAKE_RECORD=str(recorder)), {"engine": "firefox", "verbose": True})
    client.run(["--version"])
    argv = last_argv(recorder)
    assert argv.count("--engine") == 1
    assert argv.count("--verbose") == 1
    assert argv.index("--verbose") < argv.index("--version")


def test_the_same_field_set_twice_does_not_duplicate_it(
    case_dir: Path, isolated_env: Dict[str, str]
) -> None:
    argv = run(case_dir, isolated_env, "dump", format="raw", strict=True, no_prune=True)
    assert argv.count("--format") == 1 and argv.count("--strict") == 1 and argv.count("--no-prune") == 1


def test_run_options_never_reach_argv(case_dir: Path, isolated_env: Dict[str, str]) -> None:
    recorder = case_dir / "record-runopts.jsonl"
    recorder.write_text("", encoding="utf-8")
    script = case_dir / "bin" / "flashbrowse"
    client = build_client(script, dict(isolated_env, FAKE_RECORD=str(recorder)))
    from flashbrowse import RunOptions

    client.run(["--version"], RunOptions(timeout=5.0, max_output_bytes=1024, cwd=str(case_dir)))
    argv = last_argv(recorder)
    assert argv == ["--version"], f"a process setting leaked into argv: {argv}"


def test_a_wrong_typed_value_is_neither_coerced_nor_dropped(
    case_dir: Path, isolated_env: Dict[str, str]
) -> None:
    """Types are enforced statically, so a wrong type must at least survive to the binary."""
    argv = run(case_dir, isolated_env, "open", max_depth="three")
    assert "--max-depth" in argv
    assert argv[argv.index("--max-depth") + 1] == "three", "the client rewrote a value it did not understand"


def test_mcp_client_options_default_to_the_documented_values() -> None:
    from flashbrowse import McpClientOptions

    defaults = McpClientOptions()
    assert defaults.request_timeout == 125.0
    assert defaults.initialize_timeout == 20.0
    assert defaults.shutdown_timeout == 5.0
    assert defaults.max_line_bytes == 1024 * 1024
    assert defaults.max_response_line_bytes == 64 * 1024 * 1024


@pytest.mark.parametrize(
    "field,value",
    [
        ("request_timeout", 0),
        ("initialize_timeout", -1),
        ("shutdown_timeout", 0),
        ("max_line_bytes", 0),
    ],
)
def test_mcp_client_options_refuse_impossible_values(field: str, value: float) -> None:
    from flashbrowse import McpClientOptions
    from flashbrowse.mcp_client import MCPClient

    settings = McpClientOptions(**{field: value})
    with pytest.raises(ValueError):
        MCPClient("flashbrowse", [], options=settings)


def test_a_response_limit_below_the_request_limit_is_refused() -> None:
    from flashbrowse import McpClientOptions
    from flashbrowse.mcp_client import MCPClient

    with pytest.raises(ValueError):
        MCPClient("flashbrowse", [], options=McpClientOptions(max_line_bytes=4096, max_response_line_bytes=1024))
