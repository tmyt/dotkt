#!/usr/bin/env python3
"""Opaque generic results must retain their selected local or referenced declaration."""
import json
from pathlib import Path
import sys
from carrier_inspection import fixture_member_ref, fixture_method
from cir_operands import signature_value_type


def objects(node):
    if isinstance(node, dict):
        yield node
        for child in node.values():
            yield from objects(child)
    elif isinstance(node, list):
        for child in node:
            yield from objects(child)


def load(path):
    with open(path, encoding="utf-8") as stream:
        return json.load(stream)


def definition(document, identity):
    method, = (method for method in document["methods"] if method.get("definitionKey") == identity)
    return method


object_type = {"t": "fqn", "name": "System.Object"}


def cli_type(slot):
    if slot["t"] == "mod":
        return {**slot, "of": cli_type(slot["of"])}
    return object_type if slot == {"t": "fqn", "name": "object"} else slot


producer_bir, producer_cir, consumer_bir, consumer_cir = sys.argv[1:]
producer, emitted, bir, cir = map(load, (producer_bir, producer_cir, consumer_bir, consumer_cir))
source = {method["name"]: method for method in bir["methods"]}
local_id = source["read"]["declarationId"]
local = definition(cir, local_id)
external, = (method for method in producer["methods"] if method["name"] == "read")
external_entry = definition(emitted, external["declarationId"])
# The CLR facade can own the source spelling. Resolve the PE token from the
# physical declaration with the FIR key, not from that spelling.
reference = fixture_method(producer_cir, {"name": emitted["fileClass"]}, external_entry)

for caller, selected, entry in (("local", local_id, local), ("referenced", reference, external_entry)):
    declaration = next(node for node in objects(source[caller]["body"]) if node.get("k") == "var")
    assert declaration["init"]["target"]["declarationId"] == selected, declaration
    body = definition(cir, source[caller]["declarationId"])["body"]
    lowered = next(node for node in objects(body) if node.get("k") == "var")
    call, = (node for node in objects(lowered["init"]) if node.get("k") == "callStatic")
    assert cli_type(lowered["type"]) == cli_type(call["ret"]) == cli_type(entry["ret"]) == object_type, lowered
    assert call["method"] == entry["name"], call
    arity = len(entry["typeParams"])
    assert len(call["typeArgs"]) == arity, call
    if caller == "referenced":
        owner = declaration["init"]["target"]["ownerType"]
        assert owner["kotlinAssembly"] == "RoundtripProducer" and owner["name"] == producer["fileClass"], owner
        member = call["memberRef"]
        # The definition chosen by the BIR token owns the exact modifier
        # sequence, including the producer scope on its modifier TypeDefs.
        signature = fixture_member_ref(Path(producer_cir).parent.parent / "RoundtripProducer.dll",
                                       emitted["fileClass"], entry["name"])
        assert member == signature, member
        assert signature["genericArity"] == arity and signature["returnType"] == object_type, signature
        assert list(map(cli_type, call["sig"])) == signature["parameterTypes"], call
    else:
        assert call.get("owner") is None and call.get("memberRef") is None, call
        assert call["calleeOwner"]["name"] == cir["fileClass"], call
        assert call["localMethodDefinitionSlot"] == entry["localMethodDefinitionSlot"], call
        assert cli_type(call["calleeRet"]) == object_type, call
        effective_params = [cli_type(parameter["type"]) for parameter in entry["params"]]
        assert list(map(cli_type, call.get("calleeParams", call["sig"]))) == effective_params, call
        assert [cli_type(signature_value_type(slot)) for slot in call["sig"]] == [
            signature_value_type(slot) for slot in effective_params
        ], call
print("Opaque local and referenced results retain their distinct selected declarations: OK")
