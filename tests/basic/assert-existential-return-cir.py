#!/usr/bin/env python3
"""Assert that existential calls and generated capture storage state exact physical carriers."""

import json
import re
import sys
from functools import cache
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "roundtrip"))
from carrier_inspection import fixture_contracts


def objects(node):
    if isinstance(node, dict):
        yield node
        for value in node.values():
            yield from objects(value)
    elif isinstance(node, list):
        for value in node:
            yield from objects(value)


if len(sys.argv) != 3:
    raise SystemExit(
        "usage: assert-existential-return-cir.py <RuntimeTypes...cir.json> <metadata-inspector.dll>"
    )

with open(sys.argv[1], encoding="utf-8") as stream:
    root = json.load(stream)

@cache
def contracts(owner):
    return fixture_contracts(sys.argv[1], "DotKt.Tests.Basic.dll", owner, inspector=sys.argv[2])[owner]


def logical_return(method, owner=root["fileClass"]):
    return contracts(owner)[method["name"]]["ret"]

if any(node.get("generatedEqualsFieldRead") is not None for node in objects(root)):
    raise SystemExit("CIR: unconsumed generated-equality field-read fact")

physical = {"t": "fqn", "name": "RuntimeTypesExistentialFlow$star"}
carrier = {"t": "fqn", "name": "RuntimeTypesExistentialFusibleFlow$star"}
carrier_definition, = [item for item in root["types"] if item.get("name") == carrier["name"]]
fuse_slot, = [item for item in carrier_definition["methods"] if re.fullmatch(r"\$star\$fuse\$[0-9A-F]{32}", item["name"])]
fuse_slot_id = fuse_slot["localMethodDefinitionSlot"]


def selects_fuse_slot(call):
    return (call.get("k") == "callInstance" and call.get("ownerType") == carrier
            and call.get("method") == fuse_slot["name"] and call.get("localMethodDefinitionSlot") == fuse_slot_id)


semantic = {
    "t": "fqn",
    "name": "RuntimeTypesExistentialFlow",
    "args": [{"t": "tv", "scope": "method", "i": 0}],
    "producerRelative": True,
}

for method_name in (
    "runtimeTypesExactGenericUpcast",
    "runtimeTypesNullableExactGenericUpcast",
    "runtimeTypesGeneratedExactGenericUpcast",
):
    exact_upcasts = [
        method
        for method in root.get("methods", [])
        if isinstance(method, dict) and method.get("name") == method_name
    ]
    if len(exact_upcasts) != 1:
        raise SystemExit(f"found {len(exact_upcasts)} {method_name} methods, expected 1")
    exact_casts = [
        node
        for node in objects(exact_upcasts[0].get("body", []))
        if node.get("k") == "cast" and node.get("type") == physical
    ]
    if len(exact_casts) != 1:
        raise SystemExit(
            f"{method_name} did not retain its exact ordinary carrier target: {exact_casts!r}"
        )
    if exact_upcasts[0].get("ret") != physical or logical_return(exact_upcasts[0]) != semantic:
        raise SystemExit(f"{method_name} lost the physical/logical return distinction: {logical_return(exact_upcasts[0])!r}")

this_upcasts = [
    method
    for method in objects(root)
    if method.get("name") == "asFlow" and isinstance(method.get("body"), list)
]
this_target = {
    "t": "fqn",
    "name": "RuntimeTypesExistentialFlow",
    "args": [{"t": "tv", "scope": "type", "i": 0}],
    "producerRelative": True,
}
if len(this_upcasts) != 1 or not any(
    node.get("k") == "cast" and node.get("type") == physical
    for node in objects(this_upcasts[0].get("body", []))
):
    raise SystemExit(
        f"a this-based ordinary generic upcast did not retain its carrier: {this_upcasts!r}"
    )
if this_upcasts[0].get("ret") != physical or logical_return(this_upcasts[0], "RuntimeTypesExactThis") != this_target:
    raise SystemExit("a this-based generic upcast lost its complete logical return")

composed = [
    method
    for method in root.get("methods", [])
    if isinstance(method, dict) and method.get("name") == "runtimeTypesComposedUncheckedUpcast"
]
if len(composed) != 1:
    raise SystemExit(
        f"found {len(composed)} runtimeTypesComposedUncheckedUpcast methods, expected 1"
    )
composed_casts = [
    node.get("type", {}).get("name")
    for node in objects(composed[0].get("body", []))
    if node.get("k") == "cast"
    # Null-check comparisons and exception construction are not generic classifier casts.
    and node.get("type", {}).get("name") not in {"System.Object", "System.Exception"}
]
if sorted(composed_casts) != sorted([
    "RuntimeTypesExistentialFusibleFlow$star",
    "RuntimeTypesExistentialFlow$star",
]):
    raise SystemExit(
        "a composed unchecked cast reclassified its erased operand as exact: "
        f"{composed_casts!r}"
    )

for method_name in ("runtimeTypesFuse", "runtimeTypesFuseViaRealignedLocal"):
    methods = [
        method
        for method in root.get("methods", [])
        if isinstance(method, dict) and method.get("name") == method_name
    ]
    if len(methods) != 1:
        raise SystemExit(f"found {len(methods)} {method_name} methods, expected 1")

    calls = [
        node
        for node in objects(methods[0].get("body", []))
        if node.get("k") == "callInstance"
        and node.get("ownerType", {}).get("name")
        == "RuntimeTypesExistentialFusibleFlow$star"
    ]
    if len(calls) != 1:
        raise SystemExit(
            f"found {len(calls)} existential fuse calls in {method_name}, expected 1: {calls!r}"
        )

    call = calls[0]
    if not selects_fuse_slot(call) or call.get("ret") != physical:
        raise SystemExit(
            f"{method_name} does not state the exact physical slot result: {call!r}"
        )
    if call.get("dynRet") != physical or call.get("virtual") is not True:
        raise SystemExit(
            f"{method_name} is not an exact virtual physical dispatch: {call!r}"
        )

    casts = [
        node
        for node in objects(methods[0].get("body", []))
        if node.get("k") == "cast" and node.get("e") is call
    ]
    if len(casts) != 1:
        raise SystemExit(
            f"found {len(casts)} semantic projections in {method_name}, expected 1"
        )
    if casts[0].get("type") != physical or logical_return(methods[0]) != semantic:
        raise SystemExit(
            f"{method_name} does not retain its physical carrier and caller-framed Kotlin result: {casts[0]!r}"
        )

reference_methods = [
    method
    for method in root.get("methods", [])
    if isinstance(method, dict) and method.get("name") == "runtimeTypesFuseReference"
]
if len(reference_methods) != 1:
    raise SystemExit(
        f"found {len(reference_methods)} runtimeTypesFuseReference methods, expected 1"
    )

constructions = [
    node
    for node in objects(reference_methods[0].get("body", []))
    if node.get("k") == "newBoundDelegate" and node.get("recv", {}).get("k") == "new"
    and "localMethodDefinitionSlot" in node and node["recv"].get("type") == node.get("calleeOwner")
    and len(node["recv"].get("args", [])) == 1
    and node["recv"]["args"][0].get("type") == carrier
]
if len(constructions) != 1:
    raise SystemExit(
        f"found {len(constructions)} existential callable-reference closures, expected 1"
    )

closure_name = constructions[0]["calleeOwner"]["name"]
closures = [
    candidate
    for candidate in root.get("types", [])
    if isinstance(candidate, dict) and candidate.get("name") == closure_name
]
if len(closures) != 1:
    raise SystemExit(f"found {len(closures)} definitions for closure {closure_name!r}, expected 1")

closure = closures[0]
fields = closure.get("fields", [])
ctors = closure.get("ctors", [])
if (
    len(fields) != 1
    or fields[0].get("name") != "__recv"
    or fields[0].get("type") != carrier
    or len(ctors) != 1
    or len(ctors[0].get("params", [])) != 1
    or ctors[0]["params"][0].get("type") != carrier
):
    raise SystemExit(
        f"callable-reference capture, constructor, and field do not share the carrier: {closure!r}"
    )

invokes = [method for method in closure.get("methods", [])
           if method.get("localMethodDefinitionSlot") == constructions[0]["localMethodDefinitionSlot"]]
if len(invokes) != 1:
    raise SystemExit(f"found {len(invokes)} invoke methods on {closure_name}, expected 1")

# The factory owns the Kotlin result. Its implementation-only closure
# and SAM project the CLR value without publishing a second signature.
invoke = invokes[0]
returns = [node for node in invoke.get("body", []) if node.get("k") == "return"]
if len(returns) != 1 or returns[0].get("value", {}).get("k") != "cast":
    raise SystemExit(f"{closure_name}.invoke does not explicitly project its result: {invoke!r}")
projection = returns[0]["value"]
call = projection.get("e", {})
if (
    invoke.get("ret") != physical
    or logical_return(reference_methods[0]) != {"t": "fn", "suspend": False, "params": [], "ret": semantic}
    or "ret" in contracts(closure["nestedIn"] + "+" + closure_name)[invoke["name"]]
    or projection.get("type") != physical
    or not selects_fuse_slot(call)
    or call.get("ret") != physical
    or call.get("recv", {}).get("k") != "field"
    or call["recv"].get("name") != "__recv"
):
    raise SystemExit(
        f"{closure_name}.invoke does not call the physical slot and project to its semantic return: {invoke!r}"
    )

sam_factories = [
    method
    for method in root.get("methods", [])
    if isinstance(method, dict) and method.get("name") == "runtimeTypesFuseSam"
]
if len(sam_factories) != 1:
    raise SystemExit(f"found {len(sam_factories)} runtimeTypesFuseSam methods, expected 1")
sam_news = [node for node in objects(sam_factories[0].get("body", [])) if node.get("k") == "new"]
if len(sam_news) != 1:
    raise SystemExit(f"found {len(sam_news)} existential SAM constructions, expected 1")
sam_name = sam_news[0].get("type", {}).get("name")
sams = [candidate for candidate in root.get("types", []) if candidate.get("name") == sam_name]
if len(sams) != 1:
    raise SystemExit(f"found {len(sams)} definitions for SAM {sam_name!r}, expected 1")
sam = sams[0]
if (
    sam_news[0].get("localCtorIndex") != 0
    or sam_news[0].get("argTypes") != [carrier]
    or "memberRef" in sam_news[0]
    or len(sam.get("fields", [])) != 1
    or sam["fields"][0].get("type") != carrier
    or len(sam.get("ctors", [])) != 1
    or sam["ctors"][0].get("params", [{}])[0].get("type") != carrier
):
    raise SystemExit(f"SAM capture, constructor, and field do not share the carrier: {sam!r}")
sam_methods = [method for method in sam.get("methods", []) if method.get("name") == "fuse"]
if len(sam_methods) != 1:
    raise SystemExit(f"found {len(sam_methods)} fuse methods on {sam_name!r}, expected 1")
sam_returns = [node for node in sam_methods[0].get("body", []) if node.get("k") == "return"]
sam_projection = sam_returns[0].get("value", {}) if len(sam_returns) == 1 else {}
sam_call = sam_projection.get("e", {})
if (
    sam_projection.get("k") != "cast"
    or sam_projection.get("type") != physical
    or sam_methods[0].get("ret") != physical
    or logical_return(sam_factories[0]) != {**semantic, "name": "RuntimeTypesExistentialFuseSam"}
    or "ret" in contracts(sam["nestedIn"] + "+" + sam_name)["fuse"]
    or not selects_fuse_slot(sam_call)
    or sam_call.get("recv", {}).get("name") != "fusible"
):
    raise SystemExit(f"{sam_name}.fuse does not project the physical carrier call: {sam_methods[0]!r}")

suspend_factories = [
    method
    for method in root.get("methods", [])
    if isinstance(method, dict) and method.get("name") == "runtimeTypesFuseSuspend"
]
if len(suspend_factories) != 1:
    raise SystemExit(
        f"found {len(suspend_factories)} runtimeTypesFuseSuspend methods, expected 1"
    )
suspend_news = [
    node
    for node in objects(suspend_factories[0].get("body", []))
    if node.get("k") == "new"
    and "runtimeTypesFuseSuspend_lambda" in node.get("type", {}).get("name", "")
]
if len(suspend_news) != 1 or suspend_news[0].get("argTypes", [None])[0] != carrier:
    raise SystemExit(f"suspend-lambda construction does not take the carrier: {suspend_news!r}")
sm_name = suspend_news[0]["type"]["name"]
state_machines = [candidate for candidate in root.get("types", []) if candidate.get("name") == sm_name]
if len(state_machines) != 1:
    raise SystemExit(f"found {len(state_machines)} definitions for state machine {sm_name!r}, expected 1")
state_machine = state_machines[0]
capture_fields = [field for field in state_machine.get("fields", []) if field.get("name") == "cap$fusible"]
if (
    len(capture_fields) != 1
    or capture_fields[0].get("type") != carrier
    or state_machine.get("ctors", [{}])[0].get("params", [{}])[0].get("type") != carrier
):
    raise SystemExit(
        f"suspend-lambda capture, constructor, and field do not share the carrier: {state_machine!r}"
    )
invoke_suspends = [
    method for method in state_machine.get("methods", []) if method.get("name") == "invokeSuspend"
]
sm_calls = [
    node
    for node in objects(invoke_suspends[0].get("body", []) if len(invoke_suspends) == 1 else [])
    if selects_fuse_slot(node)
]
if (
    len(sm_calls) != 1
    or sm_calls[0].get("recv", {}).get("name") != "cap$fusible"
):
    raise SystemExit(f"{sm_name}.invokeSuspend does not call through the carrier: {invoke_suspends!r}")
sm_projections = [
    node
    for node in objects(invoke_suspends[0].get("body", []))
    if node.get("k") == "cast" and node.get("e") is sm_calls[0]
]
if len(sm_projections) != 1 or sm_projections[0].get("type") != physical:
    raise SystemExit(
        f"{sm_name}.invokeSuspend does not explicitly project its carrier result: {invoke_suspends[0]!r}"
    )

value_classes = [
    candidate
    for candidate in root.get("types", [])
    if candidate.get("name") == "RuntimeTypesExistentialValue"
]
if len(value_classes) != 1:
    raise SystemExit(
        f"found {len(value_classes)} RuntimeTypesExistentialValue declarations, expected 1"
    )
value_equals = [
    method for method in value_classes[0].get("methods", []) if method.get("name") == "Equals"
]
if len(value_equals) != 1:
    raise SystemExit(
        f"found {len(value_equals)} RuntimeTypesExistentialValue.Equals methods, expected 1"
    )
value_body = value_equals[0].get("body", [])
value_peer_fields = [
    node
    for node in objects(value_body)
    if node.get("k") == "field"
    and node.get("ownerType", {}).get("name") == "RuntimeTypesExistentialValue"
    and node.get("recv", {}).get("k") == "local"
]
if value_peer_fields:
    raise SystemExit(
        "generated value-class equality still reads a field through the exact generic owner: "
        f"{value_peer_fields!r}"
    )
value_peer_getters = [
    node
    for node in objects(value_body)
    if node.get("k") == "callInstance"
    and node.get("ownerType", {}).get("name") == "RuntimeTypesExistentialValue$star"
    and node.get("recv", {}).get("k") == "local"
    and node.get("ret", {}).get("name") == "System.Object"
]
if len(value_peer_getters) != 1 or value_peer_getters[0].get("virtual") is not True:
    raise SystemExit(
        "generated value-class equality must read its peer through one existential getter: "
        f"{value_peer_getters!r}"
    )

print(
    "existential calls and generated capture storage state physical carriers with explicit semantic projections"
)
