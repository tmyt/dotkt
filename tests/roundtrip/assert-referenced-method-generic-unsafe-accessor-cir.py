#!/usr/bin/env python3
import json
from pathlib import Path
import sys
from carrier_inspection import callable_records, fixture_member_ref
from cir_operands import signature_value_type

def objects(node):
    if isinstance(node, dict):
        yield node
        for value in node.values():
            yield from objects(value)
    elif isinstance(node, list):
        for value in node:
            yield from objects(value)

with open(sys.argv[1], encoding="utf-8") as stream:
    root = json.load(stream)
with open(sys.argv[2], encoding="utf-8") as stream:
    producer = json.load(stream)
source, = [owner for owner in producer["types"]
           if owner["name"] == "roundtrip.protectedmethodgeneric.ReferencedProtectedMethodGenericBase"]
target, = [method for method in source["methods"] if method["name"] == "snapshot"]
# Array<T?> contributes an array-component operand in addition to the scalar
# nullable view. Check the producer's ordered frame before checking its use.
record, = callable_records(target)
frame = record["nullableFrame"]
assert frame["sourceArity"] == 1 and frame["nullable"] == frame["nullableElement"] == [0]
assert frame["storage"] == frame["nullableStorage"] == [] and frame["order"] == [0, 1, 2]
arity = len(frame["order"])
assert len(target["typeParams"]) == arity
assert target["typeParams"][0]["constraints"] == [{"t": "tv", "scope": "method", "i": 1}]
closure, = [owner for owner in root["types"] if owner.get("nestedIn") == "ReferencedProtectedMethodGenericText"]
base = {"t": "fqn", "name": "roundtrip.protectedmethodgeneric.ReferencedProtectedMethodGenericBase"}
# CIR names the platform System.Array in its defining assembly, as the memberRef wire does.
storage = {"t": "fqn", "name": "System.Array", "assembly": "System.Runtime"}
assert target["ret"] == storage
assert [signature_value_type(param["type"]) for param in target["params"]] == [storage]
string = {"t": "fqn", "name": "System.String"}
call, = [node for node in objects(closure["methods"]) if node.get("k") == "callInstance"
         and node.get("method") == "snapshot"]
assert call["ownerType"] == {**base, "assembly": "RoundtripProducer"}
assert call["typeArgs"] == [string] * arity
assert list(map(signature_value_type, call["sig"])) == [storage]
assert len(call["args"]) == 1 and call["virtual"] is False
member = call["memberRef"]
assert member == fixture_member_ref(Path(sys.argv[2]).parent.parent / "RoundtripProducer.dll",
                                    source["name"], target["name"])
assert member["genericArity"] == arity and member["returnType"] == storage
assert any(node.get("k") == "cast" and node.get("type") == {"t": "array", "elem": string}
           and node.get("e") is call for node in objects(closure["methods"]))
assert not any(method.get("extern") and method.get("name", "").startswith("dotkt$unsafe$")
               for method in closure["methods"])
print("referenced direct method-generic family call retains exact member, full frame and array projection")
