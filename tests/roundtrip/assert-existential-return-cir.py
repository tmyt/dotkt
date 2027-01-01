#!/usr/bin/env python3
"""Assert exact referenced existential result projection, including star-dependent nested carriers."""

import json
from pathlib import Path
import re
import sys
from carrier_inspection import fixture_member_ref, slot_payloads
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


if len(sys.argv) != 5:
    raise SystemExit("usage: assert-existential-return-cir.py <CrossModuleMetadataTests.bir.json> <CrossModuleMetadataTests.cir.json> <metadata-inspector.dll> <Starprojection.cir.json>")

with open(sys.argv[1], encoding="utf-8") as stream:
    source = json.load(stream)
with open(sys.argv[2], encoding="utf-8") as stream:
    root = json.load(stream)
with open(sys.argv[4], encoding="utf-8") as stream:
    producer = json.load(stream)

decoded_types = slot_payloads(((node, "retAttrs", "Return") for node in objects(root)
                               if "retAttrs" in node), sys.argv[3], documents=[root])


def return_types(method):
    return [decoded_types[id(attribute)]
            for attribute in method.get("retAttrs", [])
            if id(attribute) in decoded_types]


def imported_type(name):
    return {"t": "fqn", "name": name, "assembly": "RoundtripProducer"}


def static_reference(method):
    reference = fixture_member_ref(Path(sys.argv[4]).parent.parent / "RoundtripProducer.dll",
                                   producer["fileClass"], method, sys.argv[3])
    if reference["returnType"] == {"t": "fqn", "name": "System.Void"}:
        reference["returnType"] = {"t": "fqn", "name": "void"}
    return reference


def link_owner(reference):
    return {**reference["declaringType"], "assembly": reference["assembly"]} if reference else None


for owner, carrier in (("starprojection.ReferencedUseSiteBoundHolder`1", "starprojection.ReferencedUseSiteInvariant$star"),
                       ("LocalProjectedHolder", "LocalProjectedSink$star")):
    constructions = [node for node in objects(root) if node.get("k") == "new"
                     and node.get("type", {}).get("name") == owner]
    assert len(constructions) == 1, (owner, constructions)
    construction = constructions[0]
    # The owner has one projected argument. Kotlin must call its marked,
    # erased constructor, not the ordinary .NET overload taking !0.
    imported = owner.startswith("starprojection.")
    argument = imported_type(carrier) if imported else {"t": "fqn", "name": carrier}
    expected = {"t": "fqn", "name": owner, "args": [argument]}
    if imported:
        reference = construction["memberRef"]
        assert reference["assembly"] == "RoundtripProducer"
        assert construction["type"] == {**expected, "assembly": "RoundtripProducer"}
        assert reference["declaringType"] == expected
        parameter, = reference["parameterTypes"]
        assert parameter["m"]["assembly"] == "RoundtripProducer"
        assert parameter["of"] == {"t": "fqn", "name": "System.Object"}
        declaration, = (item for item in producer["types"] if item["name"] == owner.removesuffix("`1"))
        authored, = (item for item in declaration["ctors"] if item.get("definitionKey"))
        declared, = (slot["type"] for slot in authored["params"])
        assert declared["t"] == "mod" and declared["req"] is True
        assert declared["of"] in ({"t": "fqn", "name": "object"}, {"t": "fqn", "name": "System.Object"})
        assert parameter["m"] == {**declared["m"], "assembly": "RoundtripProducer"}
    else:
        assert construction["type"] == expected
        declaration = next(item for item in root["types"] if item["name"] == owner)
        constructor = declaration["ctors"][construction["localCtorIndex"]]
        parameter = constructor["params"][0]["type"]
        assert parameter["of"] == {"t": "fqn", "name": "object"}
        assert construction["argTypes"] == [parameter]
    assert parameter["t"] == "mod" and parameter["req"] is True
    assert parameter["m"]["t"] == "fqn" and "args" not in parameter["m"]

if any(node.get("_existentialResultProjection") is not None for node in objects(root)):
    raise SystemExit("CIR: unconsumed existential-result projection fact")

methods = [
    method
    for method in root.get("methods", [])
    if isinstance(method, dict) and method.get("name") == "fuseReferencedExistential"
]
if len(methods) != 1:
    raise SystemExit(f"found {len(methods)} fuseReferencedExistential methods, expected 1")

fuse_owner = imported_type("starprojection.ReferencedExistentialFusibleFlow$star")
fuse_carrier, = [owner for owner in producer["types"] if owner.get("name") == fuse_owner["name"]]
fuse_slot, = [method for method in fuse_carrier["methods"]
              if re.fullmatch(r"\$star\$fuse\$[0-9A-F]{32}", method["name"])]
calls = [
    node
    for node in objects(methods[0].get("body", []))
    if node.get("k") == "callInstance"
    and node.get("ownerType") == fuse_owner
]
if len(calls) != 1:
    raise SystemExit(f"found {len(calls)} referenced existential fuse calls, expected 1: {calls!r}")

call = calls[0]
physical = imported_type("starprojection.ReferencedExistentialFlow$star")
if call.get("method") != fuse_slot["name"] or call.get("ret") != physical:
    raise SystemExit(f"referenced call does not state the physical slot result: {call!r}")
member_ref = call.get("memberRef", {})
if (
    call.get("virtual") is not True
    or link_owner(member_ref) != fuse_owner
    or member_ref.get("name") != fuse_slot["name"]
    or member_ref.get("returnType") != physical
):
    raise SystemExit(f"referenced call/memberRef disagree with the physical slot: {call!r}")

casts = [
    node
    for node in objects(methods[0].get("body", []))
    if node.get("k") == "cast" and node.get("e") is call
]
if len(casts) != 1:
    raise SystemExit(f"found {len(casts)} semantic projections around referenced fuse, expected 1")

semantic = {
    "t": "fqn",
    "name": "starprojection.ReferencedExistentialFlow`1",
    "args": [{"t": "tv", "scope": "method", "i": 0}],
    "classifier": {"packageName": "starprojection", "ownerPath": [], "name": "ReferencedExistentialFlow"},
    "kotlinAssembly": "RoundtripProducer",
}
if casts[0].get("type") != physical or methods[0]["ret"] != physical:
    raise SystemExit(f"referenced result does not use the declared ordinary value carrier: {casts[0]!r}")
for method_name in ("fuseReferencedExistential", "exactReferencedExistentialUpcast"):
    source_method = next(method for method in source["methods"] if method["name"] == method_name)
    physical_method = next(method for method in root["methods"] if method["name"] == method_name)
    assert source_method["ret"] == semantic, (method_name, source_method["ret"])
    assert return_types(physical_method) == [semantic], (method_name, physical_method.get("retAttrs"))

referenced_exact = [
    method
    for method in root.get("methods", [])
    if isinstance(method, dict) and method.get("name") == "exactReferencedExistentialUpcast"
]
if len(referenced_exact) != 1:
    raise SystemExit(
        f"found {len(referenced_exact)} exactReferencedExistentialUpcast methods, expected 1"
    )
exact_casts = [
    node
    for node in objects(referenced_exact[0].get("body", []))
    if node.get("k") == "cast" and node.get("type") == physical
]
if not exact_casts:
    raise SystemExit(
        f"referenced generic upcast did not retain its declared value carrier: {exact_casts!r}"
    )

referenced_composed = [
    method
    for method in root.get("methods", [])
    if isinstance(method, dict) and method.get("name") == "composedReferencedExistentialUpcast"
]
if len(referenced_composed) != 1:
    raise SystemExit(
        f"found {len(referenced_composed)} composedReferencedExistentialUpcast methods, expected 1"
    )
composed_casts = [
    node.get("type", {}).get("name")
    for node in objects(referenced_composed[0].get("body", []))
    if node.get("k") == "cast"
    # Null-check comparisons and exception construction are not generic classifier casts.
    and node.get("type", {}).get("name") not in {"System.Object", "System.Exception"}
]
if set(composed_casts) != {
    "starprojection.ReferencedExistentialFusibleFlow$star",
    "starprojection.ReferencedExistentialFlow$star",
}:
    raise SystemExit(
        "referenced composed unchecked cast reclassified its erased operand as exact: "
        f"{composed_casts!r}"
    )

roundtrip_tests = [
    method
    for method in objects(root)
    if method.get("name") == "boundedStarProjectionRoundTrips"
    and isinstance(method.get("body"), list)
]
if len(roundtrip_tests) != 1:
    raise SystemExit(
        f"found {len(roundtrip_tests)} boundedStarProjectionRoundTrips methods, expected 1"
    )

body = roundtrip_tests[0]["body"]
forbidden_object_casts = [
    node
    for node in objects(body)
    if node.get("k") == "cast"
    and isinstance(node.get("type"), dict)
    and node["type"].get("name") == "starprojection.ReferencedStarNested`1"
    and node["type"].get("args") == [{"t": "fqn", "name": "System.Object"}]
]
if forbidden_object_casts:
    raise SystemExit(
        "referenced star-dependent results must not cast to Nested<object>: "
        f"{forbidden_object_casts!r}"
    )

nested_carrier = imported_type("starprojection.ReferencedStarNested$star")
nested_getters = [
    node
    for node in objects(body)
    if node.get("k") == "callInstance"
    and node.get("ownerType", {}).get("name")
    == "starprojection.ReferencedStarNestedCopy$star"
    and node.get("ret") == nested_carrier
]
if len(nested_getters) != 2:
    raise SystemExit(
        "referenced copy default and ordinary nested getter must return the exact carrier: "
        f"{nested_getters!r}"
    )
for nested_getter in nested_getters:
    member_ref = nested_getter.get("memberRef", {})
    if (
        nested_getter.get("virtual") is not True
        or link_owner(member_ref) != nested_getter.get("ownerType")
        or member_ref.get("returnType") != nested_carrier
    ):
        raise SystemExit(
            f"referenced nested getter/memberRef disagree with the carrier slot: {nested_getter!r}"
        )

nested_chained_locals = [
    node
    for node in body
    if isinstance(node, dict)
    and node.get("k") == "var"
    and node.get("type") == nested_carrier
    and isinstance(node.get("init"), dict)
    and node["init"].get("k") == "cast"
    and node["init"].get("type") == nested_carrier
    and any(candidate is nested_getter for candidate in objects(node["init"])
            for nested_getter in nested_getters)
]
if len(nested_chained_locals) != 1:
    raise SystemExit(
        "referenced nested getter followed by another owner-dependent result must retain the carrier: "
        f"{nested_chained_locals!r}"
    )

again_calls = [
    node
    for node in objects(body)
    if node.get("k") == "callInstance"
    and node.get("ownerType", {}).get("name") == "starprojection.ReferencedStarNested$star"
    and str(node.get("method", "")).startswith("$star$again$")
    and node.get("ret") == nested_carrier
]
if len(again_calls) != 3:
    raise SystemExit(f"all three captured/exact chained results must use the carrier: {again_calls!r}")
for again_call in again_calls:
    member_ref = again_call.get("memberRef", {})
    if (
        again_call.get("virtual") is not True
        or link_owner(member_ref) != again_call.get("ownerType")
        or member_ref.get("returnType") != nested_carrier
    ):
        raise SystemExit(f"chained result/memberRef disagree with the carrier slot: {again_call!r}")

value_getters = [
    node
    for node in objects(body)
    if node.get("k") == "callInstance"
    and node.get("ownerType", {}).get("name") == "starprojection.ReferencedStarNested$star"
    and node.get("ret", {}).get("name") == "System.Object"
]
if len(value_getters) != 3:
    raise SystemExit(
        f"referenced nested value use must bind through the existential carrier: {value_getters!r}"
    )
for value_getter in value_getters:
    value_ref = value_getter.get("memberRef", {})
    if (
        value_getter.get("virtual") is not True
        or link_owner(value_ref) != value_getter.get("ownerType")
        or value_ref.get("returnType") != value_getter.get("ret")
    ):
        raise SystemExit(
            f"referenced nested value/memberRef disagree with the physical slot: {value_getter!r}"
        )

mixed_calls = {}
for node in objects(body):
    if (
        node.get("k") != "callInstance"
        or node.get("ownerType", {}).get("name") != "starprojection.MixedBox$star"
    ):
        continue
    for source_name in ("capturedNested", "exactNested"):
        if str(node.get("method", "")).startswith(f"$star${source_name}$"):
            if source_name in mixed_calls:
                raise SystemExit(f"duplicate mixed {source_name} call: {node!r}")
            mixed_calls[source_name] = node
if set(mixed_calls) != {"capturedNested", "exactNested"}:
    raise SystemExit(f"mixed star/exact nested calls are incomplete: {mixed_calls!r}")
for method_name, mixed_call in mixed_calls.items():
    member_ref = mixed_call.get("memberRef", {})
    if (
        mixed_call.get("ret") != nested_carrier
        or mixed_call.get("virtual") is not True
        or link_owner(member_ref) != mixed_call.get("ownerType")
        or member_ref.get("returnType") != nested_carrier
    ):
        raise SystemExit(
            f"mixed nested call/memberRef must state the physical carrier slot: {mixed_call!r}"
        )

source_exact_nested = {
    "t": "fqn",
    "name": "starprojection.ReferencedStarNested`1",
    "args": [{"t": "fqn", "name": "kotlin.String"}],
    "classifier": {"packageName": "starprojection", "ownerPath": [], "name": "ReferencedStarNested"},
    "kotlinAssembly": "RoundtripProducer",
}
source_exact_locals = [node for node in objects(source) if node.get("k") == "var"
                       and any(call.get("k") == "callInstance" and call.get("method") == "exactNested"
                               for call in objects(node.get("init")))]
assert len(source_exact_locals) == 1 and source_exact_locals[0]["type"] == source_exact_nested
source_exact_call = next(call for call in objects(source_exact_locals[0]["init"])
                         if call.get("method") == "exactNested")
assert source_exact_call["sty"] == source_exact_nested
for source_name, projected_type in {
    "capturedNested": nested_carrier,
    "exactNested": nested_carrier,
}.items():
    mixed_call = mixed_calls[source_name]
    matching_locals = [
        node
        for node in body
        if isinstance(node, dict)
        and node.get("k") == "var"
        and node.get("type") == projected_type
        and isinstance(node.get("init"), dict)
        and any(candidate is mixed_call for candidate in objects(node["init"]))
    ]
    if len(matching_locals) != 1:
        raise SystemExit(
            f"{source_name} must remain {projected_type!r} through the chained call: {matching_locals!r}"
        )

def assert_referenced_variant_array(stem, carrier_name, minimum_ops):
    carrier = {"t": "array", "elem": imported_type(carrier_name)}
    new_name = f"new{stem}"
    write_name = f"write{stem}"
    calls = {
        node.get("method"): node
        for node in objects(body)
        if node.get("k") == "callStatic" and node.get("method") in (new_name, write_name)
    }
    if set(calls) != {new_name, write_name}:
        raise SystemExit(f"referenced variant-array calls are incomplete: {calls!r}")
    if (
        calls[new_name].get("ret") != carrier
        or calls[new_name].get("memberRef", {}).get("returnType") != carrier
        or calls[new_name].get("memberRef", {}).get("assembly") != "RoundtripProducer"
        or list(map(signature_value_type, calls[write_name]["sig"])) != [carrier]
        or calls[write_name]["memberRef"]["parameterTypes"] != calls[write_name]["sig"]
        or calls[write_name]["memberRef"] != static_reference(write_name)
    ):
        raise SystemExit(
            f"referenced {stem} signatures did not use one physical carrier: {calls!r}"
        )
    array_ops = [op for op, vector, _ in storage_accesses(roundtrip_tests[0], objects) if vector == carrier]
    if len(array_ops) < minimum_ops or set(array_ops) != {"readProjectedArray", "writeProjectedArray"}:
        raise SystemExit(
            f"referenced {stem} reads/writes did not retain the carrier: {array_ops!r}"
        )


assert_referenced_variant_array(
    "ReferencedCovariantClassArray",
    "starprojection.ReferencedCovariantArrayClass$star",
    6,
)
assert_referenced_variant_array(
    "ReferencedUnsafeArray",
    "starprojection.ReferencedUnsafeArrayValue$star",
    6,
)

# A referenced Kotlin class's declaration-site variance remains Kotlin metadata. The consuming module must use
# the producer's non-generic existential carrier at widened value boundaries without weakening exact constructor
# heads or trying to model the source variance as CLR class variance.
referenced_covariant_carrier = imported_type("starprojection.ReferencedCovariantArrayClass$star")
referenced_contravariant_carrier = imported_type("starprojection.ReferencedContravariantClass$star")

variant_constructions = [
    node
    for node in objects(body)
    if node.get("k") == "new"
    and node.get("type", {}).get("name") in {
        "starprojection.ReferencedCovariantArrayClass`1",
        "starprojection.ReferencedContravariantClass`1",
    }
]
expected_constructions = {
    ("starprojection.ReferencedCovariantArrayClass`1", "System.Int32"),
    ("starprojection.ReferencedCovariantArrayClass`1", "System.String"),
    ("starprojection.ReferencedContravariantClass`1", "System.Object"),
}
observed_constructions = {
    (node["type"]["name"], node["type"].get("args", [{}])[0].get("name"))
    for node in variant_constructions
}
if observed_constructions != expected_constructions:
    raise SystemExit(
        f"referenced variant class constructors lost their exact constructed heads: {observed_constructions!r}"
    )
for construction in variant_constructions:
    arguments = construction["type"]["args"]
    if len(arguments) != 1:
        raise SystemExit(f"referenced constructor must carry only its authored argument: {construction!r}")

variant_member_calls = [
    node
    for node in objects(body)
    if node.get("k") == "callInstance"
    and node.get("ownerType") in (referenced_covariant_carrier, referenced_contravariant_carrier)
]
if not variant_member_calls:
    raise SystemExit("referenced variant class members did not bind through existential carriers")
for variant_call in variant_member_calls:
    member_ref = variant_call.get("memberRef", {})
    if (
        variant_call.get("virtual") is not True
        or link_owner(member_ref) != variant_call.get("ownerType")
        or member_ref.get("returnType") != variant_call.get("ret")
        or member_ref.get("parameterTypes") != variant_call.get("sig", [])
    ):
        raise SystemExit(f"referenced variant carrier call/memberRef disagree: {variant_call!r}")

variant_static_calls = {
    node.get("method"): node
    for node in objects(body)
    if node.get("k") == "callStatic"
    and node.get("method") in {
        "readReferencedCovariantClass",
        "newReferencedCovariantClassAsAny",
    }
}
if set(variant_static_calls) != {
    "readReferencedCovariantClass",
    "newReferencedCovariantClassAsAny",
}:
    raise SystemExit(f"referenced variant boundary calls are incomplete: {variant_static_calls!r}")
read_call = variant_static_calls["readReferencedCovariantClass"]
new_call = variant_static_calls["newReferencedCovariantClassAsAny"]
if (
    list(map(signature_value_type, read_call["sig"])) != [referenced_covariant_carrier]
    or read_call["memberRef"]["parameterTypes"] != read_call["sig"]
    or read_call["memberRef"] != static_reference("readReferencedCovariantClass")
    or new_call.get("ret") != referenced_covariant_carrier
    or new_call.get("memberRef", {}).get("returnType") != referenced_covariant_carrier
):
    raise SystemExit(f"referenced variant boundaries did not use one physical carrier: {variant_static_calls!r}")

print("referenced existential results preserve exact and star-dependent physical projections")
