#!/usr/bin/env python3
"""Validate frozen foreign declaration facts without weakening lexical type slots."""
import copy
import importlib.util
import json
import pathlib
import sys

root = pathlib.Path(__file__).resolve().parents[2]
sys.path.insert(0, str(root / "scripts"))
spec = importlib.util.spec_from_file_location("verify_schema", root / "scripts/verify-schema.py")
schema = importlib.util.module_from_spec(spec)
spec.loader.exec_module(schema)

owner = {"t": "fqn", "name": "System.IComparable`1", "args": [
    {"t": "fqn", "name": "Foreign.Box`1", "args": [{"t": "tv", "scope": "type", "i": 1}]}]}
call = {"k": "callInstance", "recv": {"k": "local", "binding": 0}, "method": "compareTo", "args": [],
        "target": {"kind": "native", "ownerType": {"t": "fqn", "name": "Foreign.Order"},
                   "nativeMethodKey": "key", "externalMember": {"owner": json.dumps(owner), "member": "CompareTo"}}}

def errors(node, phase="bir"):
    validator = schema.V()
    validator.walk(f"current.{phase}.json", node, "")
    return validator.viol

assert not errors(call), errors(call)
for invalid in ({"kind": "inherited", "overrides": []},
                {"kind": "native", "nativeMethodKey": ""},
                {"kind": "objectSlot", "anySlot": False},
                {"kind": "iterator", "externalMember": call["target"]["externalMember"]}):
    assert errors(dict(call, target=dict(invalid, ownerType=owner))), invalid
physical = copy.deepcopy(call)
native_array = {"t": "array", "elem": {"t": "fqn", "name": "System.Int32"}, "rank": 2}
physical["target"]["externalMember"]["owner"] = json.dumps(dict(owner, args=[native_array]))
assert not errors(physical), errors(physical)

for malformed_owner in (None, owner, "not JSON", "null", "{}",
                        json.dumps(dict(owner, args=["Foreign.Box"])),
                        json.dumps(dict(owner, args=[{"t": "unknown"}]))):
    malformed = copy.deepcopy(call)
    malformed["target"]["externalMember"]["owner"] = malformed_owner
    assert errors(malformed), malformed
for field in ("owner", "member"):
    malformed = copy.deepcopy(call)
    del malformed["target"]["externalMember"][field]
    assert errors(malformed), malformed
for value in (None, [], "binding", dict(call["target"]["externalMember"], extra=True),
              dict(call["target"]["externalMember"], member=42)):
    malformed = dict(call, target=dict(call["target"], externalMember=value))
    assert errors(malformed), malformed
assert errors(call, "cir"), "foreign declaration binding must be consumed before CIR"
static_owner = {"t": "fqn", "name": "System.ArraySegment`1", "args": [{"t": "tv", "scope": "method", "i": 0}]}
static_call = {"k": "callStatic", "method": "op_Equality", "args": [],
               "target": {"kind": "native", "ownerType": static_owner, "nativeMethodKey": "key",
                          "externalMember": {"owner": json.dumps(static_owner), "member": "op_Equality"}}}
assert not errors(static_call), errors(static_call)
for fields in ({"owner": {}}, {"ownerType": {}}, {"owner": None, "calleeOwner": {}},
               {"owner": None, "kind": "await", "awaitProtocol": "task", "awaitResult": {}}):
    assert errors(dict(static_call, target={"kind": "kotlin", "declarationId": "id", **fields})), fields
for invalid in ({"kind": "kotlin"}, {"kind": "native", "nativeMethodKey": "key", "declarationId": "id"},
                {"kind": "await", "awaitProtocol": "task"}, {"kind": "kotlin", "declarationId": "id", "owner": owner}):
    assert errors(dict(static_call, target=dict(invalid, ownerType=owner))), invalid
assert errors(static_call, "cir"), "static binding must also be consumed before CIR"
constrained_call = {"k": "constrainedCall", "method": "CompareTo", "args": [],
                    "recv": {"k": "local", "binding": 0},
                    "recvType": {"t": "tv", "scope": "method", "i": 0},
                    "target": {"kind": "native", "iface": owner, "nativeMethodKey": "selected"}}
assert not errors(constrained_call), errors(constrained_call)
assert errors(dict(constrained_call, target=dict(constrained_call["target"], iface={})))
assert errors(dict(constrained_call, target=dict(constrained_call["target"], declarationId="second")))
assert errors(dict(constrained_call, localMethodDefinitionSlot=0)), "local slots must stay out of embedded calls"
assert errors({"k": "local", "binding": 0, "externalMember": call["target"]["externalMember"]}), "binding requires a member call"
ordinary = copy.deepcopy(call)
del ordinary["target"]["externalMember"]
ordinary["target"]["ownerType"] = json.dumps(owner)
assert errors(ordinary), "ordinary owner strings must still fail"
ordinary["target"]["ownerType"] = native_array
assert errors(ordinary), "physical foreign types must not become ordinary BIR types"

override = {"owner": {"t": "fqn", "name": "Foreign.Order"}, "member": "compareTo",
            "kind": "method", "arity": 1, "nativeMethodKey": "selected-slot",
            "projectedDeclaringOwner": json.dumps(dict(owner, args=[native_array]))}
assert not errors({"overrides": [override]}), errors({"overrides": [override]})
assert errors({"overrides": [override]}, "cir"), "the projected frame must be consumed before CIR"
assert errors(override), "the projected frame only belongs to a BIR override edge"
assert errors({"overrides": [dict(override, nativeMethodKey="")]}), "the projected frame accompanies an exact key"
assert errors({"overrides": [dict(override, projectedDeclaringOwner="not JSON")]}), "the projected frame must contain a type"

def event_getter(fact, **modifiers):
    return {"methods": [dict({"name": "Changed", "propertyAccessor": "get", "inheritedEventGetter": fact}, **modifiers)]}

for kind in ("native", "local"):
    fact = {"kind": kind, "selection": "selected-event"}
    assert not errors(event_getter(fact)), errors(event_getter(fact))
    assert errors(event_getter(fact), "cir")
    assert errors(event_getter({"kind": kind}))
    assert errors(event_getter(dict(fact, selection="")))
assert not errors(event_getter({"kind": "abstract"}, abstract=True))
assert errors(event_getter({"kind": "abstract"}))
assert errors(event_getter({"kind": "abstract", "selection": "selected-event"}, abstract=True))
assert errors(event_getter({"kind": "native", "selection": "selected-event"}, propertyAccessor="set"))
assert errors({"selection": "not an event key"}), "do not allow bare strings elsewhere"

scoped = dict(owner, assembly="Foreign")
class_ref = {"k": "classRef", "type": scoped}
assert not errors(class_ref), errors(class_ref)
assert not errors(class_ref, "cir"), errors(class_ref, "cir")
for scope in ("", None, 1, owner):
    assert errors(dict(class_ref, type=dict(owner, assembly=scope))), scope

source_scoped = dict(owner, kotlinAssembly="Foreign")
assert not errors(dict(class_ref, type=source_scoped)), errors(dict(class_ref, type=source_scoped))
assert errors(dict(class_ref, type=source_scoped), "cir")
source_suspend = {"t": "fn", "suspend": True, "params": [], "ret": source_scoped}
for metadata_slot in ("suspendFnType", "retSuspendFnType"):
    metadata = {metadata_slot: source_suspend}
    assert not errors(metadata, "cir"), errors(metadata, "cir")
assert errors({"lookalikesuspendFnType": source_suspend}, "cir"), "only the retained source metadata slots are exempt"
assert errors(dict(class_ref, type=dict(source_scoped, assembly="Foreign")))
for scope in ("", " ", None, 1, owner):
    assert errors(dict(class_ref, type=dict(owner, kotlinAssembly=scope))), scope
relative = dict(class_ref, type=dict(owner, producerRelative=True))
assert errors(relative, "bir"), "relative scope must remain inside executable carrier bytes"
assert errors(relative, "cir"), "physical links must state an absolute owner"

quoted_call = {"owner": owner, "name": "Selected", "arguments": [],
               "methodKey": "selected-method", "externalMember": call["target"]["externalMember"]}
def upcast_quote(call):
    return {"k": "expressionQuote", "parameterName": "x",
            "tree": {"type": owner, "upcast": {"type": owner, "call": call}}}

assert not errors(upcast_quote(quoted_call)), errors(upcast_quote(quoted_call))
for malformed in (dict(quoted_call, declarationId="also-selected"),
                  {key: value for key, value in quoted_call.items() if key != "methodKey"}):
    assert any("exactly one selected method declaration" in str(error)
               for error in errors(upcast_quote(malformed))), malformed

namesake = {"t": "fqn", "name": "demo.Probe"}
scoped_namesake = dict(namesake, assembly="Foreign")
derived = dict(namesake, name="demo.Derived")
field_reference = {"kind": "field", "assembly": "Foreign", "declaringType": namesake,
                   "name": "value", "genericArity": 0, "returnType": {"t": "fqn", "name": "System.Int32"}}
static_field = {"k": "staticField", "ownerType": scoped_namesake, "name": "value"}

def operand_errors(node):
    validator = schema.V()
    validator.walk_member_operands("current.cir.json", node, "$", {namesake["name"], derived["name"]})
    return validator.viol

assert not operand_errors(dict(static_field, fieldRef=field_reference))
assert not operand_errors(dict(static_field, ownerType=derived, fieldRef=field_reference)), "a local derived owner can use a selected external base field"
# Only ilemit knows whether this scope actually names the assembly being emitted. Its FieldLinkProbe
# exercises both explicit self scope and rejection of a foreign namesake without a resolved reference.
assert not operand_errors(static_field), "do not reject a possible explicit self scope based only on a CIR file"
assert operand_errors(dict(static_field, ownerType=dict(scoped_namesake, name="demo.Absent")))
assert not operand_errors(dict(static_field, ownerType=namesake)), "an actual local field needs no MemberRef"

local_call = {"k": "callStatic", "owner": namesake, "method": "invoke", "args": []}
method_ref = dict(field_reference, kind="method", name="invoke", callingConvention="static", parameterTypes=[])
assert not errors(dict(local_call, localMethodDefinitionSlot=0), "cir")
assert not errors(dict(local_call, memberRef=method_ref), "cir")
array_init = {"k": "newArrayInit", "elem": namesake, "size": {"k": "local", "operand": {"kind": "argument", "index": 0}},
              "init": {"k": "local", "operand": {"kind": "argument", "index": 1}}, "funcType": namesake, "localDelegateInvokeSlot": 0}
assert not errors(array_init, "cir"), errors(array_init, "cir")
assert errors(dict(array_init, invokeRef=dict(method_ref, callingConvention="instance")), "cir")
assert errors({k: v for k, v in array_init.items() if k != "funcType"}, "cir")
for kind, expects_static, links in (
        ("clrStatic", True, {}), ("clrGenericStatic", True, {}), ("clrGenericInstance", False, {}),
        ("clrPropGet", False, {"member": "accessor", "static": False}),
        ("clrEventAdd", True, {"static": True}), ("newBoundDelegate", False, {"localDelegateCtorIndex": 0})):
    node = dict(links, k=kind, memberRef=method_ref)
    instance = dict(node, memberRef=dict(method_ref, callingConvention="instance"))
    assert schema.has_selected_operand(kind, node) == expects_static, kind
    assert schema.has_selected_operand(kind, instance) != expects_static, kind
instance_call = dict(local_call, k="callInstance", ownerType=namesake, recv={"k": "local", "operand": {"kind": "argument", "index": 0}})
del instance_call["owner"]
assert errors(dict(instance_call, memberRef=method_ref), "cir")
assert not errors(dict(instance_call, memberRef=dict(method_ref, callingConvention="instance")), "cir")
for malformed in (local_call, dict(local_call, localMethodDefinitionSlot=0, memberRef=method_ref)):
    assert any("requires a compatible selected declaration link" in str(e)
               for e in errors(malformed, "cir")), malformed

print("external declaration schema: typed member payloads and class literal scopes enforce exact placement and shape")
