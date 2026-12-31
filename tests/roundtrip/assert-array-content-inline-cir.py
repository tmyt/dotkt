import json
import sys
from carrier_inspection import executable_payload


def walk(node):
    if isinstance(node, dict):
        yield node
        for value in node.values():
            yield from walk(value)
    elif isinstance(node, list):
        for value in node:
            yield from walk(value)


def read(path):
    with open(path, encoding="utf-8") as stream:
        return json.load(stream)


producer, consumer_bir, consumer_cir = map(read, sys.argv[1:4])
wrappers = {"inlineDeepEquals", "inlineDeepHash", "inlineDeepString",
            "inlineFloatContents", "inlineDoubleContents"}
# The public .NET entry may be a facade. Check each actual inline payload
# and keep its physical target for the non-inlining assertion below.
targets = {}
for method in producer["methods"]:
    for attr in method.get("attrs", []):
        if attr.get("attr", {}).get("name") != "DotKt.Runtime.CompilerServices.KotlinBodyAttribute":
            continue
        payload = executable_payload(attr, sys.argv[4])
        name = payload["fqn"].rsplit(".", 1)[-1]
        assert name not in targets and payload.get("body"), f"duplicate or empty inline body for {name}"
        targets[name] = method["name"]
assert targets.keys() == wrappers, "missing or unexpected array-content inline producer payloads"
calls = {node.get("callee", "").rsplit(".", 1)[-1]
         for node in walk(consumer_bir) if node.get("k") == "callInline"}
assert wrappers <= calls, "consumer stopped exercising some array-content inline bodies"
required = {"checkImportedDeepContents", "importedFloatingEqualityRetainsStructuralNanAndSignedZeroRules",
            "importedRenderingPreservesCycleAndRepeatedChildSemantics"}
consumer_methods = [node for node in walk(consumer_cir) if node.get("name") in required and "body" in node]
assert {method["name"] for method in consumer_methods} == required, "missing inline consumer methods"
physical_names = wrappers | set(targets.values())
assert not any(node.get("method") in physical_names and node.get("k") in {"callStatic", "callInstance"}
               for node in walk(consumer_cir)), "array-content inline body fell back to an ordinary wrapper call"
print("all five array-content producer payloads are consumed by actual cross-DLL inline splicing")
