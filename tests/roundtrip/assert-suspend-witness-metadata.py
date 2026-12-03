"""Public suspend bridges retain the semantic/physical witness boundary."""
from carrier_inspection import metadata_record
import json
import sys

with open(sys.argv[1], encoding="utf-8") as source:
    document = json.load(source)

expected = {
    "importedTypeCheck": 2,
    "importedExtensionCheck": 2,
    "matches": 2,
    "delayedTypeCheck": 3,
    "witnessFreeCheck": 1,
}
seen = set()


def declarations(owner):
    yield from owner.get("methods", [])
    for nested in owner.get("types", []):
        yield from declarations(nested)


for method in declarations(document):
    for attribute in method.get("attrs", []):
        if attribute["attr"].get("name") != "DotKt.Runtime.CompilerServices.KotlinDeclarationIdentityAttribute":
            continue
        arguments = attribute["args"]
        assert arguments[0]["value"] == "bir-msgpack/1"
        identity = metadata_record(arguments, declaration=method)
        if "|clr-physical-only|existential-slot:" in identity["id"]:
            assert set(identity) <= {"id", "name"}, "Generated existential slots must not publish another source declaration"
            continue
        if identity["id"].endswith("|cold"):
            assert set(identity) <= {"id", "name"}, "Cold entries must not publish another source declaration"
            continue
        name = identity.get("name", method["name"])
        if name not in expected:
            continue
        assert name not in seen, (name, "Duplicate public declaration")
        seen.add(name)
        assert identity["reified"] == [1], (name, identity)
        witnesses = [] if name == "witnessFreeCheck" else [1]
        assert identity.get("nullableWitness", []) == witnesses, (name, identity)
        assert not identity.get("reflectedWitness"), (name, "is-only operations do not request a KType")
        assert len(identity["signature"]["params"]) == expected[name], (name, identity)
        assert len(method["params"]) == expected[name] + len(witnesses), (name, method["params"])
        if witnesses:
            assert method["params"][-1]["type"] == {
                "t": "fqn", "name": "System.ValueTuple", "args": [
                    {"t": "fqn", "name": "System.Int32"}, {"t": "fqn", "name": "System.Type"},
                    {"t": "fn", "suspend": False, "clr": "System.Func",
                     "ret": {"t": "fqn", "name": "System.Object"},
                     "params": [{"t": "fqn", "name": "System.Object"}]},
                    {"t": "fqn", "name": "System.Object"},
                ],
            }
        assert method["ret"] == {
            "t": "fqn", "name": "System.Threading.Tasks.Task",
            "args": [{"t": "fqn", "name": "System.Boolean"}],
        }, method["ret"]

assert seen == set(expected), (seen, expected)

with open(sys.argv[2], encoding="utf-8") as source:
    consumer = json.load(source)


def objects(node):
    if isinstance(node, dict):
        yield node
        for child in node.values():
            yield from objects(child)
    elif isinstance(node, list):
        for child in node:
            yield from objects(child)


cold_names = {name + "$dotkt_suspend": name for name in expected}
called = set()
for call in objects(consumer):
    if call.get("k") not in ("callStatic", "callInstance"):
        continue
    name = cold_names.get(call.get("method"))
    if name is None:
        continue
    called.add(name)
    witness_count = 0 if name == "witnessFreeCheck" else 1
    parameter_count = expected[name] + witness_count + 1
    assert len(call["args"]) == parameter_count, (name, call)
    target = call["memberRef"]
    assert target["name"] == call["method"]
    assert len(target["parameterTypes"]) == parameter_count, (name, target)
    if witness_count:
        assert target["parameterTypes"][-2] == {
            "t": "fqn", "name": "System.ValueTuple`4", "args": [
                {"t": "fqn", "name": "System.Int32"}, {"t": "fqn", "name": "System.Type"},
                {"t": "fqn", "name": "System.Func`2", "args": [
                    {"t": "fqn", "name": "System.Object"}, {"t": "fqn", "name": "System.Object"},
                ]},
                {"t": "fqn", "name": "System.Object"},
            ],
        }
    assert target["parameterTypes"][-1]["name"] == "kotlin.coroutines.Continuation$star"
assert called == set(expected), (called, "Cross-DLL cold calls must actually be exercised")
print("Suspend Task bridges retain source reified indices and hidden witness metadata")
