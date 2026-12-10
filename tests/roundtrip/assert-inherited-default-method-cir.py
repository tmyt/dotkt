#!/usr/bin/env python3
"""Pin selected source-default identities and their exact inherited native MethodImpl obligations."""
from carrier_inspection import metadata_attribute, member_payloads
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


def carriers(method, name):
    return [metadata_attribute(attribute, method)
            for attribute in method.get("attrs", [])
            if attribute.get("attr", {}).get("name") == "DotKt.Runtime.CompilerServices." + name + "Attribute"]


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
            if any(identity.get("id") == selected["declarationId"]
                   for identity in carriers(method, "KotlinDeclarationIdentity")))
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
exact_owner_spec = {"t": "fqn", "name": owner + "`2", "args": [
    {"t": "fqn", "name": "System.Object"}, {"t": "fqn", "name": "System.Object"}]}
exact_owner = {**exact_owner_spec, "assembly": "RoundtripProducer"}
body_ref = {**native_ref, "assembly": "RoundtripProducer",
            "declaringType": exact_owner_spec, "name": body["name"], "parameterTypes": [imported_carrier]}
source_obligation = {**imported_obligation, "owner": exact_owner, "member": body["name"], "memberRef": body_ref}
assert physical_type["typeParams"] == [{"name": "T"}, {"name": "$storage0"}]
for name in ("ImportedGenericDefaultCollision", "ImportedIndirectGenericDefaultCollision"):
    implementation = next(item for item in consumer["types"] if item["name"] == name)
    bindings = [(method, slot) for method in implementation["methods"]
                for slot in method.get("clrInterfaceImpls", []) if slot["member"] == "CompareTo"]
    # The selected name now also collides on the imported interface's own slot.
    # That slot calls the default nonvirtually, avoiding the colliding class
    # member; the independent native slot uses dispatch on the selected slot.
    assert len(bindings) == 2, name
    for expected, virtual in ((source_obligation, False), (imported_obligation, True)):
        matching = [method for method, slot in bindings if slot == expected]
        assert len(matching) == 1, (name, expected["owner"])
        bridge = matching[0]
        calls = [node for node in objects(bridge["body"]) if node.get("k") == "callInstance"]
        assert len(calls) == 1 and calls[0]["ownerType"] == exact_owner, name
        assert calls[0]["method"] == body["name"] and calls[0].get("virtual") is virtual, name
        # Dispatch changes the opcode, not the declaration or its parameter types.
        assert calls[0]["sig"] == calls[0]["calleeParams"] == [imported_carrier], name
        assert calls[0]["ret"] == {"t": "fqn", "name": "System.Int32"}, name
        assert calls[0]["memberRef"] == body_ref, name
source_carrier = {"t": "fqn", "name": "NativeDefaultListSource$star"}
exact_view = {**native, "args": [source_carrier]}
source_interface = next(item for item in consumer["types"] if item["name"] == "NativeDefaultListSource")
assert exact_view in source_interface["interfaces"]
# The directly selected Kotlin declaration must retain its own operational
# slot, not become a native comparison helper with an exact-view hint.
source_methods = [method for method in source_interface["methods"]
                  if any(identity.get("name", method["name"]) == "compareTo"
                         for identity in carriers(method, "KotlinDeclarationIdentity"))]
assert len(source_methods) == 1
source_id = carriers(source_methods[0], "KotlinDeclarationIdentity")[0]["id"]
source_contract = next(item for item in consumer["types"] if item["name"] == source_carrier["name"])
source_members = member_payloads(source_contract)
source_slots = [method for method in source_contract["methods"]
                if source_members.get(id(method), {}).get("origin", {}).get("sourceDeclaration") == source_id]
assert len(source_slots) == 1
direct_calls = [node for node in objects(consumer) if node.get("k") == "callInstance"
                and node.get("ownerType") == source_carrier]
assert len(direct_calls) == 1 and direct_calls[0]["method"] == source_slots[0]["name"]
assert direct_calls[0]["sig"] == [source_carrier]
assert direct_calls[0]["calleeParams"] == [source_carrier]
assert direct_calls[0]["ret"] == {"t": "fqn", "name": "System.Int32"}
assert direct_calls[0].get("virtual") is True
native_calls = [node for node in objects(consumer) if node.get("memberRef", {}).get("name") == "CompareTo"
                and node["memberRef"].get("declaringType", {}).get("name") == "GenericValueInterop.NativeTextComparisonBase"]
assert len(native_calls) == 1
assert native_calls[0]["memberRef"]["parameterTypes"] == [{"t": "fqn", "name": "System.String"}]
print("referenced inherited defaults preserve exact source IDs and every selected native MethodImpl slot")
