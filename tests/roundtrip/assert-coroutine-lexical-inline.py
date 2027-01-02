"""Require actual imported inline receiver aliases/captures to share their operational carrier."""
import json
import sys
from pathlib import Path

from carrier_inspection import member_payloads
from cir_operands import kotlin_body, objects as walk


producer, source, consumer = [json.loads(Path(path).read_text()) for path in sys.argv[1:]]
owner = "roundtrip.coroutinelexicalself.LexicalInlineOwner"
methods = ("aliasValue", "closureValue")
declaration, = [node for node in producer["types"] if node.get("name") == owner]
projection, = [node for node in producer["types"] if node.get("name") == owner + "$star"]
members = member_payloads(projection)
# This fixture has one property. Its projected getter and inline wrappers
# have allocated physical names; identify the slots on the producer.
value_getter, = [node for node in projection["methods"]
                 if members[id(node)].get("accessor") and not node.get("params")]
for name in methods:
    entry, = [node for node in declaration["methods"] if node.get("name") == name]
    method = kotlin_body(declaration, entry)
    assert any(attr.get("attr", {}).get("name", "").endswith(".KotlinBodyAttribute")
               for attr in method.get("attrs", [])), f"missing producer inline payload: {name}"
    calls = [node for node in walk(source) if node.get("k") == "callInline"
             and node.get("callee") == f"{owner}.{name}"]
    assert len(calls) == 2, f"missing Result/Continuation source inline calls: {name}"
    wrapper, = [node for node in projection["methods"]
                if members[id(node)].get("projection") == method["definitionKey"]]
    assert not any(node.get("method") in (name, method["name"], wrapper["name"])
                   for node in walk(consumer)), f"ordinary wrapper call remains: {name}"

carrier = {"t": "fqn", "name": owner + "$star", "assembly": "RoundtripProducer"}
capture_fields = [(declaration, field) for declaration in consumer["types"]
                  for field in declaration.get("fields", []) if field.get("type") == carrier]
assert len(capture_fields) == 2, "spliced closure receiver fields did not retain their operational carrier"
captures = {declaration["name"]: (declaration, field) for declaration, field in capture_fields}


def carrier_getters(body):
    return [node for node in walk(body) if node.get("k") == "callInstance"
            and node.get("method") == value_getter["name"] and node.get("ownerType") == carrier]


def read_carrier(value, slots):
    assert value["k"] == "local" and value["operand"]["kind"] == "local", value
    declaration = slots[value["operand"]["index"]]
    assert declaration["type"] == carrier, declaration
    return declaration


used_captures = set()
for caller in ("inlineImportedContinuation", "importedContinuationValuesRetainContextAndResultDispatch"):
    method, = [node for node in walk(consumer) if node.get("name") == caller and "body" in node]
    body = method["body"]
    slots = {node["slot"]: node for node in walk(body) if node.get("k") == "var"}
    getter, = carrier_getters(body)
    alias = read_carrier(getter["recv"], slots)
    alias_receiver = read_carrier(alias["init"], slots)
    source_receiver = read_carrier(alias_receiver["init"], slots)
    assert source_receiver["init"]["k"] == "new", source_receiver

    new, = [node for node in walk(body)
            if node.get("k") == "new" and node.get("type", {}).get("name") in captures]
    closure, field = captures[new["type"]["name"]]
    used_captures.add(closure["name"])
    field_slot = field["localFieldDefinitionSlot"]
    closure_getter, = carrier_getters(closure["methods"])
    assert closure_getter["recv"]["k"] == "field" and closure_getter["recv"]["localFieldDefinitionSlot"] == field_slot
    ctor = closure["ctors"][new["localCtorIndex"]]
    store, = [node for node in walk(ctor["body"]) if node.get("k") == "setField"
              and node.get("localFieldDefinitionSlot") == field_slot]
    assert store["value"]["k"] == "local" and store["value"]["operand"]["kind"] == "argument", store
    capture_index = store["value"]["operand"]["index"]
    assert ctor["params"][capture_index]["type"] == new["argTypes"][capture_index] == carrier
    closure_receiver = read_carrier(new["args"][capture_index], slots)
    assert read_carrier(closure_receiver["init"], slots) is source_receiver, caller
    assert len({node["slot"] for node in (alias, alias_receiver, closure_receiver, source_receiver)}) == 4, caller
assert len(used_captures) == 2 and used_captures == captures.keys(), "Result and Continuation must each splice their own receiver capture"

assert not any(node.get("t") == "fqn" and node.get("name") == owner for node in walk(consumer)), \
    "a constructed source owner leaked into an operational consumer slot"
print("both imported inline aliases/closures splice with consistent Result/Continuation receiver carriers")
