"""Public suspend bridges retain the semantic/physical witness boundary."""
from carrier_inspection import callable_records, type_payloads, fixture_method
import os
from pathlib import Path
import subprocess
import json
import sys

with open(sys.argv[1], encoding="utf-8") as source:
    document = json.load(source)

dll = Path(sys.argv[1]).parent.parent / "RoundtripProducer.dll"
arities = json.loads(subprocess.check_output(
    ["dotnet", os.environ["METADATA_INSPECTOR_DLL"], "--fixture-signatures", dll]))

expected = {
    "importedTypeCheck": 2,
    "importedExtensionCheck": 2,
    "matches": 2,
    "delayedTypeCheck": 3,
    "witnessFreeCheck": 1,
    "orderedWitnessCheck": 2,
}
seen = set()
witness_indices = {
    "witnessFreeCheck": [],
    "orderedWitnessCheck": [0, 1],
}


representations = type_payloads(document.get("types", []))


def declarations(owner):
    for method in owner.get("methods", []):
        yield method, owner, id(owner) in representations
    for nested in owner.get("types", []):
        yield from declarations(nested)


for method, owner, projected in declarations(document):
    for identity in callable_records(method):
        if projected or method.get("generated"):
            assert set(identity) <= {"id", "name"}, "A generated entry must not publish a second source signature"
            continue
        name = identity.get("name", method["name"])
        if name not in expected:
            continue
        assert name not in seen, (name, "Duplicate public declaration")
        seen.add(name)
        assert "reified" not in identity, (name, "FIR already records reification")
        witnesses = witness_indices.get(name, [1])
        assert identity.get("nullableWitness", []) == witnesses, (name, identity)
        assert identity.get("reflectedWitness", []) == ([1] if name == "orderedWitnessCheck" else []), (name, identity)
        assert arities[fixture_method(sys.argv[1], owner if "name" in owner else {"name": owner["fileClass"]}, method)] == expected[name], (name, identity)
        assert len(method["params"]) == expected[name] + len(witnesses), (name, method["params"])
        # CIR names platform vocabulary by its exact TypeDef in its defining assembly.
        for witness in method["params"][expected[name]:]:
            assert not any(a["attr"]["name"] == "DotKt.Runtime.CompilerServices.KotlinClrBindingAttribute"
                           for a in witness.get("attrs", [])), (name, "redundant physical witness metadata")
        if witnesses:
            assert method["params"][-1]["type"] == {
                "t": "fqn", "name": "System.ValueTuple`4", "assembly": "System.Runtime", "args": [
                    {"t": "fqn", "name": "System.Int32"}, {"t": "fqn", "name": "System.Type", "assembly": "System.Runtime"},
                    {"t": "fqn", "name": "System.Func`2", "assembly": "System.Runtime", "args": [
                        {"t": "fqn", "name": "System.Object"},
                        {"t": "fqn", "name": "System.Object"},
                    ]},
                    {"t": "fqn", "name": "System.Object"},
                ],
            }
        # The bridge's Task<T> is the core assembly's definition, carried scoped to it.
        assert method["ret"] == {
            "t": "fqn", "name": "System.Threading.Tasks.Task`1", "assembly": "System.Runtime",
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


# The ordered mixed-witness case is a declaration roundtrip: its call-side
# coverage is independent of the published parameter and annotation layout.
cold_names = {name + "$dotkt_suspend": name for name in expected if name != "orderedWitnessCheck"}
called = set()
for call in objects(consumer):
    if call.get("k") not in ("callStatic", "callInstance"):
        continue
    name = cold_names.get(call.get("method"))
    if name is None:
        continue
    called.add(name)
    witness_count = len(witness_indices.get(name, [1]))
    parameter_count = expected[name] + witness_count + 1
    assert len(call["args"]) == parameter_count, (name, call)
    target = call["memberRef"]
    assert target["name"] == call["method"]
    assert len(target["parameterTypes"]) == parameter_count, (name, target)
    if witness_count:
        assert target["parameterTypes"][-2] == {
            "t": "fqn", "name": "System.ValueTuple`4", "assembly": "System.Runtime", "args": [
                {"t": "fqn", "name": "System.Int32"}, {"t": "fqn", "name": "System.Type", "assembly": "System.Runtime"},
                {"t": "fqn", "name": "System.Func`2", "assembly": "System.Runtime", "args": [
                    {"t": "fqn", "name": "System.Object"}, {"t": "fqn", "name": "System.Object"},
                ]},
                {"t": "fqn", "name": "System.Object"},
            ],
        }
    assert target["parameterTypes"][-1] == {"t": "fqn", "name": "kotlin.coroutines.Continuation$star", "assembly": "DotKt.Stdlib"}
assert called == set(cold_names.values()), (called, "Cross-DLL cold calls must actually be exercised")
print("Suspend Task bridges retain source reified indices and hidden witness metadata")
