#!/usr/bin/env python3
"""A same-named generic slot consumes the selected source ID without reopening its signature."""
from carrier_inspection import metadata_attribute, member_payloads
import json
import sys
from cir_operands import operand
from carrier_inspection import slot_payloads


def nodes(value):
    if isinstance(value, dict):
        yield value
        for child in value.values():
            yield from nodes(child)
    elif isinstance(value, list):
        for child in value:
            yield from nodes(child)


def payloads(method, name):
    return [metadata_attribute(attribute, method)
            for attribute in method.get("attrs", [])
            if attribute.get("attr", {}).get("name")
            == "DotKt.Runtime.CompilerServices." + name + "Attribute"]


producer, source, consumer = [json.load(open(path, encoding="utf-8")) for path in sys.argv[1:4]]
owner = "roundtrip.capturedgeneric.CapturedContextReader"
selected = [node for node in nodes(source) if node.get("k") == "callInstance"
            and node["target"]["ownerType"].get("name") == owner + "`2"]
assert len(selected) == 1 and len(selected[0]["typeArgs"]) == 1
identity = selected[0]["target"]["declarationId"]
declaration = next(item for item in producer["types"] if item["name"] == owner)
method = next(item for item in declaration["methods"]
              if any(fact.get("id") == identity for fact in payloads(item, "KotlinDeclarationIdentity")))
facts = payloads(method, "KotlinDeclarationIdentity")[0]
assert facts["nullableFrame"]["sourceArity"] == 1
assert facts["signature"]["params"][2] == {"t": "tv", "scope": "method", "i": 0}
assert facts["signature"]["params"][1]["name"].replace("+", ".") == "kotlin.coroutines.CoroutineContext.Element"
carrier = next(item for item in producer["types"] if item["name"] == owner + "$star")
members = member_payloads(carrier, sys.argv[4])
slots = [item for item in carrier["methods"]
         if members.get(id(item), {}).get("origin", {}).get("sourceDeclaration") == identity]
assert len(slots) == 1
slot = slots[0]
assert slot["name"] == method["name"] == "read" and len(slot["typeParams"]) == 2
assert slot["params"][-1]["type"].get("name") in ("object", "System.Object")
assert list(slot_payloads([(slot["params"][2], "attrs", "Parameter", slot)], sys.argv[4]).values()) == [
    {"t": "tv", "scope": "method", "i": 0}]
calls = [node for node in nodes(consumer) if node.get("k") == "callInstance"
         and node.get("ownerType", {}).get("name") == carrier["name"] and node.get("method") == slot["name"]]
assert len(calls) == 1
call = calls[0]
assert call["memberRef"]["assembly"] == "RoundtripProducer"
assert call["ownerType"] == {**call["memberRef"]["declaringType"], "assembly": "RoundtripProducer"}
assert call["memberRef"]["genericArity"] == len(call["typeArgs"]) == 2
context, element, value = call["calleeParams"]
assert call["memberRef"]["parameterTypes"] == [
    {**context, "assembly": "DotKt.Stdlib"}, {**element, "assembly": "DotKt.Stdlib"}, value,
]
def physical_type(value):
    if isinstance(value, dict):
        return {key: ("object" if key == "name" and child == "System.Object" else physical_type(child))
                for key, child in value.items()}
    if isinstance(value, list):
        return [physical_type(child) for child in value]
    return value
# The producer declares scoped parameters. Compare the selected MemberRef's
# declaration signature, not the caller's auxiliary callee parameter view.
assert physical_type(call["memberRef"]["parameterTypes"]) == physical_type([parameter["type"] for parameter in slot["params"]])
assert call["memberRef"]["parameterTypes"][-1].get("name") in ("object", "System.Object")
selected_descriptor = {key: call.get(key) for key in
                       ("ownerType", "memberRef", "sig", "calleeParams", "typeArgs", "ret", "dynRet", "sty")}
assert not any(node.get("t") == "tv" and node.get("scope") == "type" for node in nodes(selected_descriptor))
construction = operand(consumer, call, call["recv"])
assert construction["k"] == "new" and construction["memberRef"]["declaringType"] == {
    "t": "fqn", "name": owner + "`2", "args": [{"t": "fqn", "name": "System.Int32"}] * 2}
assert construction["type"] == {**construction["memberRef"]["declaringType"], "assembly": "RoundtripProducer"}
assert construction["memberRef"]["assembly"] == "RoundtripProducer"
assert construction["memberRef"]["parameterTypes"] == [{"t": "tv", "scope": "type", "i": 1}]
print("same-named generic carrier calls retain exact source association and independent method frames")
