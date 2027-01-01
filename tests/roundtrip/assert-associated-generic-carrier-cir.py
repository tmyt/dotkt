#!/usr/bin/env python3
"""A same-named generic slot consumes the selected source ID without reopening its signature."""
from carrier_inspection import callable_records, member_payloads, fixture_contracts, fixture_member_ref, fixture_method
import json
from pathlib import Path
import sys
from cir_operands import operand, signature_value_type


def nodes(value):
    if isinstance(value, dict):
        yield value
        for child in value.values():
            yield from nodes(child)
    elif isinstance(value, list):
        for child in value:
            yield from nodes(child)


producer, source, consumer = [json.load(open(path, encoding="utf-8")) for path in sys.argv[1:4]]
owner = "roundtrip.capturedgeneric.CapturedContextReader"
selected = [node for node in nodes(source) if node.get("k") == "callInstance"
            and node["target"]["ownerType"].get("name") == owner + "`1"]
assert len(selected) == 1
assert selected[0]["target"]["ownerType"]["args"] == [{"t": "fqn", "name": "kotlin.Int"}]
assert selected[0]["typeArgs"] == [{"t": "fqn", "name": "kotlin.String"}]
reference = selected[0]["target"]["declarationId"]
declaration = next(item for item in producer["types"] if item["name"] == owner)
assert [parameter["name"] for parameter in declaration["typeParams"]] == ["T"]
# The typed CLR entry and the Kotlin operation are distinct MethodDefs.
# Select the latter by the same DLL identity recorded in the consumer BIR.
method, = (item for item in declaration["methods"] if callable_records(item)
           and fixture_method(sys.argv[1], declaration, item) == reference)
surface, = (item for item in declaration["methods"] if item["name"] == "read")
assert surface is not method and surface["vis"] == "public" and surface["generated"]
assert not surface["virtual"] and len(surface["typeParams"]) == 1
method_arg = {"t": "tv", "scope": "method", "i": 0}
assert surface["params"][-1]["type"] == method_arg
forward, = (node for node in nodes(surface["body"]) if node.get("k") == "callInstance")
assert forward["localMethodDefinitionSlot"] == method["localMethodDefinitionSlot"]
assert forward["recv"] == {"k": "this"} and forward["typeArgs"] == [method_arg, method_arg]
assert method["virtual"] and method["clrFinal"]
identity = method["definitionKey"]
facts = callable_records(method)[0]
assert facts["nullableFrame"]["sourceArity"] == 1
# Read the joined declaration, including the nested classifier and method variable.
joined = fixture_contracts(sys.argv[1], "RoundtripProducer.dll", owner, owner + "$star")
parameters = joined[owner][method["name"]]["sourceParameters"]
assert parameters[2] == {"t": "tv", "scope": "method", "i": 0}
assert parameters[1]["name"].replace("+", ".") == "kotlin.coroutines.CoroutineContext.Element"
carrier = next(item for item in producer["types"] if item["name"] == owner + "$star")
members = member_payloads(carrier, sys.argv[4])
slots = [item for item in carrier["methods"]
         if members.get(id(item), {}).get("projection") == identity]
assert len(slots) == 1
slot = slots[0]
assert slot["name"] == surface["name"] and len(slot["typeParams"]) == 2
assert any(edge["localMethodDefinitionSlot"] == slot["localMethodDefinitionSlot"]
           for edge in method["clrInterfaceImpls"])
assert signature_value_type(slot["params"][-1]["type"]).get("name") in ("object", "System.Object")
assert joined[carrier["name"]]["read"]["parameters"]["3"] == parameters[2]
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
# Compare to the selected producer MethodDef, including the modifier sequence
# and its defining scope, not the caller's auxiliary callee parameter view.
assert call["memberRef"] == fixture_member_ref(Path(sys.argv[1]).parent.parent / "RoundtripProducer.dll",
                                              carrier["name"], slot["name"])
assert signature_value_type(call["memberRef"]["parameterTypes"][-1]).get("name") in ("object", "System.Object")
selected_descriptor = {key: call.get(key) for key in
                       ("ownerType", "memberRef", "sig", "calleeParams", "typeArgs", "ret", "dynRet", "sty")}
assert not any(node.get("t") == "tv" and node.get("scope") == "type" for node in nodes(selected_descriptor))
construction = operand(consumer, call, call["recv"])
assert construction["k"] == "new" and construction["memberRef"]["declaringType"] == {
    "t": "fqn", "name": owner + "`1", "args": [{"t": "fqn", "name": "System.Int32"}]}
assert construction["type"] == {**construction["memberRef"]["declaringType"], "assembly": "RoundtripProducer"}
assert construction["memberRef"]["assembly"] == "RoundtripProducer"
# Kotlin selects the authored, modreq-protected constructor rather than the
# generated typed CLR surface. Its marker stays in the open owner frame.
constructor, = (item for item in declaration["ctors"] if item.get("definitionKey"))
parameter, = (item["type"] for item in constructor["params"])
assert parameter["t"] == "mod" and parameter["req"] is True
assert physical_type(parameter["of"]) == {"t": "fqn", "name": "object"}
marker = parameter["m"]
# The marker identifies the open declaration. The constructor TypeSpec, not
# the modifier TypeDef, carries its owner's actual argument.
assert marker["t"] == "fqn" and "args" not in marker
scoped_marker = {**marker, "assembly": "RoundtripProducer"}
assert physical_type(construction["memberRef"]["parameterTypes"]) == [physical_type({**parameter, "m": scoped_marker})]
print("same-named generic carrier calls retain exact source association and independent method frames")
