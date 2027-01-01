#!/usr/bin/env python3
"""Check suspend source constraints, carrier identity, and cold-entry frame ownership."""
import json
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "roundtrip"))
from carrier_inspection import fixture_contracts, fixture_member_ref, member_payloads_in_owners
from cir_operands import operand, signature_value_type


def objects(node):
    if isinstance(node, dict):
        yield node
        for child in node.values():
            yield from objects(child)
    elif isinstance(node, list):
        for child in node:
            yield from objects(child)


if len(sys.argv) != 4:
    raise SystemExit("usage: assert-owner-constrained-suspend-cir.py <cir.json> <metadata-inspector.dll> <runtime-stdlib.dll>")

with open(sys.argv[1], encoding="utf-8") as stream:
    root = json.load(stream)
    types = {t["name"]: t for t in root["types"]}

members = member_payloads_in_owners(types.values(), sys.argv[2])
contracts = fixture_contracts(sys.argv[1], "DotKt.Tests.Coroutines.dll",
                              "OwnerSuspendSink", "OwnerSuspendAnimalSink", inspector=sys.argv[2])

assert not any("_ownerConstraintDispatchBounds" in node for node in objects(list(types.values())))


def generated_from(owner, source, role):
    generated, = (m for m in owner["methods"] if members.get(id(m), {}).get("generatedFrom") ==
                  {"role": role, "source": source["definitionKey"]})
    return generated


for owner_name, source_bound in (
    ("OwnerSuspendSink", {"t": "tv", "scope": "type", "i": 0}),
    ("OwnerSuspendAnimalSink", {"t": "fqn", "name": "OwnerSuspendAnimal", "producerRelative": True}),
):
    owner = types[owner_name]
    task, = (m for m in owner["methods"] if m["name"] == "render")
    cold = generated_from(owner, task, "Continuation")
    for method in (task, cold):
        assert method["typeParams"][0].get("constraints", []) == [], (owner_name, method["name"])
    assert contracts[owner_name]["render"]["bounds"] == {"0": [source_bound]}, owner_name

owner = types["OwnerSuspendSink"]
task, = (m for m in owner["methods"] if m["name"] == "render")
cold = generated_from(owner, task, "Continuation")
assert len(cold["typeParams"]) == 2 and signature_value_type(cold["params"][0]["type"]) == {"t": "fqn", "name": "object"}, cold


def method_arg(index):
    return {"t": "tv", "scope": "method", "i": index}


# The ordinary cold slot forwards to the selected projected implementation.
# Verify both frame edges; the generated state's incidental name is not an ABI.
forward, = [n for n in objects(cold["body"]) if n.get("k") == "callInstance"]
owner_arg = {"t": "tv", "scope": "type", "i": 0}
implementation = generated_from(owner, cold, "ConstraintEntry")
assert forward["localMethodDefinitionSlot"] == implementation["localMethodDefinitionSlot"]
assert forward["virtual"] and forward["recv"] == {"k": "this"}
assert forward["ownerType"] == {"t": "fqn", "name": owner["name"], "args": [owner_arg]}
obj = {"t": "fqn", "name": "System.Object"}
nominal, storage = method_arg(0), method_arg(1)
# Ordinary nominal/storage and the material and reference choices are
# followed by independent nominal, material and storage upper proofs.
assert forward["typeArgs"] == [nominal, storage, nominal, obj, nominal, nominal, storage], forward
forwarded = [operand(cold["body"], forward, arg) for arg in forward["args"]]
assert forwarded == [{"k": "local", "operand": {"kind": "argument", "index": i}}
                     for i, _ in enumerate(cold["params"])]
assert forward["method"] == implementation["name"]
assert forward.get("calleeParams", forward["sig"]) == [param["type"] for param in implementation["params"]]
initial, = [n for n in objects(implementation["body"])
            if n.get("k") == "callInstance" and n["method"] == "invokeSuspendInitial"]
base = "kotlin.coroutines.clr.internal.BaseContinuationImpl"
selected = initial["memberRef"]
assert selected == fixture_member_ref(sys.argv[3], base, "invokeSuspendInitial", inspector=sys.argv[2])
assert {**selected, "parameterTypes": [signature_value_type(slot) for slot in selected["parameterTypes"]]} == {
    "kind": "method", "assembly": "DotKt.Stdlib", "declaringType": {"t": "fqn", "name": base},
    "name": "invokeSuspendInitial", "genericArity": 0, "callingConvention": "instance",
    "parameterTypes": [obj], "returnType": obj,
}
assert not initial.get("virtual", False)
assert len(initial["args"]) == 1 and operand(implementation["body"], initial, initial["args"][0])["value"] == {"a": "null"}
state_local, = [n for n in implementation["body"] if n.get("k") == "var" and n.get("init", {}).get("k") == "new"]
state = state_local["type"]
construction = state_local["init"]
assert construction["type"] == state
assert operand(implementation["body"], initial, initial["recv"]) == {
    "k": "local", "operand": {"kind": "local", "index": state_local["slot"]},
}
assert state["args"] == [owner_arg, *(method_arg(i) for i in range(4))], state
assert types[state["name"]]["base"]["name"] == "kotlin.coroutines.clr.internal.ContinuationImpl"
assert construction["args"] == [{"k": "this"}, *forwarded]

carrier = types["OwnerSuspendSink$star"]
for name in ("render", "echo"):
    source_identity = next(m for m in owner["methods"] if m["name"] == name)["definitionKey"]
    task_slots = [m for m in carrier["methods"] if members.get(id(m), {}).get("projection") == source_identity]
    assert len(task_slots) == 1, (name, task_slots)
    task = task_slots[0]
    cold = generated_from(carrier, task, "Continuation")
    assert task["typeParams"] == cold["typeParams"], name
    assert len(cold["params"]) == len(task["params"]) + 1, name
    logical_result = members[id(task)]["suspendResult"]
    assert logical_result == ({"t": "fqn", "name": "kotlin.String"} if name == "render"
                              else {"t": "tv", "scope": "method", "i": 0}), logical_result

print("owner-constrained suspend metadata, physical bounds and construction frames are exact")
