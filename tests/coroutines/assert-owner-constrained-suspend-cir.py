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


def source_task(owner, name):
    # The CLR-facing Task overload shares the fixture's source name but does
    # not own its Kotlin continuation.
    links = [members.get(id(m), {}).get("generatedFrom", {}) for m in owner["methods"]]
    sources = {link["source"] for link in links if link.get("role") == "Continuation"}
    task, = (m for m in owner["methods"] if m["name"] == name and m.get("definitionKey") in sources)
    return task


for owner_name, source_bound in (
    ("OwnerSuspendSink", {"t": "tv", "scope": "type", "i": 0}),
    ("OwnerSuspendAnimalSink", {"t": "fqn", "name": "OwnerSuspendAnimal", "producerRelative": True}),
):
    owner = types[owner_name]
    task = source_task(owner, "render")
    cold = generated_from(owner, task, "Continuation")
    for method in (task, cold):
        assert method["typeParams"][0].get("constraints", []) == [], (owner_name, method["name"])
    projected_task = generated_from(owner, task, "ConstraintEntry")
    assert contracts[owner_name][projected_task["name"]]["bounds"] == {"0": [source_bound]}, owner_name

owner = types["OwnerSuspendSink"]
task = source_task(owner, "render")
cold = generated_from(owner, task, "Continuation")
assert len(cold["typeParams"]) == 2 and signature_value_type(cold["params"][0]["type"]) == {"t": "fqn", "name": "object"}, cold


def method_arg(index):
    return {"t": "tv", "scope": "method", "i": index}


# The ordinary cold slot forwards to its selected projected slot.
forward, = [n for n in objects(cold["body"]) if n.get("k") == "callInstance"]
owner_arg = {"t": "tv", "scope": "type", "i": 0}
projected_cold = generated_from(owner, cold, "ConstraintEntry")
assert forward["localMethodDefinitionSlot"] == projected_cold["localMethodDefinitionSlot"]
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
assert forward["method"] == projected_cold["name"]
assert forward.get("calleeParams", forward["sig"]) == [param["type"] for param in projected_cold["params"]]

# The projected cold slot's direct path invokes the original body in the same
# frame. Follow its MethodDef operand; the base and state names are incidental.
guard, = (n for n in projected_cold["body"] if n["k"] == "if")
branch, = guard["branches"]
direct, = (n for n in objects(branch["body"]) if n.get("k") == "callInstance")
base_body, = (m for m in owner["methods"]
              if m.get("localMethodDefinitionSlot") == direct["localMethodDefinitionSlot"])
assert not base_body["virtual"] and base_body["typeParams"] == projected_cold["typeParams"]
assert direct["recv"] == {"k": "this"} and direct["ownerType"] == forward["ownerType"]
assert direct["typeArgs"] == [method_arg(i) for i in range(len(forward["typeArgs"]))]
assert [operand(branch["body"], direct, arg) for arg in direct["args"]] == forwarded

initial, = [n for n in objects(base_body["body"])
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
assert len(initial["args"]) == 1 and operand(base_body["body"], initial, initial["args"][0])["value"] == {"a": "null"}
state_local, = [n for n in base_body["body"] if n.get("k") == "var" and n.get("init", {}).get("k") == "new"]
state = state_local["type"]
construction = state_local["init"]
assert construction["type"] == state
assert operand(base_body["body"], initial, initial["recv"]) == {
    "k": "local", "operand": {"kind": "local", "index": state_local["slot"]},
}
assert state["args"] == [owner_arg, *(method_arg(i) for i in range(4))], state
assert types[state["name"]]["base"]["name"] == "kotlin.coroutines.clr.internal.ContinuationImpl"
assert construction["args"] == [{"k": "this"}, *forwarded]

carrier = types["OwnerSuspendSink$star"]
for name in ("render", "echo"):
    source_identity = source_task(owner, name)["definitionKey"]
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
