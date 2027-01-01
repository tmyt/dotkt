#!/usr/bin/env python3
"""Native location/proof roles remain exact without changing ordinary Kotlin storage."""
from carrier_inspection import member_payloads, member_payloads_in_owners, property_accessors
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


producer, native, dependent = [json.load(open(path, encoding="utf-8")) for path in sys.argv[1:]]
cell = "roundtrip.constructorcarrier.ExportedNativeCell"
definition = next(item for item in producer["types"] if item["name"] == cell)
assert [parameter["name"] for parameter in definition["typeParams"]] == ["T"]
field = next(item for item in definition["fields"] if item["name"] == "value")
assert field["type"] == {"t": "tv", "scope": "type", "i": 0}
carrier = next(item for item in producer["types"] if item["name"] == cell + "$star")
accessors = property_accessors(carrier)
getter = next(item for item in carrier["methods"]
              if {"name": "value", "kind": "get", "association": cell + ":field:value"}
              == accessors[id(item)])
replace = next(item for item in native["methods"] if item["name"] == "replaceExportedField")
assert replace["params"][0]["type"] == {"t": "fqn", "name": carrier["name"], "assembly": "RoundtripProducer"}
call, = (item for item in nodes(replace["body"])
         if item.get("k") == "clrGenericStatic"
         and item["memberRef"]["declaringType"]["name"] == "GenericValueInterop.GenericFrameApi"
         and item["memberRef"]["name"] == "SetAndObserve")
tv = {"t": "tv", "scope": "method", "i": 0}
assert call["typeArgs"] == [tv]
assert call["memberRef"]["parameterTypes"][:2] == [{"t": "byRef", "of": tv}] * 2
addresses = call["args"][:2]
# A retained managed pointer is still the original field, unlike a value spill.
def field_location(arg):
    if arg["k"] == "field":
        return arg
    assert arg["k"] == "local" and arg["operand"]["kind"] == "local", arg
    block, = (node for node in nodes(replace["body"])
              if node.get("k") == "valueBlock" and node.get("result") is call)
    binding, = (s for s in block["stmts"] if s.get("k") == "var" and s["slot"] == arg["operand"]["index"])
    assert binding["type"] == {"t": "byRef", "of": tv} and binding["init"]["k"] == "byrefOf", binding
    return binding["init"]["inner"]

addresses = [field_location(arg) for arg in addresses]
assert addresses[0] == addresses[1], "both refs must address the same original field, not distinct spills"
address = addresses[0]
assert address["k"] == "field" and address["name"] == field["name"]
# The exported field uses the ordinary owner variable, not an auxiliary storage
# variable. Only the instantiated declaring TypeSpec uses the caller's binder.
assert address["memberRef"]["declaringType"] == {
    "t": "fqn", "name": cell + "`1", "args": [tv]}
assert address["memberRef"]["assembly"] == "RoundtripProducer"
assert address["ownerType"] == {**address["memberRef"]["declaringType"], "assembly": "RoundtripProducer"}
assert address["memberRef"]["kind"] == "field" and address["memberRef"]["returnType"] == field["type"]
assert address["ret"] == tv
assert address["recv"] == {"k": "cast", "type": address["ownerType"],
                           "e": {"k": "local", "operand": {"kind": "argument", "index": 0}}}
ordinary = next(item for item in nodes(native)
                if item.get("name") == "importedNativeFieldDoesNotUseItsPrivateStorageCompanion" and "body" in item)
assert any(item.get("k") == "callInstance" and item.get("method") == getter["name"]
           and item.get("ownerType", {}).get("name") == carrier["name"] for item in nodes(ordinary["body"]))

exact = {"t": "fqn", "name": "roundtrip.constructorcarrier.BoundCounter`1",
         "args": [{"t": "fqn", "name": "System.Int32"}], "assembly": "RoundtripProducer"}
native_echo = {"t": "fqn", "name": "GenericValueInterop.NativeBoundedValueEcho", "assembly": "GenericValueInterop"}
stored = next(item for item in native["types"] if item["name"].endswith(".Stored"))
stored_carrier = next(item for item in native["types"] if item["name"] == stored["name"] + "$star")
stored_getter, = stored_carrier["methods"]
# Native-bound overrides keep their exact binder in the authored body instead
# of forwarding into a detached storage frame. Stored<T> itself still erases.
for suffix in (".StoredNativeBoundedValueEcho", ".GenericStoredNativeBoundedValueEcho",
               ".GenericStoredNativeBoundedValueEcho$star"):
    bounded = next(item for item in native["types"] if item["name"].endswith(suffix))
    projected = suffix.endswith("$star")
    entry, = (method for method in bounded["methods"] if method["vis"] == "public")
    assert native_echo in bounded["interfaces"]
    assert entry["virtual"] is True
    assert entry["abstract"] is projected
    binder, = entry["typeParams"]
    assert binder["name"] == "T" and binder["constraints"] == [exact]
    assert [parameter["type"] for parameter in entry["params"]] == [tv] and entry["ret"] == tv
    if projected:
        assert member_payloads(bounded)[id(entry)]["projection"] == generic_echo["definitionKey"]
        bridge, = (method for method in generic_owner["methods"]
                   if any(slot.get("localMethodDefinitionSlot") == entry["localMethodDefinitionSlot"]
                          for slot in method.get("clrInterfaceImpls", [])))
        assert any(call.get("k") == "callInstance"
                   and call.get("localMethodDefinitionSlot") == generic_echo["localMethodDefinitionSlot"]
                   for call in nodes(bridge["body"]))
        continue
    assert entry["name"] == "Echo"
    if suffix == ".GenericStoredNativeBoundedValueEcho":
        generic_owner, generic_echo = bounded, entry
    storage_get, = (item for item in nodes(entry["body"])
                    if item.get("k") == "callInstance"
                    and item.get("localMethodDefinitionSlot") == stored_getter["localMethodDefinitionSlot"])
    assert storage_get["ownerType"] == {"t": "fqn", "name": stored_carrier["name"]}
    assert storage_get["ret"] == stored_getter["ret"] == {"t": "fqn", "name": "object"}
    storage = storage_get["recv"]
    assert storage["k"] == "new" and storage["localCtorIndex"] == 0
    assert storage["type"] == {"t": "fqn", "name": stored["name"], "args": [tv]}

proof = {"t": "fqn", "name": "roundtrip.dependentnative.ForeignBoundBase`1",
         "args": [{"t": "fqn", "name": "System.String"}], "assembly": "RoundtripProducer"}
bridge_owner = next(item for item in native["types"] if item["name"].endswith(".GenericNativeProofBridge"))
checked = next(item for item in bridge_owner["methods"] if item["name"] == "checked")
edges = [(method, edge) for method in bridge_owner["methods"]
         for edge in method.get("clrInterfaceImpls", [])]
interface_owners = {edge["owner"]["name"] for _, edge in edges}
carriers = [owner for owner in native["types"] if owner["name"] in interface_owners]
slots = {slot["localMethodDefinitionSlot"]: (carrier, slot) for carrier in carriers
         for slot in carrier["methods"] if "localMethodDefinitionSlot" in slot}
facts = member_payloads_in_owners(carriers)
# The carrier declaration with checked's exact origin is distinct from
# the read projection and from its constraint-only sibling.
selected = [(forwarder, edge, *slots[edge["localMethodDefinitionSlot"]]) for forwarder, edge in edges]
(forwarder, edge, bridge_carrier, slot), = (
    row for row in selected if facts[id(row[3])].get("origin", {}).get("sourceDeclaration") == checked["definitionKey"]
)
assert edge["owner"] == {"t": "fqn", "name": bridge_carrier["name"]}
assert bridge_carrier["vis"] == "internal"
assert edge["params"] == [parameter["type"] for parameter in slot["params"]] == [
    parameter["type"] for parameter in forwarder["params"]
]
call, = (call for call in nodes(forwarder["body"]) if call.get("k") == "callInstance")
assert call["localMethodDefinitionSlot"] == checked["localMethodDefinitionSlot"]
assert call.get("calleeParams", call["sig"]) == [parameter["type"] for parameter in checked["params"]]
assert slot["typeParams"] == forwarder["typeParams"] == checked["typeParams"]
assert proof in slot["typeParams"][0]["constraints"]
assert edge["arity"] == len(slot["typeParams"])
assert call["typeArgs"] == [{"t": "tv", "scope": "method", "i": index} for index in range(edge["arity"])]

bound_name = "roundtrip.dependentnative.ForeignBoundBase"
source_bound = {"t": "fqn", "name": bound_name + "$star", "assembly": "RoundtripProducer"}
for name in ("KotlinBoundOwner", "KotlinMethodBoundOwner"):
    owner = next(item for item in dependent["types"] if item["name"] == name)
    constraints = owner["typeParams"][1]["constraints"]
    assert source_bound in constraints
    assert {"t": "fqn", "name": bound_name + "`1", "assembly": "RoundtripProducer", "args": [
        {"t": "tv", "scope": "type", "i": 0}]} in constraints
    assert len(constraints) == len({json.dumps(row, sort_keys=True) for row in constraints})
method = next(item for item in dependent["methods"] if item["name"] == "callForeignKotlinBound")
assert {"t": "fqn", "name": bound_name + "`1", "assembly": "RoundtripProducer", "args": [
    {"t": "tv", "scope": "method", "i": 0}]} in method["typeParams"][1]["constraints"]
pure = next(item for item in dependent["methods"] if item["name"] == "sourceBoundOnly")
assert pure["typeParams"][1]["constraints"] == [source_bound]
print("native field addresses and demanded physical proofs stay exact; ordinary storage stays projected")
