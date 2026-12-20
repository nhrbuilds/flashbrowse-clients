"""The CLI flag matrix: every flag the spec lists, rendered and measured.

Each case sets exactly one option, runs the real command path against a
recording fake executable, and asserts what reached argv. The table comes from
`flagtable.py`, which is checked against `spec/cli-flags.json`, so a flag that
the binary gains shows up here as a missing case rather than as silence.
"""

from __future__ import annotations

import itertools
import os
from pathlib import Path
from typing import Dict, List, Tuple

import pytest

from flagtable import (
    COMMAND_FLAGS,
    ENUM_FLAGS,
    GLOBAL_FLAGS,
    INTEGER_FLAGS,
    OPTION_CLASSES,
    STRING_FLAGS,
    all_flag_cases,
    build_client,
    build_options,
    enum_values,
    invoke,
    load_spec,
)
from support import last_argv, write_script

CASES = all_flag_cases()
COMMANDS = sorted(COMMAND_FLAGS)
_RUNS = itertools.count()


@pytest.fixture(scope="module")
def workdir(tmp_path_factory: pytest.TempPathFactory) -> Path:
    directory = tmp_path_factory.mktemp("flag-matrix")
    write_script(directory / "bin")
    return directory


@pytest.fixture(scope="module")
def script(workdir: Path) -> Path:
    return workdir / "bin" / "flashbrowse"


def run_with(
    workdir: Path,
    env: Dict[str, str],
    command: str,
    command_overrides: Dict[str, object] | None = None,
    global_overrides: Dict[str, object] | None = None,
) -> List[str]:
    """Run one command with the given options and return the argv the client passed."""
    recorder = workdir / f"record-{next(_RUNS)}.jsonl"
    recorder.write_text("", encoding="utf-8")
    script = workdir / "bin" / "flashbrowse"
    client = build_client(script, dict(env, FAKE_RECORD=str(recorder)), global_overrides or {})
    invoke(client, command, build_options(command, command_overrides or {}))
    return last_argv(recorder)


@pytest.mark.parametrize("case", CASES, ids=[case.id for case in CASES])
def test_a_set_flag_reaches_argv_exactly_once(
    workdir: Path, isolated_env: Dict[str, str], case: object
) -> None:
    from flagtable import FlagCase

    assert isinstance(case, FlagCase)
    if case.scope == "global":
        argv = run_with(workdir, isolated_env, case.command, {}, {case.field: case.value})
    else:
        argv = run_with(workdir, isolated_env, case.command, {case.field: case.value}, {})
    rendered = [argument.split("=", 1)[0] for argument in argv]
    assert case.flag in rendered, f"{case.flag} was not rendered for {case.command}: {argv}"
    assert rendered.count(case.flag) == 1, f"{case.flag} was rendered more than once: {argv}"


@pytest.fixture(scope="module")
def default_argvs(workdir: Path, tmp_path_factory: pytest.TempPathFactory) -> Dict[str, List[str]]:
    """The argv of each command with every optional flag left unset."""
    env = {
        "PATH": os.environ.get("PATH", "/usr/bin:/bin"),
        "HOME": str(workdir),
        "XDG_CACHE_HOME": str(workdir / "cache"),
        "TMPDIR": str(workdir / "tmp"),
    }
    (workdir / "cache").mkdir(exist_ok=True)
    (workdir / "tmp").mkdir(exist_ok=True)
    _ = tmp_path_factory
    return {command: run_with(workdir, env, command) for command in COMMANDS}


OPTIONAL_CASES = [case for case in CASES if not case.required]
REQUIRED_CASES = [case for case in CASES if case.required]


@pytest.mark.parametrize("case", OPTIONAL_CASES, ids=[f"{case.id}:unset" for case in OPTIONAL_CASES])
def test_an_unset_flag_is_absent_from_argv(case: object, default_argvs: Dict[str, List[str]]) -> None:
    from flagtable import FlagCase

    assert isinstance(case, FlagCase)
    argv = default_argvs[case.command]
    rendered = [argument.split("=", 1)[0] for argument in argv]
    assert case.flag not in rendered, f"{case.flag} appeared although its option was unset: {argv}"


@pytest.mark.parametrize("case", REQUIRED_CASES, ids=[f"{case.id}:required" for case in REQUIRED_CASES])
def test_a_required_flag_is_rendered_even_with_nothing_else_set(
    case: object, default_argvs: Dict[str, List[str]]
) -> None:
    from flagtable import FlagCase

    assert isinstance(case, FlagCase)
    argv = default_argvs[case.command]
    assert case.flag in [argument.split("=", 1)[0] for argument in argv], argv


@pytest.mark.parametrize("command", COMMANDS)
def test_a_global_flag_precedes_the_command_word(
    workdir: Path, isolated_env: Dict[str, str], command: str
) -> None:
    argv = run_with(workdir, isolated_env, command, {}, {"engine": "firefox"})
    assert argv[0:2] == ["--engine", "firefox"], argv
    index = argv.index("--engine")
    command_index = next(i for i, argument in enumerate(argv) if argument == command)
    assert index < command_index, f"the global flag came after the command word: {argv}"


@pytest.mark.parametrize("case", STRING_FLAGS, ids=[f"{c}:{f}" for c, f, _ in STRING_FLAGS])
def test_a_value_with_a_space_stays_one_argument(
    workdir: Path, isolated_env: Dict[str, str], case: Tuple[str, str, str]
) -> None:
    command, flag, field = case
    value = "/tmp/a directory/with spaces.txt"
    if command == "global":
        argv = run_with(workdir, isolated_env, "open", {}, {field: value})
    else:
        argv = run_with(workdir, isolated_env, command, {field: value}, {})
    assert flag in argv, argv
    assert argv[argv.index(flag) + 1] == value, f"the value was split: {argv}"


@pytest.mark.parametrize("case", STRING_FLAGS, ids=[f"{c}:{f}" for c, f, _ in STRING_FLAGS])
def test_a_value_with_a_leading_dash_is_joined(
    workdir: Path, isolated_env: Dict[str, str], case: Tuple[str, str, str]
) -> None:
    command, flag, field = case
    value = "--not-a-flag"
    if command == "global":
        argv = run_with(workdir, isolated_env, "open", {}, {field: value})
    else:
        argv = run_with(workdir, isolated_env, command, {field: value}, {})
    assert f"{flag}={value}" in argv, f"a leading dash was not joined: {argv}"
    assert flag not in argv, "the value was left as a separate argv entry the binary would read as a flag"


@pytest.mark.parametrize(
    "case",
    [
        ("global", "--chrome-path", "chrome_path"),
        ("open", "--section", "section"),
        ("open", "--out", "out"),
        ("act", "--value", "value"),
        ("dump", "--out", "out"),
        ("mcp", "--file-root", "file_root"),
    ],
    ids=["global:--chrome-path", "open:--section", "open:--out", "act:--value", "dump:--out", "mcp:--file-root"],
)
def test_an_empty_value_is_joined(
    workdir: Path, isolated_env: Dict[str, str], case: Tuple[str, str, str]
) -> None:
    command, flag, field = case
    if command == "global":
        argv = run_with(workdir, isolated_env, "open", {}, {field: ""})
    else:
        argv = run_with(workdir, isolated_env, command, {field: ""}, {})
    assert f"{flag}=" in argv, f"an empty value must still carry its flag: {argv}"


@pytest.mark.parametrize("case", INTEGER_FLAGS, ids=[f"{c}:{f}" for c, f, _ in INTEGER_FLAGS])
def test_a_negative_number_is_joined(
    workdir: Path, isolated_env: Dict[str, str], case: Tuple[str, str, str]
) -> None:
    command, flag, field = case
    argv = run_with(workdir, isolated_env, command, {field: -1}, {})
    assert f"{flag}=-1" in argv, f"a negative number was split from its flag: {argv}"


def _enum_values(flag: str, field: str) -> List[str]:
    return enum_values(flag)


ENUM_CASES: List[Tuple[str, str, str, str]] = [
    (command, flag, field, value)
    for command, flag, field in ENUM_FLAGS
    for value in _enum_values(flag, field)
]


@pytest.mark.parametrize("case", ENUM_CASES, ids=[f"{c}:{f}:{v}" for c, f, _, v in ENUM_CASES])
def test_every_value_the_spec_lists_is_accepted(
    workdir: Path, isolated_env: Dict[str, str], case: Tuple[str, str, str, str]
) -> None:
    command, flag, field, value = case
    if command == "global":
        argv = run_with(workdir, isolated_env, "open", {}, {field: value})
    else:
        argv = run_with(workdir, isolated_env, command, {field: value}, {})
    assert flag in argv and argv[argv.index(flag) + 1] == value, f"{value} did not reach argv: {argv}"


@pytest.mark.parametrize("case", ENUM_FLAGS, ids=[f"{c}:{f}" for c, f, _ in ENUM_FLAGS])
def test_a_value_the_spec_does_not_list_is_refused(
    workdir: Path, isolated_env: Dict[str, str], case: Tuple[str, str, str]
) -> None:
    command, flag, field = case
    with pytest.raises(ValueError) as failure:
        if command == "global":
            run_with(workdir, isolated_env, "open", {}, {field: "definitely-not-allowed"})
        else:
            run_with(workdir, isolated_env, command, {field: "definitely-not-allowed"}, {})
    message = str(failure.value)
    assert flag.replace("--", "") in message or field in message, message
    for allowed in enum_values(flag):
        assert allowed in message, f"the refusal must name {allowed}: {message}"


def test_the_table_names_only_fields_that_exist() -> None:
    unknown: List[str] = []
    for command, flags in COMMAND_FLAGS.items():
        option_class = OPTION_CLASSES[command]
        for flag, (field, _) in flags.items():
            if not hasattr(option_class, field):
                unknown.append(f"{command} {flag} -> {field}")
    for flag, (field, _) in GLOBAL_FLAGS.items():
        from flashbrowse import GlobalOptions

        if not hasattr(GlobalOptions, field):
            unknown.append(f"global {flag} -> {field}")
    assert unknown == []


def test_the_table_covers_every_typed_flag_in_the_spec() -> None:
    spec = load_spec()
    documented = {flag["name"] for flag in spec["global"]["flags"]} - {"--help", "--version"}
    covered = {flag for command in COMMAND_FLAGS for flag in COMMAND_FLAGS[command]}
    missing = sorted(documented - covered - set(GLOBAL_FLAGS))
    assert missing == []


def test_commands_in_the_table_are_the_commands_in_the_spec() -> None:
    spec = load_spec()
    assert sorted(spec["commands"]) == COMMANDS
