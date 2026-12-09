#!/usr/bin/env python3
"""A local delegated event and a scoped external namesake must keep separate accessors."""
import json
import sys


def nodes(value):
    if isinstance(value, dict):
        yield value
        for child in value.values():
            yield from nodes(child)
    elif isinstance(value, list):
        for child in value:
            yield from nodes(child)


definitions_path, consumer_path = sys.argv[1:]
with open(definitions_path, encoding="utf-8") as stream:
    definitions = json.load(stream)
with open(consumer_path, encoding="utf-8") as stream:
    calls = list(nodes(json.load(stream)))

owner_name = "ScopedDelegationNamesake"
owner = next(owner for owner in definitions["types"] if owner["name"] == owner_name)
event = next(event for event in owner["clrEvents"] if event["name"] == "Changed")
for action in ("add", "remove"):
    slot = event[action + "Slot"]
    method = f"{action}_Changed"
    local = [call for call in calls if call.get("k") == "callInstance"
             and call.get("ownerType", {}).get("name") == owner_name and call.get("method") == method]
    assert len(local) == 1 and local[0].get("localMethodDefinitionSlot") == slot, (method, slot, local)
    external = [ref for call in calls if (ref := call.get("memberRef"))
                and ref.get("declaringType", {}).get("name") == owner_name and ref.get("name") == method]
    assert len(external) == 1 and external[0].get("assembly") == "InteropProducer", (method, external)
