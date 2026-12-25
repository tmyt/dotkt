"""The closed producer must retain both the exact receiver fast path and its fallback."""
import json
import sys

with open(sys.argv[1], encoding="utf-8") as source:
    document = json.load(source)

def expressions(value):
    if isinstance(value, dict):
        yield value
        for child in value.values():
            yield from expressions(child)
    elif isinstance(value, list):
        for child in value:
            yield from expressions(child)


def calls(value, owner, member):
    slot = value.get("memberRef", {})
    return slot.get("name") == member and slot.get("declaringType", {}).get("name") == owner


owner, = (t for t in document["types"] if t["name"] == "roundtrip.inheritedabstractcollections.KeyEntries")
bridge, = (m for m in owner["methods"] if any(
    slot.get("owner", {}).get("name") == "DotKt.Runtime.CompilerServices.KotlinListInsertSource"
    and slot.get("member") == "dotktTrySourceInsert" for slot in m.get("clrInterfaceImpls", ())))
for test in expressions(bridge["body"]):
    condition = test.get("cond", {})
    if test.get("k") != "cond" or condition.get("op") != "==":
        continue
    get_type, token = condition["lhs"], condition["rhs"]
    if not calls(get_type, "System.Object", "GetType") or token.get("k") != "classRef":
        continue
    assert get_type["recv"]["k"] == "this" and token["type"]["name"] == owner["name"]
    assert all(not calls(e, "System.Delegate", "Equals") for e in expressions(test["then"]))
    assert any(calls(e, "System.Delegate", "Equals") for e in expressions(test["else"]))
    break
else:
    raise AssertionError("Missing exact receiver guard for the direct Insert forwarder")
print("List forwarder has an exact CLR receiver fast path and a delegate fallback")
