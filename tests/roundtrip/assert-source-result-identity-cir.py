#!/usr/bin/env python3
"""Caller-frame results and source collection classifiers survive the ordinary-value carrier projection."""
import base64
import json
import sys
from carrier_inspection import executable_payload, type_payloads, member_payloads


def nodes(value):
    if isinstance(value, dict):
        yield value
        for child in value.values():
            yield from nodes(child)
    elif isinstance(value, list):
        for child in value:
            yield from nodes(child)


body_keys = {}


def facts(declaration, name):
    if name == "representation":
        return [decoded_types[id(declaration)]] if id(declaration) in decoded_types else []
    return [executable_payload(attr, sys.argv[5], body_keys) for attr in declaration.get("attrs", [])
            if attr.get("attr", {}).get("name") == "DotKt.Runtime.CompilerServices." + name + "Attribute"]


producer, consumer, iterable_producer, iterable = [json.load(open(path, encoding="utf-8")) for path in sys.argv[1:5]]
decoded_types = type_payloads([node for document in (producer, consumer, iterable_producer, iterable)
                             for node in document["types"]], sys.argv[5])
base_name = "roundtrip.innerresults.ResultOuter.Base"
base = next(item for item in producer["types"] if item["name"] == base_name)
carrier = next(item for item in producer["types"]
               if any(fact.get("name") == base_name for fact in facts(item, "representation")))
members = member_payloads(carrier, sys.argv[5])
cell = next(item for item in producer["types"]
            if any(fact.get("name") == "roundtrip.innerresults.ResultCell" for fact in facts(item, "representation")))


def tv(index, scope="type"):
    return {"t": "tv", "scope": scope, "i": index}


def kotlin_entry(source, definition):
    if "definitionKey" not in definition:
        # The CLR-facing entry forwards to a selected Kotlin declaration.
        call, = (node for node in nodes(definition["body"]) if node.get("k") == "callInstance")
        arity = len(source.get("capturedTypeParams", [])) + len(source["typeParams"])
        assert call["ownerType"] == {"t": "fqn", "name": source["name"], "args": [tv(i) for i in range(arity)]}
        definition, = (m for m in source["methods"]
                       if m.get("localMethodDefinitionSlot") == call["localMethodDefinitionSlot"])
    return definition


def projected_getter(source, projection, entries, name):
    prop, = (p for p in source["properties"] if p["name"] == name)
    definition, = (m for m in source["methods"] if m.get("localMethodDefinitionSlot") == prop["getSlot"])
    definition = kotlin_entry(source, definition)
    getter, = (m for m in projection["methods"] if entries.get(id(m), {}).get("projection") == definition["definitionKey"])
    return getter


source_cell = next(item for item in producer["types"] if item["name"] == "roundtrip.innerresults.ResultCell")
cell_getter = projected_getter(source_cell, cell, member_payloads(cell, sys.argv[5]), "value")
selected = {}
for name in ("readOwn", "readValue", "ownCell", "valueCell"):
    original = next(method for method in base["methods"] if method["name"] == name)
    identity = original["definitionKey"]
    slot = next(method for method in carrier["methods"]
                if members.get(id(method), {}).get("projection") == identity)
    selected[name] = slot["name"]
for name in ("own", "value"):
    slot = projected_getter(base, carrier, members, name)
    selected[name] = slot["name"]


def check_body(owner):
    # Nullable arguments derived inside the implementation belong to its
    # private method frame. Follow the selected definitions, not helper names.
    method, = (m for m in owner["methods"] if m["name"] == "check")
    method = kotlin_entry(owner, method)
    receiver = [tv(i) for i in range(len(owner["typeParams"]))]
    helpers = {m["localMethodDefinitionSlot"]: m for m in owner["methods"]
               if m.get("static") and m.get("vis") == "private" and "localMethodDefinitionSlot" in m}
    while True:
        calls = [c for c in nodes(method["body"]) if c.get("k") == "callStatic"
                 and c.get("localMethodDefinitionSlot") in helpers]
        if not calls:
            return method
        target, = {c["localMethodDefinitionSlot"] for c in calls}
        method = helpers.pop(target)
        parameter = method["params"][0]["type"]
        assert parameter["name"] == owner["name"]
        receiver_args = parameter["args"]
        assert all(arg == tv(arg["i"], "method") for arg in receiver_args)
        for call in calls:
            assert len(call["typeArgs"]) == len(method["typeParams"])
            assert [call["typeArgs"][arg["i"]] for arg in receiver_args] == receiver
        receiver = receiver_args


child = next(t for t in producer["types"] if t["name"] == "roundtrip.innerresults.GenericResult.Child")
prefix = len(child["capturedTypeParams"])
assert len(child["typeParams"]) == 2  # independent storage for the two values
for root, owner_name in ((producer, "roundtrip.innerresults.ResultHost"),
                         (consumer, "roundtriptests.innerresults.ImportedResultHost")):
    owner = next(item for item in root["types"] if item["name"] == owner_name)
    method = check_body(owner)
    casts = [item for item in nodes(method["body"]) if item.get("k") == "cast"]
    for name in ("own", "readOwn", "value", "readValue"):
        call, = [item for item in nodes(method["body"]) if item.get("k") == "callInstance"
                 and item.get("method") == selected[name] and item.get("ownerType", {}).get("name") == carrier["name"]]
        assert call["ret"].get("name") in ("object", "System.Object"), call
        assert not any(item.get("e") is call and item["type"].get("t") == "tv" for item in casts)
    for name in ("ownCell", "valueCell"):
        getter, = [item for item in nodes(method["body"]) if item.get("k") == "callInstance"
                   and item.get("method") == cell_getter["name"]
                   and any(call.get("k") == "callInstance" and call.get("method") == selected[name]
                           for call in nodes(item.get("recv")))]
        assert getter["ret"].get("name") in ("object", "System.Object"), getter
        assert not any(item.get("e") is getter and item["type"].get("t") == "tv" for item in casts)
        cell_type = {"t": "fqn", "name": cell["name"]}
        assert getter["ownerType"] == (cell_type if root is producer else {**cell_type, "assembly": "RoundtripProducer"})
        assert getter["method"] == cell_getter["name"]
        assert cell_getter["ret"].get("name") in ("object", "System.Object")
        assert getter["sig"] == [param["type"] for param in cell_getter["params"]] == []
        if root is consumer:
            assert getter["memberRef"]["declaringType"] == cell_type
            assert getter["memberRef"]["assembly"] == "RoundtripProducer"
            assert getter["memberRef"]["parameterTypes"] == getter["sig"]
    child_name = child["name"] if root is producer else f"roundtrip.innerresults.GenericResult`{prefix}+Child`2"
    construction, = [item for item in nodes(method["body"]) if item.get("k") == "new"
                     and item.get("type", {}).get("name") == child_name]
    # The child receives the enclosing frame followed by its two value slots.
    scope = "method" if method["static"] else "type"
    frame = [tv(i, scope) for i in range(prefix + 2)]
    assert construction["type"]["args"] == frame
    assert construction["args"][0]["type"]["args"] == frame[:prefix]
    assert [argument["type"] for argument in construction["args"][-2:]] == frame[prefix:]
    if root is consumer:
        reference = construction["memberRef"]
        assert reference["assembly"] == "RoundtripProducer"
        assert {**reference["declaringType"], "assembly": reference["assembly"]} == construction["type"]

readonly = "roundtriptests.iterableidentity.ImportedIterableChild"
child = next(item for item in iterable["types"] if item["name"] == readonly)
view = next(item for item in iterable["types"]
            if any(fact.get("name") == readonly for fact in facts(item, "representation")))
readonly_base = next(item for item in iterable_producer["types"]
                     if item["name"] == "roundtrip.iterableidentity.ReadOnlyIterable")
arity = len(readonly_base["typeParams"])
assert child["base"] == {"t": "fqn", "name": f"{readonly_base['name']}`{arity}",
                         "args": [tv(i) for i in range(arity)], "assembly": "RoundtripProducer"}
assert any(edge["name"] == "roundtrip.iterableidentity.ReadOnlyIterable$star" for edge in view["interfaces"])
assert not any(edge["name"] == "DotKt.Runtime.CompilerServices.KotlinMutableIterableClassifier"
               for declaration in (child, view) for edge in declaration.get("interfaces", []))
inline = next(method for method in iterable_producer["methods"] if method["name"] == "inlineReadOnlyChild")
payload, = facts(inline, "KotlinBody")
assert payload["params"][0]["type"]["t"] == "fn"
selected_new, = [item for item in nodes(payload["body"]) if item.get("k") == "new"]
token = int.from_bytes(base64.b64decode(selected_new["constructorDeclarationId"]), "little")
selected_identity = body_keys[f"{0:032x}:{token:08X}"]
declaration = next(item for item in iterable_producer["types"] if any(
    ctor.get("definitionKey") == selected_identity for ctor in item.get("ctors", [])))
assert declaration["base"]["name"] == "roundtrip.iterableidentity.ReadOnlyIterable"
assert {"t": "fqn", "name": "DotKt.Runtime.CompilerServices.KotlinIterableClassifier",
        "assembly": "DotKt.Stdlib"} in declaration["interfaces"]
assert not any(edge["name"] == "DotKt.Runtime.CompilerServices.KotlinMutableIterableClassifier"
               for edge in declaration["interfaces"])
# Anonymous object synthesis is producer-owned: splicing constructs that selected class directly, not a fresh
# consumer TypeDef. Prove actual expansion and exact construction without depending on its allocated name/ordinal.
assert not any(item.get("k") == "callStatic" and item.get("method") == inline["name"]
               and item.get("owner", {}).get("name") == payload["owner"] for item in nodes(iterable))
spliced, = [item for item in nodes(iterable) if item.get("k") == "new"
            and item.get("type", {}).get("name") == selected_new["type"]["name"]]
assert spliced["type"]["args"] == [{"t": "fqn", "name": "System.String"}] * len(declaration["typeParams"])
constructor = spliced["memberRef"]
assert constructor["kind"] == "ctor" and constructor["assembly"] == "RoundtripProducer"
# MemberRef already scopes its declaring type. If also carried on the
# nested type token, the assembly must agree with the MemberRef itself.
declaring_type = constructor["declaringType"]
assert declaring_type.get("assembly", constructor["assembly"]) == constructor["assembly"]
assert {**declaring_type, "assembly": constructor["assembly"]} == spliced["type"]
print("opaque direct/chained results retain exact constructor frames; imported/inline classifiers stay readonly")
