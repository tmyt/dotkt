#!/usr/bin/env python3
"""Keep frontend declaration identity distinct from a constructed native owner's coincident signatures."""
import json
import sys
from collections import Counter


def nodes(value):
    if isinstance(value, dict):
        yield value
        for child in value.values():
            yield from nodes(child)
    elif isinstance(value, list):
        for child in value:
            yield from nodes(child)


def bare(value):
    while value.get("t") in ("oblivious", "nullable"):
        value = value["of"]
    return value


def fqn(name):
    return {"t": "fqn", "name": name}


def native_instance_calls(value):
    return (node for node in nodes(value)
            if node.get("k") in ("clrInstance", "clrGenericInstance") and "memberRef" in node)


owners = {"NativeOverloadIdentity.ISlot`1", "NativeOverloadIdentity.IReverseSlot`1"}
bir_path, cir_path = sys.argv[1:]
with open(bir_path, encoding="utf-8") as stream:
    bir = json.load(stream)
with open(cir_path, encoding="utf-8") as stream:
    cir = json.load(stream)

bir_calls = [node for node in nodes(bir) if node.get("k") == "callInstance"
             and node["target"]["ownerType"].get("name") in owners
             and node.get("method") in ("Echo", "Plain", "Optional")]
assert bir_calls, "native calls disappeared from BIR"
seen = set()
open_controls = 0
for call in bir_calls:
    signature = [bare(item) for item in call.get("shapeTypes", call.get("sig", []))]
    assert signature, call
    owner = call["target"]["ownerType"]
    if owner.get("args") == [fqn("kotlin.Int")]:
        assert signature[0] == fqn("kotlin.Int"), ("lost selected declaration", call)
        result = call.get("sty", call.get("ret"))
        if result is not None:
            assert bare(result) == fqn("kotlin.String"), ("selected result disagrees", call)
        seen.add((owner["name"], call["method"]))
    elif signature[0] == {"t": "tv", "scope": "type", "i": 0}:
        open_controls += 1
assert open_controls >= 2, "generic owner call/reference controls disappeared"
assert seen == {(owner, method) for owner in owners for method in ("Echo", "Plain", "Optional")}, seen

cir_calls = [node for node in native_instance_calls(cir) if node["memberRef"]["declaringType"].get("name") in owners
             and node["memberRef"].get("name") in ("Echo", "Plain", "Optional")]
assert cir_calls, "native operands disappeared from CIR"
closed_count = 0
for call in cir_calls:
    member = call["memberRef"]
    assert "resolvedMemberParams" not in call, ("unconsumed declaration vector", call)
    assert member["callingConvention"] == "instance", member
    if member["declaringType"].get("args") == [fqn("System.Int32")]:
        assert member["parameterTypes"][0] == fqn("System.Int32"), member
        assert member["returnType"] == fqn("System.String"), member
        assert member["genericArity"] == (0 if member["name"] == "Plain" else 1), member
        closed_count += 1
assert closed_count >= 15, ("direct, inherited, reversed or adapter operands disappeared", closed_count)

fixture = next(owner for owner in cir["types"] if owner["name"] == "NativeOverloadIdentityTests")
original = next(method for method in fixture["methods"]
                if method["name"] == "originalTwoHopCollisionKeepsTheSelectedDeclaration")
original_calls = [node for node in native_instance_calls(original) if node["memberRef"]["name"] == "Echo"]
assert len(original_calls) == 1, original_calls
assert original_calls[0]["memberRef"]["returnType"] == fqn("System.String"), original_calls
for name, target in (("nativeConstrainedPlain", "Plain"), ("nativeConstrainedEcho", "Echo")):
    method = next(method for method in cir["methods"] if method["name"] == name)
    assert method["params"][0]["type"] == fqn("object"), method
    calls = [node for node in native_instance_calls(method) if node["memberRef"]["name"] == target]
    assert len(calls) == 1, calls
    call = calls[0]
    member = call["memberRef"]
    assert member["assembly"] == "InteropProducer", member
    declaring_type = {**member["declaringType"], "assembly": "InteropProducer"}
    receiver = call["recv"]
    if receiver["k"] == "local":
        assert receiver["operand"]["kind"] == "local", receiver
        block, = (node for node in nodes(method) if node.get("k") == "valueBlock" and node.get("result") is call)
        binding, = (s for s in block["stmts"] if s.get("k") == "var" and s["slot"] == receiver["operand"]["index"])
        assert binding["type"] == declaring_type, binding
        receiver = binding["init"]
    assert receiver["k"] == "cast" and receiver["type"] == declaring_type, call
    assert receiver["e"] == {"k": "local", "operand": {"kind": "argument", "index": 0}}, call
    assert "resolvedMemberParams" not in call, call

for owner_name, member_name, minimum in (
    ("NativeOverloadIdentity.ClassSlot`1", "Echo", 3),
    ("NativeOverloadIdentity.IIndexedSlot`1", "get_Item", 2),
    ("NativeOverloadIdentity.IReverseIndexedSlot`1", "get_Item", 1),
):
    matches = [node["memberRef"] for node in native_instance_calls(cir)
               if node["memberRef"]["declaringType"].get("name") == owner_name
               and node["memberRef"].get("name") == member_name]
    assert len(matches) >= minimum, (owner_name, matches)
    for member in matches:
        assert member["parameterTypes"][0] == fqn("System.Int32"), member
        assert member["returnType"] == fqn("System.String"), member

awaiters = [node["memberRef"] for node in native_instance_calls(cir)
            if node["memberRef"]["name"] == "GetAwaiter"]
assert len(awaiters) >= 3, awaiters
assert all(member["declaringType"]["name"] == "System.Threading.Tasks.Task`1"
           and member["returnType"]["name"] == "System.Runtime.CompilerServices.TaskAwaiter`1"
           for member in awaiters), awaiters
completion_names = ("Mirror", "GenericMirror", "Defaulted")
open_owner = {"t": "tv", "scope": "type", "i": 0}


def check_completion_member(member, frame):
    assert member["declaringType"] == {
        "t": "fqn", "name": "NativeOverloadIdentity.ICompletedSlot`1", "args": [frame]
    }, member
    assert member["kind"] == "method", member
    assert member["assembly"] == "InteropProducer" and member["callingConvention"] == "instance", member
    name = member["name"]
    tail = {"Mirror": [], "GenericMirror": [{"t": "tv", "scope": "method", "i": 0}],
            "Defaulted": [fqn("System.Int32")]}[name]
    assert member["parameterTypes"] == [open_owner, *tail], member
    assert member["returnType"] == open_owner and member["genericArity"] == int(name == "GenericMirror"), member


completion_frames = Counter()
for call in native_instance_calls(cir):
    member = call["memberRef"]
    if member["name"] not in completion_names:
        continue
    frame, = member["declaringType"]["args"]
    assert "name" in frame and frame == fqn(frame["name"]), member
    check_completion_member(member, frame)
    completion_frames[member["name"], frame["name"]] += 1
assert completion_frames == {
    ("Mirror", "System.String"): 6, ("Mirror", "System.Int64"): 2,
    ("GenericMirror", "System.String"): 3, ("GenericMirror", "System.Int64"): 1,
    ("Defaulted", "System.String"): 1, ("Defaulted", "System.Int64"): 1,
}, completion_frames

# Callable reflection names the selected declaration on its open owner, not
# another invocation through a concrete owner application.
completion_definitions = Counter()
for node in nodes(cir):
    if node.get("k") != "methodDefinition" or node.get("memberRef", {}).get("name") not in completion_names:
        continue
    member = node["memberRef"]
    check_completion_member(member, open_owner)
    completion_definitions[member["name"]] += 1
assert completion_definitions == {"Mirror": 4, "GenericMirror": 1}, completion_definitions
print("native overload identities and result signatures survive owner substitution and adapters")
