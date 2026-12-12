#!/usr/bin/env python3
"""Caller-frame results and source collection classifiers survive the ordinary-value carrier projection."""
from carrier_inspection import metadata_attribute
import json
import sys
from carrier_inspection import executable_payload, type_payloads, member_payloads, property_accessors


def nodes(value):
    if isinstance(value, dict):
        yield value
        for child in value.values():
            yield from nodes(child)
    elif isinstance(value, list):
        for child in value:
            yield from nodes(child)


def facts(declaration, name):
    if name == "representation":
        return [decoded_types[id(declaration)]] if id(declaration) in decoded_types else []
    return [executable_payload(attr, sys.argv[5]) if name == "KotlinInline"
            else metadata_attribute(attr, declaration) for attr in declaration.get("attrs", [])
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
cell_accessors = property_accessors(cell, sys.argv[5])
carrier_accessors = property_accessors(carrier, sys.argv[5])


def getter_for(facts, method, name):
    fact = facts[id(method)]
    return fact.get("name") == name and fact.get("kind") == "get"


cell_getter = next(method for method in cell["methods"] if getter_for(cell_accessors, method, "value"))
selected = {}
for name in ("readOwn", "readValue", "ownCell", "valueCell"):
    original = next(method for method in base["methods"] if method["name"] == name)
    identity = facts(original, "KotlinDeclarationIdentity")[0]["id"]
    slot = next(method for method in carrier["methods"]
                if members.get(id(method), {}).get("origin") == {"sourceDeclaration": identity, "name": name})
    selected[name] = slot["name"]
for name in ("own", "value"):
    slot = next(method for method in carrier["methods"] if getter_for(carrier_accessors, method, name))
    selected[name] = slot["name"]


def tv(index):
    return {"t": "tv", "scope": "type", "i": index}


for root, owner_name in ((producer, "roundtrip.innerresults.ResultHost"),
                         (consumer, "roundtriptests.innerresults.ImportedResultHost")):
    owner = next(item for item in root["types"] if item["name"] == owner_name)
    assert len(owner["typeParams"]) == 8
    method = next(item for item in owner["methods"] if item["name"] == "check")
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
    child_name = "roundtrip.innerresults.GenericResult.Child" if root is producer \
        else "roundtrip.innerresults.GenericResult`5+Child`3"
    construction, = [item for item in nodes(method["body"]) if item.get("k") == "new"
                     and item.get("type", {}).get("name") == child_name]
    assert construction["type"]["args"] == [tv(index) for index in (0, 1, 2, 3, 7, 4, 5, 6)]
    assert [argument["type"] for argument in construction["args"][-2:]] == [tv(4), tv(5)]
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
inline = next(method for method in iterable_producer["methods"] if any(
    fact.get("name", method["name"]) == "inlineReadOnlyChild" for fact in facts(method, "KotlinDeclarationIdentity")))
payload, = facts(inline, "KotlinInline")
assert payload["params"][0]["type"]["t"] == "fn"
selected_new, = [item for item in nodes(payload["body"]) if item.get("k") == "new"]
selected_identity = selected_new["constructorDeclarationId"]
declaration = next(item for item in iterable_producer["types"] if any(
    fact.get("id") == selected_identity for ctor in item.get("ctors", [])
    for fact in facts(ctor, "KotlinDeclarationIdentity")))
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
