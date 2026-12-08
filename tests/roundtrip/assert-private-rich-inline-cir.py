import json
import sys


def walk(node):
    if isinstance(node, dict):
        yield node
        for value in node.values():
            yield from walk(value)
    elif isinstance(node, list):
        for value in node:
            yield from walk(value)


with open(sys.argv[1], encoding="utf-8") as stream:
    root = json.load(stream)
methods = [node for node in walk(root) if node.get("name") ==
           "unusedPrivateEnumsDoNotBlockIndependentLibrariesOrPublishedInlineBodies" and "body" in node]
assert len(methods) == 1, "missing private-enum inline regression method"
nodes = list(walk(methods[0]["body"]))
assert not any(node.get("method") == "publishedEnumCode" for node in nodes), \
    "PublishedApi regression fell back to an ordinary helper call"
entries = [node for node in nodes if node.get("k") == "staticField" and node.get("name") == "EXPORTED"
           and node.get("ownerType", {}).get("name") == "roundtrip.enumcollision.PublishedState"]
assert len(entries) == 1, "consumer did not splice the producer's PublishedApi enum access"
field = entries[0].get("fieldRef", {})
assert field.get("kind") == "field" and field.get("name") == "EXPORTED" and field.get("assembly"), \
    "spliced enum access lost its exact producer field declaration"
assert field.get("declaringType", {}).get("name") == "roundtrip.enumcollision.PublishedState"

selected_owner = "roundtrip.enumcollision.SelectedState"
selected_fields = [ref for node in walk(root) for ref in [node.get("fieldRef") or node.get("memberRef") or {}]
                   if ref.get("kind") == "field" and ref.get("declaringType", {}).get("name") == selected_owner]
assert {"FIRST", "__name", "__ordinal"}.issubset(ref.get("name") for ref in selected_fields), \
    "enum entry or scalar member lost the selected field reference"
assert all(ref.get("assembly") == "RoundtripProducer" for ref in selected_fields), \
    "enum field was linked to a same-named TypeDef in another assembly"

apis = {"values", "valueOf"}
selected_calls = [node for node in walk(root)
                  if node.get("method") in apis
                  and node.get("ownerType", node.get("owner", {})).get("name") == selected_owner]
assert {node["method"] for node in selected_calls} == apis, "missing rich-enum API calls in the consumer"
for node in selected_calls:
    ref = node.get("memberRef", {})
    assert ref.get("kind") == "method" and ref.get("name") == node["method"] \
        and ref.get("declaringType", {}).get("name") == selected_owner \
        and ref.get("assembly") == "RoundtripProducer", "enum API call lost the exact producer method"
print("consumer retains the exact PublishedApi and selected rich-enum fields and methods")
