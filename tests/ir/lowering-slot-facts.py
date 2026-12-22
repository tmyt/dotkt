#!/usr/bin/env python3
"""Read declaration-slot facts in the lowering fixtures via the compiler's codec."""
import json
import pathlib
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[1] / "roundtrip"))
from carrier_inspection import slot_payloads


def methods(root):
    for method in root.get("methods", []):
        yield root["fileClass"], method
    for owner in root.get("types", []):
        for method in owner.get("methods", []):
            yield owner["name"], method


inspector, *paths = sys.argv[1:]
sites = []
documents = []
for path in paths:
    with open(path, encoding="utf-8") as source:
        documents.append(json.load(source))
        for owner, method in methods(documents[-1]):
            sites.append((owner, method, None, (method, "retAttrs", "Return")))
            for index, parameter in enumerate(method.get("params", [])):
                sites.append((owner, method, index, (parameter, "attrs", "Parameter", method)))

facts = slot_payloads((site for _, _, _, site in sites), inspector, role=None, documents=documents)
result = []
for owner, method, position, (slot, key, *_) in sites:
    for attribute in slot.get(key, []):
        if id(attribute) in facts:
            result.append({"owner": owner, "method": method["name"], "parameter": position,
                           **facts[id(attribute)]})
json.dump(result, sys.stdout)
