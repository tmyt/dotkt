#!/usr/bin/env python3
"""A source/native shared implementation forwards to its selected physical declaration, not itself."""
from carrier_inspection import callable_records
from cir_operands import signature_value_type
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


root = json.load(open(sys.argv[1], encoding="utf-8"))
owner = next(item for item in root["types"] if item["name"] == "roundtriptests.parameterslots.SharedReceiver")
implementation = next(method for method in owner["methods"] if method["name"] == "Accept" and method["vis"] == "public")
assert all("name" not in fact for fact in callable_records(implementation)), "A matching MethodDef name is not a source override"
assert implementation["vis"] == "public" and implementation["virtual"]
physical = [parameter["type"] for parameter in implementation["params"]]
box = {"t": "fqn", "name": "roundtrip.genericvalueinterop.Box`1", "assembly": "RoundtripProducer",
       "args": [{"t": "fqn", "name": "System.String"}]}
carrier = {"t": "fqn", "name": "roundtrip.genericvalueinterop.Box$star", "assembly": "RoundtripProducer"}
assert list(map(signature_value_type, physical)) == [box]
bindings = [(kind, method, slot) for method in owner["methods"]
            for kind in ("clrInterfaceImpls", "clrBaseImpls") for slot in method.get(kind, [])]
assert len(bindings) == 3
for name, assembly, kind, value_type in (
    ("roundtrip.parameterslots.KotlinBoxReceiver", "RoundtripProducer", "clrInterfaceImpls", carrier),
    ("roundtrip.parameterslots.KotlinBoxBase", "RoundtripProducer", "clrBaseImpls", carrier),
    ("GenericValueInterop.NativeBoxReceiver", "GenericValueInterop", "clrInterfaceImpls", box),
):
    declaring = {"t": "fqn", "name": name}
    (bridge, slot), = ((method, slot) for binding, method, slot in bindings
                       if binding == kind and slot["owner"] == {**declaring, "assembly": assembly})
    assert bridge["vis"] == "private" and bridge["virtual"]
    parameters = [p["type"] for p in bridge["params"]]
    assert list(map(signature_value_type, parameters)) == [value_type]
    if assembly == "GenericValueInterop":
        assert parameters == [box]
    else:
        parameter, = parameters
        assert parameter["t"] == "mod" and parameter["req"] is False
        assert parameter["m"]["assembly"] == assembly
    assert slot["member"] == implementation["name"] and slot["params"] == parameters
    assert slot["memberRef"] == {
        "kind": "method", "assembly": assembly, "declaringType": declaring,
        "name": implementation["name"], "genericArity": 0, "callingConvention": "instance",
        "parameterTypes": parameters, "returnType": implementation["ret"],
    }
    call, = (item for item in nodes(bridge["body"]) if item.get("k") == "callInstance")
    assert call["ownerType"] == {"t": "fqn", "name": owner["name"]}
    assert call["localMethodDefinitionSlot"] == implementation["localMethodDefinitionSlot"]
    assert call["method"] == implementation["name"] and call["method"] != bridge["name"]
    assert call["calleeParams"] == physical and call["sig"] == [box]
    argument = {"k": "local", "operand": {"kind": "argument", "index": 0}}
    assert call["args"] == [argument if value_type == box else {"k": "cast", "type": box, "e": argument}]
    assert call["ret"] == call["dynRet"] == implementation["ret"]
assert all("_physicalDeclarationSignature" not in item for item in nodes(root))
print("shared source/native slot forwards to the exact selected implementation with its checked argument")
