#!/usr/bin/env python3
"""Assert array storage, construction witnesses, and ordinary element-value carriers."""

import json
import re
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "roundtrip"))
from carrier_inspection import fixture_contracts
from cir_operands import signature_value_type
from projected_array_inspection import storage_accesses


def objects(node):
    if isinstance(node, dict):
        yield node
        for value in node.values():
            yield from objects(value)
    elif isinstance(node, list):
        for value in node:
            yield from objects(value)

def closure_bindings(body):
    return (node for node in objects(body)
            if node.get("k") == "newBoundDelegate" and node.get("recv", {}).get("k") == "new"
            and "localMethodDefinitionSlot" in node and node["recv"].get("type") == node.get("calleeOwner"))

if len(sys.argv) != 3:
    raise SystemExit("usage: assert-projected-covariant-array-cir.py <GenericsTests.cir.json> <metadata-inspector.dll>")

with open(sys.argv[1], encoding="utf-8") as stream:
    root = json.load(stream)



def method(name):
    matches = [item for item in root.get("methods", []) if item.get("name") == name]
    if len(matches) != 1:
        raise SystemExit(f"found {len(matches)} {name} methods, expected 1")
    return matches[0]


def type_def(name):
    matches = [item for item in root.get("types", []) if item.get("name") == name]
    if len(matches) != 1:
        raise SystemExit(f"found {len(matches)} {name} types, expected 1")
    return matches[0]


def check_static_parameter(declaration, expected):
    signature = [param["type"] for param in declaration.get("params", [])]
    if declaration.get("static") is not True or list(map(signature_value_type, signature)) != [expected]:
        raise SystemExit(f"{declaration['name']} has incorrect parameter storage: {signature!r}")
    calls = [node for node in objects(root) if node.get("k") == "callStatic" and node.get("method") == declaration["name"]]
    if not calls or any(call["localMethodDefinitionSlot"] != declaration["localMethodDefinitionSlot"]
                        or call.get("calleeParams", call["sig"]) != signature or call["sig"] != [expected]
                        for call in calls):
        raise SystemExit(f"{declaration['name']} call lost its selected declaration or operand shape")


def constructor_storage(holder):
    constructor, = holder["ctors"]
    signature = [param["type"] for param in constructor["params"]]
    creations = [node for node in objects(root) if node.get("k") == "new" and node.get("type") == fqn(holder["name"])]
    if not creations or any(creation["localCtorIndex"] != 0 or creation["argTypes"] != signature
                            for creation in creations):
        raise SystemExit(f"{holder['name']} construction lost its selected constructor signature")
    return list(map(signature_value_type, signature))


def array(element):
    return {"t": "array", "elem": element}


def fqn(name, *args):
    result = {"t": "fqn", "name": name}
    if args:
        result["args"] = list(args)
    return result


def selects_runtime_delegate(node, nominal):
    ctor = node.get("delegateCtorRef", {})
    return (node.get("funcType") == {**nominal, "assembly": "System.Runtime"}
            and ctor.get("kind") == "ctor" and ctor.get("name") == ".ctor"
            and ctor.get("assembly") == "System.Runtime" and ctor.get("declaringType") == nominal)


producer_carrier = fqn("Producer$star")
for method_name in (
    "exactCovariantProducerArray",
    "charSequenceProducerArray",
):
    declaration = method(method_name)
    if declaration.get("ret") != array(producer_carrier):
        raise SystemExit(f"{method_name} did not expose Producer$star[] physically: {declaration.get('ret')!r}")
    allocations = [
        node
        for node in objects(declaration.get("body", []))
        if node.get("k") in ("newArray", "newArrayInit")
    ]
    if len(allocations) != 1 or allocations[0].get("elem") != producer_carrier:
        raise SystemExit(f"{method_name} did not allocate Producer$star[]: {allocations!r}")

# The literal initializer produces each value in the loop and stores through the projected vector.
initialized = method("initializedProjectedProducerArray")
initialized_nodes = list(objects(initialized["body"]))
allocations = [(node["k"], node.get("elem")) for node in initialized_nodes
               if node.get("k") in ("newArray", "newArraySized", "newArrayInit")]
if initialized.get("ret") != array(producer_carrier) or allocations != [("newArraySized", producer_carrier)]:
    raise SystemExit(f"literal initializer did not allocate and return a sized Producer$star[]: {allocations!r}")
if any(node.get("k") in ("newDelegate", "newBoundDelegate", "delegateInvoke") for node in initialized_nodes):
    raise SystemExit("literal Array(size) initializer was materialized as a delegate")
loops = [node for node in initialized_nodes if node.get("k") == "while"]
loop_ops = [op for loop in loops for op, _, _ in storage_accesses({"body": loop["body"]}, objects)]
# Resolve the vector using the whole method: its slot is declared outside the loop.
accesses = [(op, vector) for op, vector, _ in storage_accesses(initialized, objects)]
if len(loops) != 1 or loop_ops != ["writeProjectedArray"] or accesses != [
    ("writeProjectedArray", array(producer_carrier))
]:
    raise SystemExit(f"initializer loop did not write to projected Producer$star[]: {loop_ops!r}, {accesses!r}")

writable_parameter = method("writeProjectedProducerParameter")
check_static_parameter(writable_parameter, array(producer_carrier))
parameter_writes = [(vector, receiver) for op, vector, receiver in storage_accesses(writable_parameter, objects)
                    if op == "writeProjectedArray"]
parameter_operand = {"k": "local", "operand": {"kind": "argument", "index": 0}}
if parameter_writes != [(array(producer_carrier), parameter_operand)] * 2:
    raise SystemExit(f"expected two projected writes to Producer$star[] argument 0: {parameter_writes!r}")

writable_storage = method("mutableProjectedProducerStorage")
sized_allocations = [
    node for node in objects(writable_storage.get("body", [])) if node.get("k") == "newArraySized"
]
if len(sized_allocations) != 3 or any(node.get("elem") != producer_carrier for node in sized_allocations):
    raise SystemExit(f"sized projected arrays did not allocate Producer$star[]: {sized_allocations!r}")
writable_ops = list(storage_accesses(writable_storage, objects))
if {op for op, _, _ in writable_ops} != {"readProjectedArray", "writeProjectedArray"} or any(
        vector != array(producer_carrier) for _, vector, _ in writable_ops):
    raise SystemExit(f"projected array storage operations did not use Producer$star: {writable_ops!r}")
helper_methods = type_def("ProjectedArrayHelper")["methods"]
helper_read, = [slot for slot in helper_methods if slot.get("name") == "first"]
for facade, declarations, kind, owner in (
    (method("firstProjectedValue"), root["methods"], "callStatic", root["fileClass"]),
    (helper_read, helper_methods, "callInstance", "ProjectedArrayHelper"),
):
    # A CLR-facing facade can have a different name and frame from the
    # Kotlin operation. Use its forwarder's local MethodDef selection.
    forwards = [node for node in objects(facade["body"])
                if node.get("k") == kind and "localMethodDefinitionSlot" in node]
    if len(forwards) != 1:
        raise SystemExit(f"{facade['name']} did not forward to a unique Kotlin operation: {forwards!r}")
    slot = forwards[0]["localMethodDefinitionSlot"]
    target, = [item for item in declarations if item.get("localMethodDefinitionSlot") == slot]
    calls = [node for node in objects(writable_storage["body"])
             if node.get("k") == kind and node.get("localMethodDefinitionSlot") == slot]
    # The logical, generic-value storage and array-component slots all close over the carrier.
    frame = [producer_carrier] * 3
    open_t = {"t": "tv", "scope": "method", "i": 0}
    owner_key = "calleeOwner" if kind == "callStatic" else "ownerType"
    if (len(calls) != 1 or calls[0].get(owner_key) != fqn(owner)
            or len(facade["typeParams"]) != 1 or len(target["typeParams"]) != len(frame)
            or forwards[0].get("typeArgs") != [open_t] * len(frame) or calls[0].get("typeArgs") != frame
            or target.get("ret") != fqn("object") or calls[0].get("ret") != fqn("object")
            or calls[0].get("calleeRet") != target["ret"]):
        raise SystemExit(f"generic projected-array read did not bind the selected Producer$star slot: {calls!r}")

holders = [item for item in root.get("types", []) if item.get("name") == "ProjectedProducerArrayHolder"]
if len(holders) != 1:
    raise SystemExit(f"found {len(holders)} projected array holders, expected 1")
holder = holders[0]
holder_slots = [field.get("type") for field in holder.get("fields", [])]
holder_slots += [prop.get("type") for prop in holder.get("properties", [])]
holder_slots += constructor_storage(holder)
if not holder_slots or any(slot != array(producer_carrier) for slot in holder_slots):
    raise SystemExit(f"projected array holder slots did not use Producer$star[]: {holder_slots!r}")

consumer_carrier = fqn("Consumer$star")
contravariant_storage = method("mutableContravariantConsumerStorage")
contravariant_ops = [
    node
    for node in objects(contravariant_storage.get("body", []))
    if node.get("k") in ("newArraySized", "arrayGet", "arraySet")
]
logical_ops = list(storage_accesses(contravariant_storage, objects))
if (not contravariant_ops or any(node.get("elem") != consumer_carrier for node in contravariant_ops)
        or [op for op, _, _ in logical_ops].count("readProjectedArray") != 2
        or [op for op, _, _ in logical_ops].count("writeProjectedArray") != 2
        or any(vector != array(consumer_carrier) for _, vector, _ in logical_ops)):
    raise SystemExit(f"contravariant array storage operations did not use Consumer$star: {contravariant_ops!r}")

unsafe = method("unsafeVarianceProducerArray")
unsafe_carrier = fqn("UnsafeProducer$star")
if unsafe.get("ret") != array(unsafe_carrier):
    raise SystemExit(f"unsafe variance was emitted as CLR covariance: {unsafe.get('ret')!r}")

covariant_class = method("covariantClassArray")
covariant_carrier = fqn("CovariantValue$star")
if covariant_class.get("ret") != array(covariant_carrier):
    raise SystemExit(f"Kotlin class variance was mistaken for CLR class variance: {covariant_class.get('ret')!r}")

# Declaration-site variance on a Kotlin class is source-level substitutability, not CLR class variance. Every
# widened value slot therefore uses the declaration's existential interface, while allocations retain the exact
# constructed class whose constructor is being invoked.
widening = method("covariantClassWidening")
widening_nodes = list(objects(widening.get("body", [])))
expected_carriers = {
    "CovariantValue$star",
    "PrivateCovariantValue$star",
    "ContravariantAction$star",
}
observed_carriers = {
    node.get("type", {}).get("name")
    for node in widening_nodes
    if node.get("k") == "var" and node.get("type", {}).get("name") in expected_carriers
}
if observed_carriers != expected_carriers:
    raise SystemExit(f"variant class values did not use their existential carriers: {observed_carriers!r}")

expected_constructions = {
    ("CovariantValue", "System.Int32"),
    ("CovariantValue", "System.String"),
    ("PrivateCovariantValue", "System.Int32"),
    ("ContravariantAction", "System.Object"),
}
observed_constructions = {
    (node.get("type", {}).get("name"), node.get("type", {}).get("args", [{}])[0].get("name"))
    for node in widening_nodes
    if node.get("k") == "new"
    and node.get("type", {}).get("name") in {
        "CovariantValue",
        "PrivateCovariantValue",
        "ContravariantAction",
    }
}
if observed_constructions != expected_constructions:
    raise SystemExit(f"variant class constructors lost their exact constructed heads: {observed_constructions!r}")

carrier_calls = [
    node
    for node in widening_nodes
    if node.get("k") == "callInstance" and node.get("ownerType", {}).get("name") in expected_carriers
]
if not carrier_calls or any(node.get("ownerType", {}).get("args") for node in carrier_calls):
    raise SystemExit(f"variant class members did not bind through non-generic carriers: {carrier_calls!r}")

holder_types = [item for item in root.get("types", []) if item.get("name") == "CovariantValueHolder"]
if len(holder_types) != 1:
    raise SystemExit(f"found {len(holder_types)} CovariantValueHolder declarations, expected 1")
holder_type = holder_types[0]
holder_value_slots = [field.get("type") for field in holder_type.get("fields", [])]
holder_value_slots += [prop.get("type") for prop in holder_type.get("properties", [])]
holder_value_slots += constructor_storage(holder_type)
if not holder_value_slots or any(slot != covariant_carrier for slot in holder_value_slots):
    raise SystemExit(f"variant class declaration slots did not use CovariantValue$star: {holder_value_slots!r}")

user_named_lexical = method("userNamedLexicalVariance")
check_static_parameter(user_named_lexical, covariant_carrier)

# A declaration-site variant class is existential only in value slots. Lexical receivers, hidden inner-class outer
# slots, and suspend-lambda storage retain the exact constructed owner; all producer-only role markers are gone by CIR.
transient_leaks = [
    node
    for node in objects(root)
    if "outer" in node or "delegationOuterSlot" in node
]
if transient_leaks:
    raise SystemExit(f"lexical-receiver BIR facts leaked into CIR: {transient_leaks[:3]!r}")

owner_tv = fqn("VariantLexicalOwner", {"t": "tv", "scope": "type", "i": 0})
reader = type_def("VariantLexicalOwner.Reader")
outer_fields = [field for field in reader.get("fields", []) if field.get("name") == "__outer"]
if len(outer_fields) != 1 or outer_fields[0].get("type") != owner_tv:
    raise SystemExit(f"inner class lost its exact lexical owner field: {outer_fields!r}")
if any(ctor.get("params", [{}])[0].get("type") != owner_tv for ctor in reader.get("ctors", [])):
    raise SystemExit(f"inner constructors lost their exact lexical owner parameter: {reader.get('ctors')!r}")

through_local = next(item for item in type_def("VariantLexicalOwner").get("methods", [])
                     if item.get("name") == "readerThroughLocal")
# The public typed entry forwards to the selected Kotlin body. Follow its
# exact local MethodDef, not a compiler-reserved spelling or an overload.
forward, = [node for node in objects(through_local["body"]) if node.get("k") == "callInstance"]
if through_local["ret"] != owner_tv["args"][0] or forward.get("ownerType") != owner_tv:
    raise SystemExit("the typed entry lost the exact lexical receiver or its result binder")
implementation, = [item for item in type_def("VariantLexicalOwner")["methods"]
                   if item.get("localMethodDefinitionSlot") == forward["localMethodDefinitionSlot"]]
through_nodes = list(objects(implementation["body"]))
if not any(node.get("k") == "var" and node.get("type") == owner_tv for node in through_nodes):
    raise SystemExit("an immutable alias of lexical this was widened to the existential carrier")
if not any(node.get("k") == "new" and node.get("argTypes", [None])[0] == owner_tv
           for node in through_nodes):
    raise SystemExit("inner construction through a lexical-this alias lost its exact outer descriptor")

widened_local = next(item for item in type_def("VariantLexicalOwner").get("methods", [])
                     if item.get("name") == "readerThroughWidenedLocal")
widened_nodes = list(objects(widened_local.get("body", [])))
factory_owner = fqn("VariantLexicalOwner$star")
factory_slot, = [slot for slot in type_def(factory_owner["name"])["methods"]
                 if not slot.get("params") and re.fullmatch(r"\$star\$new\$.*\$[0-9A-F]{32}", slot["name"])]


def selects_reader_factory(node):
    return (node.get("k") == "callInstance" and node.get("ownerType") == factory_owner
            and node.get("method") == factory_slot["name"]
            and node.get("localMethodDefinitionSlot") == factory_slot["localMethodDefinitionSlot"])


if not any(node.get("k") == "var" and node.get("type") == factory_owner
           for node in widened_nodes):
    raise SystemExit("an explicitly widened lexical-this alias did not use the existential carrier")
if not any(selects_reader_factory(node) for node in widened_nodes):
    raise SystemExit("inner construction through an explicitly widened alias did not use its existential factory")

regular_reader = next(item for item in type_def("VariantLexicalOwner").get("methods", [])
                      if item.get("name") == "regularReader")
# The returned delegate can wrap the source lambda. Only the source lambda
# captures the lexical receiver; the publication adapter captures the delegate.
regular_closures = [node for node in closure_bindings(regular_reader.get("body", []))
                    if any(capture.get("k") == "this" for capture in node["recv"].get("args", []))]
if len(regular_closures) != 1:
    raise SystemExit(f"variant lexical regular reader produced {len(regular_closures)} receiver-capturing closures")
regular_closure = type_def(regular_closures[0]["calleeOwner"]["name"])
regular_outer_fields = [field for field in regular_closure.get("fields", []) if field.get("name") == "__outer"]
if len(regular_outer_fields) != 1 or regular_outer_fields[0].get("type") != owner_tv:
    raise SystemExit(f"ordinary lambda lost its exact lexical receiver field: {regular_outer_fields!r}")
regular_calls = [node for node in objects(regular_closure.get("methods", [])) if node.get("k") == "callInstance"]
if not any(node.get("ownerType") == owner_tv for node in regular_calls):
    raise SystemExit(f"ordinary lambda rebound lexical member calls through a carrier: {regular_calls!r}")

lambda_sm = type_def("VariantLexicalOwner_suspendedReader_lambda1$sm")
sm_outer_fields = [field for field in lambda_sm.get("fields", []) if field.get("name") == "cap$__outer"]
if len(sm_outer_fields) != 1 or sm_outer_fields[0].get("type") != owner_tv:
    raise SystemExit(f"suspend lambda lost its exact lexical receiver field: {sm_outer_fields!r}")
sm_calls = [node for node in objects(lambda_sm.get("methods", [])) if node.get("k") == "callInstance"]
if not any(node.get("ownerType") == owner_tv for node in sm_calls):
    raise SystemExit(f"suspend lambda rebound lexical member calls through a carrier: {sm_calls!r}")

variant_use = method("variantLexicalOwners")
factory_calls = [
    node for node in objects(variant_use.get("body", []))
    if selects_reader_factory(node)
]
if len(factory_calls) != 1:
    raise SystemExit(f"inner construction through a variant value slot did not use its existential factory: {factory_calls!r}")

generated_collision = method("userNamedGeneratedLexicalVariance")
# Inspect the source lambda, not its outer Unit-to-object delegate adapter.
closures = [node for node in closure_bindings(generated_collision.get("body", []))
            if selects_runtime_delegate(node, fqn("System.Action"))]
if len(closures) != 1:
    raise SystemExit(f"generated lexical-name collision fixture produced {len(closures)} closures")
collision_closure = type_def(closures[0]["calleeOwner"]["name"])
collision_locals = [node.get("type") for node in objects(collision_closure.get("methods", []))
                    if node.get("k") == "var"]
if covariant_carrier not in collision_locals:
    raise SystemExit(f"a user __outer local in a generated frame was mistaken for lexical this: {collision_locals!r}")

invariant = method("invariantProjectedValue")
invariant_carrier = fqn("InvariantValue$star")
parameters = invariant.get("params", [])
if len(parameters) != 1 or signature_value_type(parameters[0]["type"]) != {**fqn("System.Array"), "assembly": "System.Runtime"}:
    raise SystemExit(f"projected array did not retain open component storage: {parameters!r}")
invariant_nodes = list(objects(invariant.get("body", [])))
if not any(node.get("k") == "cast" and node.get("type") == invariant_carrier for node in invariant_nodes):
    raise SystemExit("projected invariant element access lost its ordinary value carrier")
getters = [node for node in invariant_nodes if node.get("k") == "callInstance"
           and node.get("ownerType") == invariant_carrier and node.get("sig") == []]
if len(getters) != 1 or getters[0].get("ret") not in (fqn("object"), fqn("System.Object")):
    raise SystemExit(f"projected invariant element lost its exact carrier getter: {getters!r}")
if not any(node.get("k") == "cast" and node.get("type") == fqn("System.String")
           and node.get("e") is getters[0] for node in invariant_nodes):
    raise SystemExit("the invariant element's declared String result was not checked at use")
owner = root["fileClass"]
methods = fixture_contracts(sys.argv[1], "DotKt.Tests.Basic.dll", owner, inspector=sys.argv[2])[owner]
logical_parameters = [methods[invariant["name"]]["parameters"]["1"]]
if logical_parameters != [array({"t": "projection", "variance": "out",
                                 "of": {**fqn("InvariantValue", fqn("kotlin.String")),
                                        "producerRelative": True}})]:
    raise SystemExit(f"projected invariant element lost its complete Kotlin type: {logical_parameters!r}")

print("projected arrays preserve storage witnesses and use typed ordinary element carriers")
