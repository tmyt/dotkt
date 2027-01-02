#!/usr/bin/env python3
import json
import sys
from pathlib import Path
from cir_operands import result_value, signature_value_type
from collections import Counter
from carrier_inspection import type_payloads, member_payloads, fixture_member_ref

def objects(node):
    if isinstance(node, dict):
        yield node
        for value in node.values():
            yield from objects(value)
    elif isinstance(node, list):
        for value in node:
            yield from objects(value)

with open(sys.argv[1], encoding="utf-8") as stream:
    producer = json.load(stream)
with open(sys.argv[2], encoding="utf-8") as stream:
    root = json.load(stream)
decoded_types = type_payloads(producer["types"], sys.argv[3])
# CIR names the platform System.Array in its defining assembly, as the memberRef wire does.
storage = {"t": "fqn", "name": "System.Array", "assembly": "System.Runtime"}
image = Path(sys.argv[1]).parent.parent / "RoundtripProducer.dll"

def check_array_call(call, owner):
    # Check storage on the value path, but all modifiers on the selected MethodDef.
    assert list(map(signature_value_type, call["sig"])) == [storage]
    reference = fixture_member_ref(image, owner, call["method"], sys.argv[3])
    if "args" in call["ownerType"]:
        reference["declaringType"]["args"] = call["ownerType"]["args"]
    assert call["memberRef"] == reference
    assert call["sig"] == reference["parameterTypes"] and call["ret"] == reference["returnType"]


base_name = "roundtrip.protectedgenericowner.ReferencedProtectedGenericOwnerBase`2"
calls = [node for node in objects(root) if node.get("k") == "callInstance"
         and node.get("ownerType", {}).get("name") == base_name]
assert Counter(call["method"] for call in calls) == Counter({"snapshot": 2, "openSnapshot": 1})
assert Counter(tuple(arg["name"] for arg in call["ownerType"]["args"]) for call in calls) == Counter({
    ("System.String", "System.String"): 2, ("System.Int32", "object"): 1})
for call in calls:
    check_array_call(call, base_name)
    assert call["ret"] == storage and len(call["args"]) == 1
    assert call["virtual"] == (call["method"] == "openSnapshot")
    assert call["ownerType"]["assembly"] == "RoundtripProducer"
    concrete = {"t": "array", "elem": call["ownerType"]["args"][1]}
    assert any(node.get("k") == "cast" and node.get("type") == concrete and result_value(node["e"]) is call
               for node in objects(root))
assert not any(owner.get("name", "").startswith("dotkt$unsafe$holder$") for owner in root["types"])

def facts(declaration, name):
    if name == "representation":
        return [decoded_types[id(declaration)]] if id(declaration) in decoded_types else []
    raise AssertionError(name)

source_owner = "roundtrip.protectedgenericowner.ReferencedProtectedGenericOwnerBase"
source = next(item for item in producer["types"] if item["name"] == source_owner)
assert [{k: v for k, v in row.items() if k != "attrs"} for row in source["typeParams"]] == [
    {"name": "T", "constraints": [{"t": "tv", "scope": "type", "i": 1}]}, {"name": "$nullable0"}]
original = next(method for method in source["methods"] if method["name"] == "snapshot")
assert original["ret"] == storage and [signature_value_type(param["type"]) for param in original["params"]] == [storage]
assert original["vis"] == "protected" and not member_payloads(source, sys.argv[3], methods=[original]).get(id(original), {}).get("visibility")
identity = original["definitionKey"]
carrier = next(item for item in producer["types"]
               if any(fact.get("name") == source_owner for fact in facts(item, "representation")))
members = member_payloads(carrier, sys.argv[3])
slot = next(method for method in carrier["methods"]
            if members.get(id(method), {}).get("projection") == identity)
assert slot["vis"] == "public" and slot["ret"] == {"t": "fqn", "name": "System.Object"}
assert [signature_value_type(p["type"]) for p in slot["params"]] == [storage]
selected, = [node for node in objects(root) if node.get("k") == "callInstance"
             and node.get("ownerType", {}).get("name") == carrier["name"] and node.get("method") == slot["name"]]
check_array_call(selected, carrier["name"])
assert selected["ret"] == slot["ret"]
assert any(node.get("k") == "cast" and node.get("type") == {"t": "array", "elem": {"t": "fqn", "name": "System.String"}}
           and result_value(node["e"]) is selected for node in objects(root))
print("referenced family direct/open/callable/value paths retain exact ABI, full owner frames and array projections")
