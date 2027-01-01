#!/usr/bin/env python3
import json
import sys
from collections import Counter
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "roundtrip"))
from cir_operands import operand, signature_value_type


def objects(node):
    if isinstance(node, dict):
        yield node
        for value in node.values():
            yield from objects(value)
    elif isinstance(node, list):
        for value in node:
            yield from objects(value)


if len(sys.argv) != 2:
    raise SystemExit("usage: assert-inherited-protected-callable-cir.py <cir.json>")

with open(sys.argv[1], encoding="utf-8") as stream:
    root = json.load(stream)

def require_local_definition(site, owner_key="ownerType", member_key="method"):
    owner = next(type_def for type_def in root["types"] if type_def["name"] == site[owner_key]["name"])
    slot = site.get("localMethodDefinitionSlot")
    targets = [method for method in owner["methods"]
               if slot is not None and method.get("localMethodDefinitionSlot") == slot]
    if len(targets) != 1 or targets[0]["name"] != site[member_key]:
        raise SystemExit(f"operand does not select the local MethodDef of its declared owner: {site!r}")
    return targets[0]


physical_object = {"t": "fqn", "name": "object"}
closure_calls = [node for owner in root["types"] if owner.get("nestedIn")
                 for node in objects(owner.get("methods", [])) if node.get("k") == "callInstance"
                 and node.get("method") in {"echo", "select", "selectMutable"}]
if Counter(call["method"] for call in closure_calls) != Counter({"echo": 1, "select": 1, "selectMutable": 1}):
    raise SystemExit(f"callable closures lost their exact direct targets: {closure_calls!r}")
for call in closure_calls:
    require_local_definition(call)
call = next(call for call in closure_calls if call["method"] == "echo")
if (call.get("ownerType") != {"t": "fqn", "name": "ProtectedNullableCallable", "args": [{"t": "fqn", "name": "System.Int32"}]}
        or call.get("sig") != [physical_object] or call.get("ret") != physical_object
        or call.get("calleeRet") != physical_object or call.get("virtual") is not True):
    raise SystemExit(f"direct callable lost selected constructed owner/physical ABI: {call!r}")
arguments = [operand(root, call, arg) for arg in call["args"]]
if len(arguments) != 1 or arguments[0].get("k") != "cast" or arguments[0].get("type") != physical_object:
    raise SystemExit(f"nullable-generic argument was not projected to the physical object slot: {call!r}")
for call in closure_calls:
    if call["method"] == "echo":
        continue
    if (call.get("ownerType") != {"t": "fqn", "name": "ProtectedErasedOverloadCallable"}
            or call.get("sig") != [{"t": "fqn", "name": "System.Object"}]
            or call.get("ret") != {"t": "fqn", "name": "System.Int32"}
            or call.get("calleeRet") != call["ret"] or call.get("virtual") is not True):
        raise SystemExit(f"overloaded callable lost selected physical declaration: {call!r}")

public_calls = [
    node
    for owner in root.get("types", []) if owner.get("name") != "PublicNullableCallable"
    for node in objects(owner.get("methods", []))
    if node.get("k") == "callInstance" and node.get("method") == "echoPublic"
]
if len(public_calls) != 1:
    raise SystemExit(f"found {len(public_calls)} inherited public calls, expected 1")
public_call = public_calls[0]
expected_public_owner = {
    "t": "fqn",
    "name": "PublicNullableCallable",
    "args": [{"t": "fqn", "name": "System.Int32"}],
}
if public_call.get("ownerType") != expected_public_owner or public_call.get("sig") != [physical_object]:
    raise SystemExit(f"inherited public call disagrees with its local MethodDef owner/ABI: {public_call!r}")
public_target = require_local_definition(public_call)
public_owner = next(owner for owner in root["types"] if owner.get("name") == "PublicNullableCallable")
carrier_bridges = [(method, slot) for method in public_owner["methods"]
                   for slot in method.get("clrInterfaceImpls", [])
                   if slot.get("owner") == {"t": "fqn", "name": "PublicNullableCallable$star"}]
if len(carrier_bridges) != 1:
    raise SystemExit(f"public member lost its exact carrier slot: {carrier_bridges!r}")
bridge, carrier_slot = carrier_bridges[0]
carrier_target = require_local_definition(carrier_slot, "owner", "member")
carrier_params = [param["type"] for param in carrier_target["params"]]
# MethodImpl signatures must keep the selected declaration's optional
# modifiers even though the underlying value slot is still object.
if (carrier_slot["params"] != carrier_params
        or [param["type"] for param in bridge["params"]] != carrier_params
        or carrier_slot["ret"] != carrier_target["ret"] or bridge["ret"] != carrier_target["ret"]
        or [signature_value_type(param) for param in carrier_params] != [physical_object]
        or signature_value_type(carrier_target["ret"]) != physical_object):
    raise SystemExit(f"carrier MethodImpl disagrees with its selected declaration or object ABI: {carrier_slot!r}")
bridge_calls = [node for node in objects(bridge["body"])
                if node.get("k") == "callInstance" and node.get("method") == "echoPublic"]
if len(bridge_calls) != 1 or bridge_calls[0].get("ownerType") != {
        "t": "fqn", "name": "PublicNullableCallable", "args": [{"t": "tv", "scope": "type", "i": 0}]
} or bridge_calls[0].get("sig") != [physical_object]:
    raise SystemExit(f"public carrier bridge lost its selected declaration: {bridge_calls!r}")
if require_local_definition(bridge_calls[0]) is not public_target:
    raise SystemExit(f"public carrier bridge does not forward to the inherited call's target: {bridge_calls[0]!r}")

print("inherited callable references use their local base MethodDef owner and physical ABI")
