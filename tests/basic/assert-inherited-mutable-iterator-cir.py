#!/usr/bin/env python3
"""Pin source-selected inherited slots across a local/reference carrier boundary."""
import json
import os
import subprocess
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "roundtrip"))
from carrier_inspection import fixture_member_ref
from cir_operands import signature_value_type


def nodes(value):
    if isinstance(value, dict):
        yield value
        for child in value.values():
            yield from nodes(child)
    elif isinstance(value, list):
        for child in value:
            yield from nodes(child)


with open(sys.argv[1], encoding="utf-8") as stream:
    bir = json.load(stream)
with open(sys.argv[2], encoding="utf-8") as stream:
    cir = json.load(stream)
source = next(method for method in bir["methods"] if method["name"] == "verifyInheritedIteratorOperations")
lowered = next(method for method in cir["methods"] if method["name"] == source["name"])
source_calls = [node["target"] for node in nodes(source["body"])
                if node.get("k") == "callInstance" and node.get("method") == "contains"]
assert len(source_calls) == 2


def contains_row(owner):
    return subprocess.check_output(["dotnet", os.environ["METADATA_INSPECTOR_DLL"], "--fixture-method",
                                    sys.argv[3], owner, "contains"], text=True).strip()


# The stdlib reference TypeDef has one generic parameter. Compare the
# frontend's selected operand to that exact PE row, not to a logical name.
implementation = contains_row("kotlin.collections.AbstractCollection`1")
contract = contains_row("kotlin.collections.Collection`1")
for target in source_calls:
    # The selected implementation is not an override edge to itself.
    assert target["ownerType"]["name"] == "kotlin.collections.AbstractCollection"
    assert target["declarationId"] == implementation
    assert any(edge["owner"]["name"] == "kotlin.collections.Collection"
               and edge["declarationId"] == contract for edge in target["overrides"])
calls = [node for node in nodes(lowered["body"])
         if node.get("k") == "callStatic" and node.get("method") == "viewContains"]
assert len(calls) == 2
dispatcher = "kotlin.collections.ClrCollectionDefaultsKt"
declaration = fixture_member_ref(sys.argv[4], dispatcher, "viewContains")
operands = [{"t": "fqn", "name": name}
            for name in ("System.Object", "System.Object", "System.Int32", "System.Object", "System.Object")]
for call in calls:
    selected = call["memberRef"]
    assert selected == declaration
    assert selected["assembly"] == "DotKt.Stdlib"
    assert selected["declaringType"] == {"t": "fqn", "name": dispatcher}
    assert selected["name"] == call["method"] and selected["genericArity"] == 1
    assert selected["callingConvention"] == "static"
    assert [signature_value_type(slot) for slot in selected["parameterTypes"]] == call["sig"] == operands
    assert selected["returnType"] == {"t": "fqn", "name": "System.Boolean"}
    assert call["owner"] == selected["declaringType"]
    assert call["typeArgs"] == [{"t": "tv", "scope": "method", "i": 0}]
    assert call["args"][1] == {"k": "classRef", "type": {
        "t": "fqn", "name": "System.Collections.Generic.IReadOnlyCollection`1", "args": call["typeArgs"],
        "assembly": "System.Runtime"}}
    assert call["args"][2]["value"] == {"a": "i32", "value": 0}
    assert call["args"][4] == {"k": "classRef", "type": call["typeArgs"][0]}
    assert not any(node.get("t") == "tv" and node.get("scope") == "type" for node in nodes(call["sig"]))
    assert not any(node.get("t") == "tv" and node.get("scope") == "type" for node in nodes(call["args"]))
print("Inherited source query binds its typed dispatcher with caller-framed view and element witnesses")
