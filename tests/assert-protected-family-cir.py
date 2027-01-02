#!/usr/bin/env python3
"""Require the reviewed family-access fixtures to retain real direct edges and receiver frames."""
import json
import sys
from pathlib import Path

from roundtrip.cir_operands import kotlin_body

mode, directory = sys.argv[1:]

def walk(node):
    if isinstance(node, dict):
        yield node
        for value in node.values():
            yield from walk(value)
    elif isinstance(node, list):
        for value in node:
            yield from walk(value)

def require(condition, message):
    if not condition:
        raise AssertionError(message)

filename = "ExplicitFieldSlotTests" if mode == "fields" else "ProtectedDefaultAccessTests" if mode == "native" else "ProtectedFamilyAccessTests" if mode != "producer" else "ProtectedFamilyAccess"
if mode == "storage":
    filename = "ProjectedProtectedStorageCases"
path = Path(directory) / (filename + ".cir.json")
require(path.is_file(), f"Missing actual emitted CIR: {path}")
document = json.loads(path.read_text())
types = {node["name"]: node for node in document.get("types", [])}
imported_family_base = "roundtrip.protectedfamily.FamilyBase`1"

if mode == "fields":
    declaration = types["ProtectedFieldSlotSubclass"]
    expected = {"kind": "field", "assembly": "FieldSlotBase",
                "declaringType": {"t": "fqn", "name": "ExplicitFieldSlots.ProtectedFieldBase"},
                "name": "Value", "genericArity": 0,
                "returnType": {"t": "fqn", "name": "System.String"}}
    for method_name, kind in [("read", "field"), ("write", "setFieldExpr")]:
        method, = [method for method in declaration["methods"] if method["name"] == method_name]
        field, = [node for node in walk(method["body"]) if node.get("k") == kind and node.get("name") == "Value"]
        require(field.get("memberRef") == expected, "Protected field changed to a same-named interface slot")
        owner = dict(expected["declaringType"], assembly=expected["assembly"])
        require(field.get("ownerType") == owner and field.get("recv") == {"k": "this"},
                "Protected field lost its exact declaring owner/receiver")
        require(field.get("member") != "accessor" and "accessor" not in field, "Field reclassified as a property")
elif mode == "storage":
    prefix = "roundtriptests.protectedfamily."
    native = types[prefix + "ProjectedNativeField"]
    constrained = types[prefix + "ConstrainedStorage$projected"]
    kotlin = types[prefix + "ProjectedKotlinField"]
    decls = {method["localMethodDefinitionSlot"]: (owner, method)
             for owner in types.values() for method in owner.get("methods", [])
             if "localMethodDefinitionSlot" in method}
    def slot(owner, field, kind, byref, declaring_owner):
        matches = [(method, impl) for method in owner["methods"]
                   if method.get("vis") == "private"
                   and (method.get("ret", {}).get("t") == "byRef") == byref
                   and any(node.get("k") == kind and node.get("recv") == {"k": "this"}
                           and node.get("memberRef", {}).get("name") == field
                           and node.get("memberRef", {}).get("declaringType", {}).get("name") == declaring_owner
                           for node in walk(method.get("body", [])))
                   for impl in method.get("clrInterfaceImpls", [])]
        require(len(matches) == 1, f"Missing selected storage MethodImpl for {owner['name']}.{field}")
        _, implementation = matches[0]
        exact = implementation["localMethodDefinitionSlot"]
        contract, declaration = decls[exact]
        require(contract.get("kind") == "interface" and declaration.get("vis") == "internal",
                f"{field} should use an internal storage contract")
        return exact
    native_base = "ProtectedDefaultAccess.GenericBase`1"
    read = slot(native, "Value", "field", False, native_base)
    write = slot(native, "Value", "setField", False, native_base)
    address = slot(native, "Value", "field", True, native_base)
    fixed = slot(native, "Frozen", "field", False, native_base)
    counter = slot(native, "Counter", "field", True, native_base)
    raw = slot(kotlin, "raw", "field", True, imported_family_base)
    constrained_address = slot(constrained, "Value", "field", True, native_base)
    require(not any(param.get("constraints") for param in decls[constrained_address][0].get("typeParams", [])),
            "Storage address contract copied unrelated owner constraints")
    def calls(owner, method, target, count=1):
        edges = [node for row in owner["methods"] if row["name"] == method
                 for node in walk(row.get("body", []))
                 if node.get("k") == "callInstance" and node.get("localMethodDefinitionSlot") == target]
        require(len(edges) == count, f"{owner['name']}.{method} did not preserve selected storage dispatch")
    calls(native, "readAcross", read)
    calls(native, "writeAcross", write)
    calls(native, "verifyAddressAcross", address, 2)
    calls(native, "fixedRead", fixed)
    calls(kotlin, "updateOther", raw)
    require(any(node.get("k") == "callInstance" and node.get("localMethodDefinitionSlot") == read
                for owner in types.values() if owner.get("nestedIn") == native["name"]
                for method in owner.get("methods", []) if method["name"] == "invoke"
                for node in walk(method.get("body", []))),
            "Captured protected read did not retain the lexical owner's storage slot")
    machine, = [owner for name, owner in types.items() if name.endswith("ProjectedNativeField_changeAfterSuspend$sm")]
    calls(machine, "invokeSuspend", counter, 2)
    require(all(field.get("type", {}).get("t") != "byRef" for field in machine.get("fields", [])),
            "Suspended field address was stored instead of being recomputed")
elif mode == "native":
    owner = "ProtectedFamilySignature.Base`1"
    token = {"t": "fqn", "name": owner + "+Token", "args": [{"t": "tv", "scope": "type", "i": 0}],
             "assembly": "InteropProducer"}
    members = [node["memberRef"] for node in walk(document) if isinstance(node.get("memberRef"), dict)
               and node["memberRef"].get("declaringType", {}).get("name") == owner]
    require(any(member.get("name") == "MakeToken" and member.get("returnType") == token for member in members),
            "Native protected nested return no longer has its exact direct member")
    require(any(member.get("name") == "Describe" and member.get("parameterTypes") == [token] for member in members),
            "Native protected nested parameter no longer has its exact direct member")
    require(any(member.get("name") == "Saved" and member.get("returnType") == token for member in members),
            "Native protected nested field no longer has its exact direct member")
else:
    require(mode in ("basic", "producer", "consumer"), f"Unknown fixture mode: {mode}")
    derived = {"basic": "FamilyOuter.Derived", "producer": "roundtrip.protectedfamily.FamilyDerived",
               "consumer": "roundtriptests.protectedfamily.ImportedFamily"}[mode]
    base = "FamilyOuter.Base" if mode == "basic" else "roundtrip.protectedfamily.FamilyBase"
    selected_base = imported_family_base if mode == "consumer" else base
    require(derived in types, f"Missing actual derived declaration: {derived}")
    own_methods = types[derived].get("methods", [])
    if mode == "consumer":
        across, = [m for m in own_methods if m["name"] == "incrementAcrossBound"]
        access = [node["memberRef"] for node in walk(across["body"])
                  if node.get("k") == "callInstance" and node.get("ownerType", {}).get("name") == base + "$star"]
        require({len(slot["parameterTypes"]) for slot in access} == {0, 1},
                "Projected field read/write lost the selected carrier slots")
        fixed = "roundtriptests.protectedfamily.FixedFamily"
        methods = types[fixed]["methods"]
        surface, = (m for m in methods if m["name"] == "incrementAddressViaBound")
        # Follow the typed surface's selected MethodDef to the Kotlin body.
        # The surface forwards a receiver value; the body takes its field address.
        forward, = (n for n in walk(surface["body"]) if n.get("k") == "callInstance")
        address, = (m for m in methods if m.get("localMethodDefinitionSlot") == forward["localMethodDefinitionSlot"])
        argument = {"k": "local", "operand": {"kind": "argument", "index": 0}}
        require(forward["recv"] == {"k": "this"} and forward["args"] == [
            {"k": "cast", "type": {"t": "fqn", "name": "object"}, "e": argument}],
            "Typed forwarding lost the fixture's qualifying argument")
        call, = (n for n in walk(address["body"]) if n.get("k") == "callStatic")
        callee, = (m for m in methods if m.get("localMethodDefinitionSlot") == call["localMethodDefinitionSlot"])
        signature = [param["type"] for param in callee["params"]]
        require(call["sig"] == signature and len(call["args"]) == len(signature),
                "Field address call changed the selected MethodDef signature")
        (formal, location), = ((param, arg) for param, arg in zip(signature, call["args"]) if param["t"] == "byRef")
        integer = {"t": "fqn", "name": "System.Int32"}
        owner = {"t": "fqn", "name": selected_base, "args": [{"t": "fqn", "name": "System.String"}]}
        field = {"kind": "field", "assembly": "RoundtripProducer", "declaringType": owner,
                 "name": "raw", "genericArity": 0, "returnType": integer}
        require(formal["of"] == integer and location["k"] == "field" and location["memberRef"] == field
                and location["ownerType"] == dict(owner, assembly=field["assembly"]),
                "The ref operand is not the selected FamilyBase<String>.raw storage")
        require(location["recv"] == {"k": "cast", "type": {"t": "fqn", "name": fixed}, "e": argument},
                "Field address lost its qualifying class receiver")
    reference_name = "inheritedBaseBound" if mode == "consumer" else "inheritedBound"
    references = [method for method in own_methods if method.get("name") == reference_name]
    require(len(references) == 1, "Missing actual inherited non-overridden callable reference")
    implementation = kotlin_body(types[derived], references[0])
    closures = [node for node in walk(implementation["body"])
                if node.get("k") == "newBoundDelegate" and node.get("recv", {}).get("k") == "new"
                and "localMethodDefinitionSlot" in node and node["recv"].get("type") == node.get("calleeOwner")]
    require(len(closures) == 1, "Callable reference lost its actual closure representation")
    closure = types.get(closures[0]["calleeOwner"]["name"])
    require(closure is not None, "Missing callable-reference closure declaration")
    targets = [method for method in closure.get("methods", [])
               if method.get("localMethodDefinitionSlot") == closures[0]["localMethodDefinitionSlot"]]
    require(len(targets) == 1, "Callable reference lost its selected closure method")
    require(any(node.get("k") == "callInstance" and node.get("ownerType", {}).get("name") == base + "$star"
                and node.get("method", "").startswith("$star$stable$") for node in walk(targets[0].get("body"))),
            "Callable reference lost its selected inherited Base carrier slot")
    if mode != "consumer":
        calls = [node for method in own_methods if method.get("name") == "functions"
                 for node in walk(method.get("body")) if node.get("k") == "callInstance"]
        require({"transform", "get_callback"} <= {node.get("method") for node in calls
                if node.get("ownerType", {}).get("name") == base}, "Function-signature family calls are not direct")
        across = [method for method in own_methods if method.get("name") == "across"]
        require(len(across) == 1 and across[0].get("typeParams"), "Missing compiled different-construction source control")
        require(any(node.get("k") == "callInstance" and node.get("ownerType", {}).get("name") == base + "$star"
                    for node in walk(across[0].get("body"))), "Different-construction control lost its actual carrier path")

    def nested_in(name, parent):
        seen = set()
        while name in types and name not in seen:
            if name == parent:
                return True
            seen.add(name)
            name = types[name].get("nestedIn")
        return False

    checked = 0
    for name, declaration in types.items():
        if "dotkt$captured$" not in name or not nested_in(name, derived):
            continue
        for method in declaration.get("methods", []):
            for call in walk(method.get("body")):
                if call.get("k") != "callInstance" or call.get("method") != "takeBox":
                    continue
                receiver = method["params"][0]
                require(receiver["type"].get("name") == derived, f"Captured family receiver widened: {name}")
                require(call.get("ownerType", {}).get("name") == selected_base, "Captured call changed selected declaring owner")
                require(receiver["type"].get("args") == call["ownerType"].get("args"), "Captured receiver lost its complete constructed frame")
                require(call.get("recv") == {"k": "local", "operand": {"kind": "argument", "index": 0}},
                        "Captured call lost its actual receiver slot")
                require(call.get("typeArgs") == [{"t": "tv", "scope": "method", "i": i}
                                                  for i in range(len(call.get("typeArgs", [])))],
                        "Captured call changed the selected method frame")
                require(call.get("typeArgs"), "Captured call did not actually close a generic method")
                if mode == "consumer":
                    member = call.get("memberRef", {})
                    require(member.get("declaringType") == call["ownerType"] and member.get("name") == "takeBox"
                            and member.get("genericArity") == len(call["typeArgs"])
                            and member.get("parameterTypes") == call.get("sig"), "Imported captured call changed its selected exact member")
                require(all(node.get("scope") == "method" and node["i"] < len(method["typeParams"])
                            for node in walk(receiver["type"]) if node.get("t") == "tv"), "Receiver left the thunk's physical generic frame")
                checked += 1
    require(checked >= (2 if mode == "consumer" else 3), f"Missing actual captured generic family calls: {checked}")
print(f"protected family CIR {mode}: selected field and method contracts OK")
