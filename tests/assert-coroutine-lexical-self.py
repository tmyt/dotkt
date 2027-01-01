"""Check actual stdlib lexical self operands and runtime method coverage."""
import json
import re
import sys
from pathlib import Path

from roundtrip.cir_operands import signature_value_type


def walk(value):
    if isinstance(value, dict):
        yield value
        for child in value.values():
            yield from walk(child)
    elif isinstance(value, list):
        for child in value:
            yield from walk(child)


runtime_dir, reference_dir, log = map(Path, sys.argv[1:])
required = {
    "Result": ("kotlin.Result", ("getOrNull", "exceptionOrNull", "ToString", "GetHashCode", "Equals",
                               "get_value", "get_isSuccess", "get_isFailure"), ("getOrNull",)),
    "Continuation": ("kotlin.coroutines.Continuation", (), ("resumeWith", "get_context")),
}
verified_methods = []
for filename, (name, methods, star_members) in required.items():
    runtime = json.loads((runtime_dir / f"{filename}.cir.json").read_text())
    reference = json.loads((reference_dir / f"{filename}.cir.json").read_text())
    owner, = [node for node in runtime["types"] if node.get("name") == name]
    reference_owner, = [node for node in reference["types"] if node.get("name") == name]
    assert len(owner["typeParams"]) == len(reference_owner["typeParams"]) == 1, "source generic declaration changed"
    exact = {"t": "fqn", "name": name, "args": [{"t": "tv", "scope": "type", "i": 0}]}
    selected = []
    for method_name in methods:
        method, = [node for node in owner["methods"] if node.get("name") == method_name]
        selected.append(method)
    for member in star_members:
        bridge, = [node for node in owner["methods"]
                   if re.fullmatch(rf"\$star\${re.escape(member)}\$[0-9A-F]{{32}}", node.get("name", ""))]
        selected.append(bridge)
    for method in selected:
        method_name = method["name"]
        assert method.get("body"), f"missing actual runtime body: {name}.{method_name}"
        own = [node for node in walk(method["body"]) if node.get("recv", {}).get("k") == "this"
               and "ownerType" in node]
        assert own, f"missing actual self operation: {name}.{method_name}"
        assert all(node["ownerType"] == exact for node in own), f"wrong lexical self owner: {name}.{method_name}"
        verified_methods.append(f"{name}`1.{method_name}")
    if filename == "Result":
        constructor, = owner["ctors"]
        store, = [node for node in walk(constructor["body"]) if node.get("k") == "setField"]
        assert store["recv"] == {"k": "this"} and store["ownerType"] == exact, "wrong constructor self field owner"
        verified_methods.append(f"{name}`1..ctor")
    else:
        def resume_slot(declaration):
            resume, = [node for node in declaration["methods"] if node.get("name") == "resumeWith"]
            result, = resume["params"]
            return result["type"]

        slot = resume_slot(owner)
        assert slot == resume_slot(reference_owner), "resumeWith ref/runtime signatures differ"
        value = signature_value_type(slot)
        assert slot.get("of") == value, "resumeWith requires one declaration discriminator"
        assert value == {"t": "fqn", "name": "kotlin.Result$star"}, "protocol value ABI changed"
    assert not any("outer" in node for node in walk(runtime)), "transient enclosing role escaped into CIR"

visited = set(log.read_text().splitlines())
for method in verified_methods:
    assert f"Verifying [DotKt.Stdlib]{method}" in visited, f"actual runtime method not verified: {method}; see {log}"
print("all twelve runtime lexical-self methods strictly verified with exact authored owners and unchanged value ABI")
