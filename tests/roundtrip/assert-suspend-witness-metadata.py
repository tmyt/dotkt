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

# Source parameter arities and reified binder indices. The binder reserves
# both kinds of witness evidence even when unused, as in witnessFreeCheck.
expected = {
    "importedTypeCheck": (2, [1]),
    "importedExtensionCheck": (2, [1]),
    "matches": (2, [1]),
    "delayedTypeCheck": (3, [1]),
    "witnessFreeCheck": (1, [1]),
    "orderedWitnessCheck": (2, [0, 1]),
}
seen = set()

# Both kinds of evidence share one tuple per binder, scoped to the TypeDef's
# defining assembly.
witness_type = {
    "t": "fqn", "name": "System.ValueTuple`4", "assembly": "System.Runtime", "args": [
        {"t": "fqn", "name": "System.Int32"}, {"t": "fqn", "name": "System.Type", "assembly": "System.Runtime"},
        {"t": "fqn", "name": "System.Func`2", "assembly": "System.Runtime", "args": [
            {"t": "fqn", "name": "System.Object"}, {"t": "fqn", "name": "System.Object"},
        ]},
        {"t": "fqn", "name": "System.Object"},
    ],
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
            # A generated entry may describe its CLR signature allocation,
            # but cannot publish its own Kotlin signature or witness binders.
            assert set(identity) <= {"id", "name", "signatureAllocation"}, (method["name"], identity)
            continue
        name = identity.get("name", method["name"])
        if name not in expected:
            continue
        assert name not in seen, (name, "Duplicate public declaration")
        seen.add(name)
        assert "reified" not in identity, (name, "FIR already records reification")
        source_arity, indices = expected[name]
        assert identity.get("nullableWitness") == indices, (name, identity)
        assert identity.get("reflectedWitness") == indices, (name, identity)
        assert arities[fixture_method(sys.argv[1], owner if "name" in owner else {"name": owner["fileClass"]}, method)] == source_arity, (name, identity)
        assert len(method["params"]) == source_arity + len(indices), (name, method["params"])
        for witness in method["params"][source_arity:]:
            assert witness["type"] == witness_type, (name, witness)
            assert not any(a["attr"]["name"] == "DotKt.Runtime.CompilerServices.KotlinDotKtAbiAttribute"
                           for a in witness.get("attrs", [])), (name, "redundant physical witness metadata")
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


# The two-binder case checks declaration and annotation layout; the other
# cases also exercise cross-DLL cold calls.
cold_names = {name + "$dotkt_suspend": name for name in expected if name != "orderedWitnessCheck"}
called = set()
for call in objects(consumer):
    if call.get("k") not in ("callStatic", "callInstance"):
        continue
    name = cold_names.get(call.get("method"))
    if name is None:
        continue
    called.add(name)
    source_arity, indices = expected[name]
    parameter_count = source_arity + len(indices) + 1
    assert len(call["args"]) == parameter_count, (name, call)
    target = call["memberRef"]
    assert target["name"] == call["method"]
    assert len(target["parameterTypes"]) == parameter_count, (name, target)
    assert target["parameterTypes"][source_arity:-1] == [witness_type] * len(indices), (name, target)
    assert target["parameterTypes"][-1] == {"t": "fqn", "name": "kotlin.coroutines.Continuation$star", "assembly": "DotKt.Stdlib"}
assert called == set(cold_names.values()), (called, "Cross-DLL cold calls must actually be exercised")
print("Suspend Task bridges retain both kinds of hidden witness evidence in source binder order")
