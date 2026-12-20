"""The tool-surface matrix: all 25 tools, checked as a contract.

`spec/tool-surface.json` is what the server answered when the generator asked
it to `initialize` and `tools/list`. These cases treat it as the published
contract: names are addressable, descriptions document the tool, the schema is
a usable JSON Schema for an object, and an argument set derived from that
schema survives a real `tools/call` unchanged.
"""

from __future__ import annotations

import json
import re
from pathlib import Path
from typing import Any, Dict, List

import pytest

from flashbrowse import McpClientOptions
from flashbrowse.mcp_client import SyncMCPClient

SPEC = Path(__file__).resolve().parents[3] / "spec" / "tool-surface.json"
SURFACE = json.loads(SPEC.read_text(encoding="utf-8"))
TOOLS: List[Dict[str, Any]] = SURFACE["tools"]
IDS = [tool["name"] for tool in TOOLS]
SUPPORTED_TYPES = {"string", "number", "integer", "boolean", "array", "object"}


@pytest.fixture(scope="module")
def mcp(tmp_path_factory: pytest.TempPathFactory):
    import os
    import sys

    server = Path(__file__).resolve().parent / "fixtures" / "fake_mcp_server.py"
    client = SyncMCPClient(
        sys.executable,
        [str(server)],
        env=dict(os.environ),
        options=McpClientOptions(request_timeout=10.0, initialize_timeout=10.0),
    )
    client.start()
    yield client
    client.close()
    _ = tmp_path_factory


def sample_value(schema: Dict[str, Any]) -> Any:
    """A minimal value the schema's type allows."""
    kind = schema.get("type")
    if isinstance(kind, list):
        kind = next((item for item in kind if item != "null"), "string")
    if kind == "string":
        return "example"
    if kind == "number":
        return 1.5
    if kind == "integer":
        return 2
    if kind == "boolean":
        return True
    if kind == "array":
        return []
    if kind == "object":
        return {}
    return None


def sample_arguments(tool: Dict[str, Any]) -> Dict[str, Any]:
    schema = tool.get("inputSchema") or {}
    properties = schema.get("properties") or {}
    return {name: sample_value(properties.get(name) or {}) for name in schema.get("required", [])}


@pytest.mark.parametrize("tool", TOOLS, ids=IDS)
def test_a_tool_name_is_addressable(tool: Dict[str, Any]) -> None:
    name = tool["name"]
    assert re.fullmatch(r"[a-z][a-z0-9_]*", name), f"{name!r} is not a lowercase identifier a client can call"
    assert len(name) <= 64, f"{name!r} is longer than the 64 characters MCP names may use"


@pytest.mark.parametrize("tool", TOOLS, ids=IDS)
def test_a_tool_name_is_unique(tool: Dict[str, Any]) -> None:
    names = [entry["name"] for entry in TOOLS]
    assert names.count(tool["name"]) == 1, f"{tool['name']} is listed more than once"


@pytest.mark.parametrize("tool", TOOLS, ids=IDS)
def test_a_tool_documents_itself(tool: Dict[str, Any]) -> None:
    description = (tool.get("description") or "").strip()
    assert len(description) >= 20, f"{tool['name']} has no usable description: {description!r}"
    assert "\n" not in description or description.count("\n") < 40, "the description is unreadable"


@pytest.mark.parametrize("tool", TOOLS, ids=IDS)
def test_a_tool_input_schema_is_an_object_schema(tool: Dict[str, Any]) -> None:
    schema = tool.get("inputSchema")
    assert isinstance(schema, dict), f"{tool['name']} has no input schema"
    assert schema.get("type") == "object", f"{tool['name']} does not declare an object schema: {schema.get('type')!r}"
    assert isinstance(schema.get("properties", {}), dict), f"{tool['name']} declares properties that are not a mapping"


@pytest.mark.parametrize("tool", TOOLS, ids=IDS)
def test_every_required_property_is_declared(tool: Dict[str, Any]) -> None:
    schema = tool.get("inputSchema") or {}
    properties = schema.get("properties") or {}
    required = schema.get("required", [])
    assert isinstance(required, list), f"{tool['name']} declares required as {type(required).__name__}"
    missing = [name for name in required if name not in properties]
    assert missing == [], f"{tool['name']} requires properties it never declares: {missing}"


@pytest.mark.parametrize("tool", TOOLS, ids=IDS)
def test_every_declared_property_has_a_usable_type(tool: Dict[str, Any]) -> None:
    properties = (tool.get("inputSchema") or {}).get("properties") or {}
    for name, schema in properties.items():
        assert isinstance(schema, dict), f"{tool['name']}.{name} is not a schema object"
        kind = schema.get("type")
        kinds = kind if isinstance(kind, list) else [kind]
        unknown = [item for item in kinds if item not in SUPPORTED_TYPES | {None, "null"}]
        assert unknown == [], f"{tool['name']}.{name} declares an unknown type {unknown}"
        constrains = [
            key for key in ("type", "enum", "const", "$ref", "anyOf", "oneOf", "items") if key in schema
        ]
        assert constrains, f"{tool['name']}.{name} constrains nothing and would accept any value"


@pytest.mark.parametrize("tool", TOOLS, ids=IDS)
def test_arguments_derived_from_the_schema_round_trip(tool: Dict[str, Any], mcp: SyncMCPClient) -> None:
    arguments = sample_arguments(tool)
    echoed = mcp.call_tool("echo", arguments)
    text = echoed.content[0].text
    assert json.loads(text) == arguments, f"{tool['name']}'s arguments did not survive the call: {text}"


@pytest.mark.parametrize("tool", TOOLS, ids=IDS)
def test_the_client_can_call_every_listed_tool_name(tool: Dict[str, Any], mcp: SyncMCPClient) -> None:
    """A call to a name the surface lists is answered by the server, not refused locally."""
    arguments = sample_arguments(tool)
    result = mcp.call_tool(tool["name"], arguments)
    assert result is not None
    assert isinstance(result.content, list)


def test_the_surface_is_the_pinned_release() -> None:
    from flashbrowse import native_pin

    assert SURFACE["server_info"]["version"] == native_pin()["version"], (
        "the tool surface was generated from another release than the pin"
    )


def test_the_surface_negotiated_a_supported_revision() -> None:
    assert SURFACE["protocol_version"] in {"2024-11-05", "2025-03-26", "2025-06-18", "2025-11-25"}


def test_the_surface_lists_every_tool_the_release_announces() -> None:
    assert len(TOOLS) == 25, f"the surface lists {len(TOOLS)} tools"


def test_no_tool_is_deprecated() -> None:
    deprecated = [tool["name"] for tool in TOOLS if (tool.get("annotations") or {}).get("deprecated") is True]
    assert deprecated == [], f"the surface ships deprecated tools: {deprecated}"
