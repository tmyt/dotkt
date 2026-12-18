#!/usr/bin/env python3
"""Projected calls and their adapters retain the selected declarations."""
from collections import Counter
import json
from pathlib import Path
import sys


def objects(value):
    if isinstance(value, dict):
        yield value
        for child in value.values():
            yield from objects(child)
    elif isinstance(value, list):
        for child in value:
            yield from objects(child)


assert len(sys.argv) > 1, "at least one current fixture BIR is required"
for argument in sys.argv[1:]:
    document = json.loads(Path(argument).read_text())
    generated = [method for method in document["methods"] if method.get("generated")]
    assert generated, f"{argument}: the fixture must exercise file-level delegate lifting"
    declarations = {method["declarationId"] for method in generated}
    assert all(isinstance(identity, str) and identity for identity in declarations), "generated declaration identities must be present"
    assert len(declarations) == len(generated), "generated declaration identities must be unique"
    references = {node["declarationId"] for node in objects(document)
                  if node.get("k") == "newDelegate"}
    assert references == declarations, f"{argument}: orphaned lifts {declarations - references}; missing targets {references - declarations}"
    if Path(argument).name == "ExtensionMethodTests.bir.json":
        # One direct call and one reference per receiver (bound Foo, unbound Bar).
        calls = [node["target"] for node in objects(document)
                 if node.get("k") == "callStatic" and node["method"] == "Mix"]
        selections = Counter((call["ownerType"]["assembly"], call["ownerType"]["name"],
                              call["nativeMethodKey"]) for call in calls)
        assert {owner for _, owner, _ in selections} == {"Csextrecv.FooExt", "Csextrecv.BarExt"}, selections
        assert all(assembly and key and count == 2 for (assembly, _, key), count in selections.items()), selections
        assert len({key for _, _, key in selections}) == 2, selections
print("projected call arguments leave one live declaration for each file-level delegate target")
