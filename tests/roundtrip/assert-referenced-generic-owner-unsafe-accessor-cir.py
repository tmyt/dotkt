#!/usr/bin/env python3
from carrier_inspection import metadata_attribute
import json
import sys
from cir_operands import result_value
from collections import Counter
from carrier_inspection import type_payloads, member_payloads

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
referenced_storage = {**storage, "assembly": "System.Runtime"}
base_name = "roundtrip.protectedgenericowner.ReferencedProtectedGenericOwnerBase`2"
calls = [node for node in objects(root) if node.get("k") == "callInstance"
         and node.get("ownerType", {}).get("name") == base_name]
assert Counter(call["method"] for call in calls) == Counter({"snapshot": 2, "openSnapshot": 1})
assert Counter(tuple(arg["name"] for arg in call["ownerType"]["args"]) for call in calls) == Counter({
    ("System.String", "System.String"): 2, ("System.Int32", "object"): 1})
for call in calls:
    assert call["sig"] == [referenced_storage] and call["ret"] == storage and len(call["args"]) == 1
    assert call["virtual"] == (call["method"] == "openSnapshot")
    assert call["ownerType"]["assembly"] == "RoundtripProducer"
    declaring_type = {key: value for key, value in call["ownerType"].items() if key != "assembly"}
    assert call["memberRef"] == {"kind": "method", "assembly": "RoundtripProducer",
        "declaringType": declaring_type, "name": call["method"], "genericArity": 0,
        "returnType": referenced_storage, "callingConvention": "instance", "parameterTypes": [referenced_storage]}
    concrete = {"t": "array", "elem": call["ownerType"]["args"][1]}
    assert any(node.get("k") == "cast" and node.get("type") == concrete and result_value(node["e"]) is call
               for node in objects(root))
assert not any(owner.get("name", "").startswith("dotkt$unsafe$holder$") for owner in root["types"])

def facts(declaration, name):
    if name == "representation":
        return [decoded_types[id(declaration)]] if id(declaration) in decoded_types else []
    return [metadata_attribute(attr, declaration)
            for attr in declaration.get("attrs", [])
            if attr.get("attr", {}).get("name") == "DotKt.Runtime.CompilerServices." + name + "Attribute"]

source_owner = "roundtrip.protectedgenericowner.ReferencedProtectedGenericOwnerBase"
source = next(item for item in producer["types"] if item["name"] == source_owner)
assert source["typeParams"] == [
    {"name": "T", "constraints": [{"t": "tv", "scope": "type", "i": 1}]}, {"name": "$nullable0"}]
original = next(method for method in source["methods"] if method["name"] == "snapshot")
assert original["ret"] == storage and [param["type"] for param in original["params"]] == [storage]
assert original["vis"] == "protected" and not member_payloads(source, sys.argv[3], methods=[original]).get(id(original), {}).get("visibility")
identity = facts(original, "KotlinDeclarationIdentity")[0]["id"]
carrier = next(item for item in producer["types"]
               if any(fact.get("name") == source_owner for fact in facts(item, "representation")))
members = member_payloads(carrier, sys.argv[3])
slot = next(method for method in carrier["methods"]
            if members.get(id(method), {}).get("origin") == {"sourceDeclaration": identity, "name": "snapshot"})
assert slot["vis"] == "public" and slot["ret"] == {"t": "fqn", "name": "System.Object"}
assert [p["type"] for p in slot["params"]] == [storage]
selected, = [node for node in objects(root) if node.get("k") == "callInstance"
             and node.get("ownerType", {}).get("name") == carrier["name"] and node.get("method") == slot["name"]]
assert selected["sig"] == [referenced_storage] and selected["ret"] == slot["ret"]
assert selected["memberRef"]["assembly"] == "RoundtripProducer"
assert selected["memberRef"]["declaringType"] == {"t": "fqn", "name": carrier["name"]}
assert selected["memberRef"]["parameterTypes"] == [referenced_storage]
assert selected["memberRef"]["returnType"] == slot["ret"]
assert any(node.get("k") == "cast" and node.get("type") == {"t": "array", "elem": {"t": "fqn", "name": "System.String"}}
           and result_value(node["e"]) is selected for node in objects(root))
print("referenced family direct/open/callable/value paths retain exact ABI, full owner frames and array projections")
