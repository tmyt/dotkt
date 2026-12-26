#!/usr/bin/env python3
"""A source/native shared implementation forwards to its selected physical declaration, not itself."""
from carrier_inspection import callable_records
import json
import sys


def nodes(value):
    if isinstance(value, dict):
        yield value
        for child in value.values():
            yield from nodes(child)
    elif isinstance(value, list):
        for child in value:
            yield from nodes(child)


root = json.load(open(sys.argv[1], encoding="utf-8"))
owner = next(item for item in root["types"] if item["name"] == "roundtriptests.parameterslots.SharedReceiver")
implementation = next(method for method in owner["methods"] if method["name"] == "Accept" and method["vis"] == "public")
assert all("name" not in fact for fact in callable_records(implementation)), "A matching MethodDef name is not a source override"
assert implementation["vis"] == "public" and implementation["virtual"]
physical = [parameter["type"] for parameter in implementation["params"]]
assert physical == [{"t": "fqn", "name": "roundtrip.genericvalueinterop.Box`2", "assembly": "RoundtripProducer", "args": [
    {"t": "fqn", "name": "System.String"}, {"t": "fqn", "name": "System.String"}]}]
bridges = [method for method in owner["methods"] if method.get("clrInterfaceImpls")]
assert len(bridges) == 1
bridge = bridges[0]
assert bridge["vis"] == "private" and bridge["virtual"]
assert [p["type"] for p in bridge["params"]] == [
    {"t": "fqn", "name": "roundtrip.genericvalueinterop.Box$star", "assembly": "RoundtripProducer"}]
call, = [item for item in nodes(bridge["body"]) if item.get("k") == "callInstance"]
# Source identity has already been consumed by binding. The final call must select this unique physical
# declaration, not the separately named bridge or the inherited carrier-signature overload.
assert call["ownerType"] == {"t": "fqn", "name": owner["name"]}
assert call["method"] == implementation["name"] and call["method"] != bridge["name"]
assert call["sig"] == call["calleeParams"] == physical
assert call["args"] == [{"k": "cast", "type": physical[0],
                        "e": {"k": "local", "operand": {"kind": "argument", "index": 0}}}]
assert call["ret"] == call["dynRet"] == implementation["ret"]
assert all("_physicalDeclarationSignature" not in item for item in nodes(root))
print("shared source/native slot forwards to the exact selected implementation with its checked argument")
