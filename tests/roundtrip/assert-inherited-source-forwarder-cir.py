#!/usr/bin/env python3
"""Physical inherited forwarders preserve CLR slots without replacing Kotlin source declarations."""
from carrier_inspection import callable_records, member_payloads, fixture_method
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


producer, source, consumer = [json.load(open(path, encoding="utf-8")) for path in sys.argv[1:]]
types = {item["name"]: item for item in producer["types"]}
identities = {}
declarations = {}
slots = {}
for owner in ("genq.SlotBase", "genq.SlotConsumer"):
    declaration = next(method for method in types[owner]["methods"] if method["name"] == "accept")
    declarations[owner] = declaration
    identities[owner] = declaration["definitionKey"]
    carrier = types[owner + "$star"]
    methods = carrier["methods"]
    members = member_payloads(carrier)
    candidates = [method for method in methods
                  if members.get(id(method), {}).get("projection") == identities[owner]]
    assert len(candidates) == 1
    slots[owner] = candidates[0]
assert len(set(identities.values())) == 2
derived = types["genq.SlotDerived"]
# Slot<T?> still needs the nullable companion; the carrier parameter does not
# pull an independent storage companion into these nominal owners.
for owner in ("genq.SlotBase", "genq.SlotConsumer", "genq.SlotDerived"):
    assert [parameter["name"] for parameter in types[owner]["typeParams"]] == ["T", "$nullable0"]
arguments = [{"t": "tv", "scope": "type", "i": index} for index in range(2)]
applications = [({"t": "fqn", "name": owner + "$star"}, slot) for owner, slot in slots.items()]
applications.append(({"t": "fqn", "name": "genq.SlotConsumer", "args": arguments}, declarations["genq.SlotConsumer"]))
implementations = [(method, edge) for method in derived["methods"] for edge in method.get("clrInterfaceImpls", [])]
base = {"t": "fqn", "name": "genq.SlotBase", "args": arguments}
assert derived["base"] == base
base_slot = declarations["genq.SlotBase"]["localMethodDefinitionSlot"]
for application, slot in applications:
    matches = [(body, edge) for body, edge in implementations if edge["owner"] == application
               and edge["localMethodDefinitionSlot"] == slot["localMethodDefinitionSlot"]]
    assert len(matches) == 1, application
    [(body, edge)] = matches
    assert edge["params"] == [parameter["type"] for parameter in slot["params"]] and edge["ret"] == slot["ret"]
    assert body["generated"] is True and not callable_records(body)
    assert sum(call.get("k") == "callInstance" and call.get("ownerType") == base
               and call.get("localMethodDefinitionSlot") == base_slot for call in nodes(body["body"])) == 1


def test_method(root):
    host = next(item for item in root["types"] if item["name"] == "GenericMetadataRoundtripTests")
    return next(method for method in host["methods"] if method["name"] == "nullableGenericMembersRoundTrip")


source_method = test_method(source)
lowered_method = test_method(consumer)
for owner, count in (("genq.SlotBase", 5), ("genq.SlotConsumer", 2)):
    reference = fixture_method(sys.argv[1], types[owner], declarations[owner])
    selected = [node for node in nodes(source_method) if node.get("k") == "callInstance"
                and node["target"].get("declarationId") == reference]
    assert len(selected) == count
    calls = [node for node in nodes(lowered_method) if node.get("k") == "callInstance"
             and node.get("ownerType", {}).get("name") == owner + "$star"
             and node.get("method") == slots[owner]["name"]]
    assert len(calls) == count
    assert all(call["memberRef"]["assembly"] == "RoundtripProducer"
               and call["memberRef"]["declaringType"] == {"t": "fqn", "name": owner + "$star"}
               and call["ownerType"].get("assembly", "RoundtripProducer") == "RoundtripProducer"
               for call in calls)
assert not any(node.get("ownerType", {}).get("name") == "genq.SlotDerived$star"
               and node.get("method") == "accept" for node in nodes(lowered_method))
print("physical inherited forwarders preserve source declaration IDs and every exact CLR implementation slot")
