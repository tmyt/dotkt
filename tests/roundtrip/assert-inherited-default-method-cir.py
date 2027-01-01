#!/usr/bin/env python3
"""Pin selected source-default identities and their exact inherited native MethodImpl obligations."""
from carrier_inspection import fixture_member_ref, member_payloads
from cir_operands import signature_value_type
import json
from pathlib import Path
import sys


def objects(node):
    if isinstance(node, dict):
        yield node
        for value in node.values():
            yield from objects(value)
    elif isinstance(node, list):
        for value in node:
            yield from objects(value)


with open(sys.argv[1], encoding="utf-8") as stream:
    source = json.load(stream)
with open(sys.argv[2], encoding="utf-8") as stream:
    producer = json.load(stream)
with open(sys.argv[3], encoding="utf-8") as stream:
    consumer = json.load(stream)
owner = "roundtrip.defaultpropertyslot.ReferencedGenericRenamedDefaultMethodSlot"
source_type = next(item for item in source["types"] if item["name"] == owner)
selected = next(method for method in source_type["methods"]
                if method.get("params", [{}])[0].get("type", {}).get("name") == owner)
overload = next(method for method in source_type["methods"]
                if method.get("params", [{}])[0].get("type", {}).get("name")
                == "roundtrip.defaultpropertyslot.ReferencedCompareMarker")
assert selected["declarationId"] != overload["declarationId"]
physical_type = next(item for item in producer["types"] if item["name"] == owner)
body = next(method for method in physical_type["methods"]
            if method.get("definitionKey") == selected["declarationId"])
members = member_payloads(physical_type)
bridges = [method for method in physical_type["methods"]
           if members.get(id(method), {}).get("origin", {}).get("sourceDeclaration") == selected["declarationId"]]
assert len(bridges) == 1
assert not any(record.get("origin", {}).get("sourceDeclaration") == overload["declarationId"]
               for record in members.values())
carrier = {"t": "fqn", "name": owner + "$star"}
native_spec = {"t": "fqn", "name": "System.IComparable`1", "args": [carrier]}
native = {**native_spec, "assembly": "System.Runtime"}
obligations = [slot for slot in bridges[0]["clrInterfaceImpls"] if slot.get("owner") == native]
assert len(obligations) == 1
native_ref = {"kind": "method", "assembly": "System.Runtime", "declaringType": native_spec,
              "name": "CompareTo", "genericArity": 0, "callingConvention": "instance",
              "parameterTypes": [{"t": "tv", "scope": "type", "i": 0}],
              "returnType": {"t": "fqn", "name": "System.Int32"}}
assert obligations[0]["memberRef"] == native_ref
# The carrier is local to the producer, but the inherited consumer slot must
# use that producer-scoped TypeDef in both TypeSpecs and the closed parameter.
# The MemberRef signature itself stays in the native declaring type's open frame.
imported_carrier = {**carrier, "assembly": "RoundtripProducer"}
imported_spec = {**native_spec, "args": [imported_carrier]}
imported_obligation = {**obligations[0], "owner": {**imported_spec, "assembly": "System.Runtime"},
                       "params": [imported_carrier],
                       "memberRef": {**native_ref, "declaringType": imported_spec}}
exact_owner_spec = {"t": "fqn", "name": owner + "`1", "args": [
    {"t": "fqn", "name": "System.Object"}]}
exact_owner = {**exact_owner_spec, "assembly": "RoundtripProducer"}
body_parameter, = (parameter["type"] for parameter in body["params"])
assert signature_value_type(body_parameter) == carrier
assert body_parameter["t"] == "mod" and body_parameter["req"] is False
body_parameter = {**body_parameter, "m": {**body_parameter["m"], "assembly": "RoundtripProducer"},
                  "of": imported_carrier}
body_ref = {**native_ref, "assembly": "RoundtripProducer",
            "declaringType": exact_owner_spec, "name": body["name"], "parameterTypes": [body_parameter]}
assert physical_type["typeParams"] == [{"name": "T"}]
for name in ("ImportedGenericDefaultCollision", "ImportedIndirectGenericDefaultCollision"):
    implementation = next(item for item in consumer["types"] if item["name"] == name)
    base, = (item for item in consumer["types"] if item["name"] == implementation["base"]["name"])
    collision, = (method for method in base["methods"] if method["name"] == body["name"]
                  and [signature_value_type(p["type"]) for p in method["params"]] == [imported_carrier])
    collision_parameter, = (parameter["type"] for parameter in collision["params"])
    # The same-named class method still has the same value signature, but
    # its different declaration modifier leaves the default slot unshadowed.
    assert collision_parameter["t"] == "mod" and collision_parameter["req"] is False
    assert collision_parameter["m"]["name"] != body_parameter["m"]["name"]
    bindings = [(method, slot) for method in implementation["methods"]
                for slot in method.get("clrInterfaceImpls", []) if slot["member"] == "CompareTo"]
    (bridge, binding), = bindings
    assert binding == imported_obligation, name
    call, = (node for node in objects(bridge["body"]) if node.get("k") == "callInstance")
    assert call["ownerType"] == exact_owner and call["method"] == body["name"] and call["virtual"] is True, name
    assert call["sig"] == [imported_carrier] and call["calleeParams"] == [body_parameter], name
    assert call["ret"] == {"t": "fqn", "name": "System.Int32"} and call["memberRef"] == body_ref, name

carrier_type, = (item for item in producer["types"] if item["name"] == carrier["name"])
carrier_members = member_payloads(carrier_type)
imported_slot, = (method for method in carrier_type["methods"]
                  if carrier_members.get(id(method), {}).get("projection") == selected["declarationId"])
imported_slot_ref = fixture_member_ref(Path(sys.argv[2]).parent.parent / "RoundtripProducer.dll",
                                      carrier_type["name"], imported_slot["name"])
imported_calls = [node for node in objects(consumer) if node.get("k") == "callInstance"
                  and node.get("ownerType") == imported_carrier and node.get("method") == imported_slot["name"]]
assert len(imported_calls) == 2
for call in imported_calls:
    assert call["virtual"] is True and call["memberRef"] == imported_slot_ref
source_carrier = {"t": "fqn", "name": "NativeDefaultListSource$star"}
exact_view = {**native, "args": [source_carrier]}
source_interface = next(item for item in consumer["types"] if item["name"] == "NativeDefaultListSource")
assert exact_view in source_interface["interfaces"]
# The directly selected Kotlin declaration must retain its own operational
# slot, not become a native comparison helper with an exact-view hint.
with open(sys.argv[4], encoding="utf-8") as stream:
    local = next(t for t in json.load(stream)["types"] if t["name"] == source_interface["name"])
selected_id, = [m["declarationId"] for m in local["methods"] if m["name"] == "compareTo"]
source_methods = [m for m in source_interface["methods"] if m.get("definitionKey") == selected_id]
assert len(source_methods) == 1
source_id = source_methods[0]["definitionKey"]
source_contract = next(item for item in consumer["types"] if item["name"] == source_carrier["name"])
source_members = member_payloads(source_contract)
source_slots = [method for method in source_contract["methods"]
                if source_members.get(id(method), {}).get("projection") == source_id]
assert len(source_slots) == 1
direct_calls = [node for node in objects(consumer) if node.get("k") == "callInstance"
                and node.get("ownerType") == source_carrier]
assert len(direct_calls) == 1 and direct_calls[0]["method"] == source_slots[0]["name"]
assert direct_calls[0]["localMethodDefinitionSlot"] == source_slots[0]["localMethodDefinitionSlot"]
assert direct_calls[0]["sig"] == [source_carrier]
assert direct_calls[0]["calleeParams"] == [parameter["type"] for parameter in source_slots[0]["params"]]
assert direct_calls[0]["ret"] == {"t": "fqn", "name": "System.Int32"}
assert direct_calls[0].get("virtual") is True
native_calls = [node for node in objects(consumer) if node.get("memberRef", {}).get("name") == "CompareTo"
                and node["memberRef"].get("declaringType", {}).get("name") == "GenericValueInterop.NativeTextComparisonBase"]
assert len(native_calls) == 1
assert native_calls[0]["memberRef"]["parameterTypes"] == [{"t": "fqn", "name": "System.String"}]
print("referenced inherited defaults preserve exact source IDs and every selected native MethodImpl slot")
