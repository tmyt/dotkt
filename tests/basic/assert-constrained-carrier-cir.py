#!/usr/bin/env python3
"""Verify source-bound metadata and direct physical forwarding independently."""
from carrier_inspection import fixture_contracts, member_payloads_in_owners
import json
import sys


def objects(node):
    if isinstance(node, dict):
        yield node
        for child in node.values():
            yield from objects(child)
    elif isinstance(node, list):
        for child in node:
            yield from objects(child)


with open(sys.argv[1], encoding="utf-8") as stream:
    cir = json.load(stream)
with open(sys.argv[2], encoding="utf-8") as stream:
    bir = json.load(stream)
owner = next(t for t in cir["types"] if t["name"] == "OwnerBoundSink")
carrier = next(t for t in cir["types"] if t["name"] == "OwnerBoundSink$star")
source_owner = next(t for t in bir["types"] if t["name"] == "OwnerBoundSink")
members = fixture_contracts(sys.argv[1], "DotKt.Tests.Basic.dll", owner["name"])[owner["name"]]
metadata = member_payloads_in_owners((owner, carrier))


def method_arg(i):
    return {"t": "tv", "scope": "method", "i": i}


def projected_entry(declaring, source):
    entry, = (m for m in declaring["methods"] if metadata.get(id(m), {}).get("generatedFrom") ==
              {"role": "ConstraintEntry", "source": source["definitionKey"]})
    return entry


def check_bridge(slot, target, type_args, virtual):
    bridge, = (m for m in owner["methods"] if any(
        edge.get("localMethodDefinitionSlot") == slot["localMethodDefinitionSlot"]
        for edge in m.get("clrInterfaceImpls", [])))
    assert bridge["vis"] == "private" and slot["typeParams"] == bridge["typeParams"], slot["name"]
    call, = (n for n in objects(bridge["body"]) if n.get("k") == "callInstance")
    assert call["localMethodDefinitionSlot"] == target["localMethodDefinitionSlot"], call
    assert call["recv"] == {"k": "this"} and call.get("virtual", False) == virtual, call
    assert call["typeArgs"] == type_args, call
    return bridge


for name in ("render", "echo", "withCallback", "transitive", "update", "fail", "record"):
    original, = (m for m in source_owner["methods"] if m["name"] == name)
    source, = (m for m in owner["methods"] if m["name"] == name)
    payload = members[name]
    expected = {str(i): p["constraints"] for i, p in enumerate(original["typeParams"])
                if isinstance(p, dict) and "constraints" in p}
    assert payload["bounds"] == expected, (name, payload, expected)
    slot, = (m for m in carrier["methods"]
             if metadata.get(id(m), {}).get("projection") == source["definitionKey"])
    projected = projected_entry(owner, source)
    projected_slot = projected_entry(carrier, slot)
    primary = [method_arg(i) for i in range(len(source["typeParams"]))]
    if name == "transitive":
        # R : S, S : T needs the additional projected frame. The ordinary
        # bridge keeps R and S, then their storage rows, and supplies separate
        # nominal, material and storage upper proofs. The storage proofs
        # must use the storage rows, not the nominal rows that precede them.
        r, s, storage_r, storage_s = primary
        obj = {"t": "fqn", "name": "System.Object"}
        ordinary_args = [*primary, r, s, obj, obj, s, s, s, s, storage_r, storage_s]
        bridge = check_bridge(slot, projected, ordinary_args, virtual=False)
    else:
        bridge = check_bridge(slot, source, primary, virtual=name == "render")
    projected_bridge = check_bridge(projected_slot, projected,
                                    [method_arg(i) for i in range(len(projected["typeParams"]))],
                                    virtual=name == "render")
    for declaration in (source, bridge, slot, projected, projected_bridge, projected_slot):
        assert not any(n.get("t") == "tv" and n.get("scope") == "type"
                       for n in objects(declaration["typeParams"])), name
assert not any("_ownerConstraintDispatchBounds" in node or "_foreignDeclarationSignature" in node
               for node in objects(cir))
print("source constraint metadata and direct carrier dispatch are exact")
