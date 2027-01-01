#!/usr/bin/env python3
"""Assert that #619 instantiates an intrinsic closure in its enclosing owner's frame exactly once."""

import json
import sys


def objects(node):
    if isinstance(node, dict):
        yield node
        for value in node.values():
            yield from objects(value)
    elif isinstance(node, list):
        for value in node:
            yield from objects(value)


if len(sys.argv) != 2:
    raise SystemExit(
        "usage: assert-materialized-constructed-frame-cir.py "
        "<MaterializedLambdaCaptureTests.cir.json>"
    )

with open(sys.argv[1], encoding="utf-8") as stream:
    root = json.load(stream)

def one(items, description):
    matches = list(items)
    if len(matches) != 1:
        raise SystemExit(f"CIR: found {len(matches)} {description}, expected 1")
    return matches[0]


def binders(declaration, scope):
    count = len(declaration.get("capturedTypeParams", [])) + len(declaration.get("typeParams", []))
    return [{"t": "tv", "scope": scope, "i": i} for i in range(count)]


def selected_call(body, methods):
    call = one((node for node in objects(body)
                if node.get("k") in ("callInstance", "callStatic")
                and node.get("localMethodDefinitionSlot") in methods), "calls to the selected owner")
    return call, methods[call["localMethodDefinitionSlot"]]


def selected_machine(entry, nested):
    allocation = one((node for node in objects(entry["body"])
                      if node.get("k") == "new" and node["type"].get("name") in nested),
                     f"state machine allocations in {entry['name']}")
    return allocation["type"].get("args", []), nested[allocation["type"]["name"]]


owner_t = {"t": "tv", "scope": "type", "i": 0}
constructed_box = {
    "t": "fqn",
    "name": "MaterializedConstructedBox",
    "args": [
        {"t": "fqn", "name": "System.Object"}
    ],
}
# The box stores the tag in an erased scalar field. Its two declared binders
# take the erased list argument and the owner parameter, not its storage slot.
mixed_box = {
    "t": "fqn",
    "name": "MaterializedMixedBox",
    "args": [
        {"t": "fqn", "name": "System.Object"},
        owner_t,
    ],
}

for owner_name, method_name, box_name, expected in (
    ("MaterializedConstructedOwner", "awaitList", "MaterializedConstructedBox", constructed_box),
    ("MaterializedMixedOwner", "awaitTaggedList", "MaterializedMixedBox", mixed_box),
):
    owner = one((item for item in root["types"] if item.get("name") == owner_name), owner_name)
    bridge = one((method for method in owner["methods"] if method["name"] == method_name), method_name)
    methods = {method["localMethodDefinitionSlot"]: method for method in owner["methods"]
               if "localMethodDefinitionSlot" in method}
    nested = {item["name"]: item for item in root["types"] if item.get("nestedIn") == owner_name}

    _, entry = selected_call(bridge["body"], methods)
    arguments, entry_machine = selected_machine(entry, nested)
    owner_frame = binders(owner, "type")
    if (owner_frame != [owner_t] or arguments != owner_frame or entry_machine.get("typeParams")
            or len(entry_machine.get("capturedTypeParams", [])) != len(owner_frame)):
        raise SystemExit(f"CIR: {method_name} cold entry does not capture its owner frame: {arguments!r}")

    # The body-only storage demand is carried by the private static body,
    # not by the owner TypeDef or the authored suspend entry's machine.
    call, body = selected_call(entry_machine["methods"], methods)
    arguments, state_machine = selected_machine(body, nested)
    body_frame = binders(body, "method")
    if (body.get("static") is not True or body.get("vis") != "private"
            or call.get("typeArgs") != [*owner_frame, {"t": "fqn", "name": "object"}]
            or len(body_frame) != len(call["typeArgs"]) or arguments != body_frame
            or state_machine.get("capturedTypeParams") or len(state_machine.get("typeParams", [])) != len(body_frame)):
        raise SystemExit(f"CIR: {method_name} private body did not keep its ordered owner and storage operands")

    constructions = [
        item
        for item in objects(state_machine.get("methods", []))
        if item.get("k") == "new"
        and isinstance(item.get("type"), dict)
        and item["type"].get("name") == box_name
    ]
    if len(constructions) != 1:
        raise SystemExit(
            f"CIR: found {len(constructions)} {box_name} constructions in {state_machine['name']}, "
            "expected 1"
        )
    if constructions[0].get("type") != expected:
        raise SystemExit(
            f"CIR: {box_name} has the wrong enclosing-owner specialization: "
            f"{constructions[0].get('type')!r}"
        )

print("materialized constructed intrinsic frame OK")
