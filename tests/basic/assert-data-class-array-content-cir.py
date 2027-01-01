#!/usr/bin/env python3
"""Generated array operations keep the readable projection bound, not a consuming lower bound."""
import json
import sys


def objects(node):
    if isinstance(node, dict):
        yield node
        for value in node.values():
            yield from objects(value)
    elif isinstance(node, list):
        for value in node:
            yield from objects(value)


with open(sys.argv[1], encoding="utf-8") as stream:
    root = json.load(stream)

object_type = {"t": "fqn", "name": "System.Object"}
owner_element = {"t": "tv", "scope": "type", "i": 0}
for name in ("InArrayRecord", "StarArrayRecord", "GenericArrayRecord"):
    declaration, = [node for node in root["types"] if node.get("name") == name]
    for method, helper in (("ToString", "contentToString"), ("GetHashCode", "contentHashCode")):
        body, = [node["body"] for node in declaration["methods"] if node.get("name") == method]
        arguments = [object_type, object_type]
        if name == "GenericArrayRecord":
            # The fixed CLR override dispatches to one body with the logical element
            # and either its ordinary or its erased component. Follow the selected slot.
            calls = [node for node in objects(body) if node.get("k") == "callStatic"
                     and "localMethodDefinitionSlot" in node]
            slot, = {node["localMethodDefinitionSlot"] for node in calls}
            frames = [node["typeArgs"] for node in calls]
            assert (len(frames) == 2 and [owner_element, owner_element] in frames
                    and [owner_element, {"t": "fqn", "name": "object"}] in frames), (name, method, frames)
            body, = [node["body"] for node in declaration["methods"] if node.get("localMethodDefinitionSlot") == slot]
            arguments = [{"t": "tv", "scope": "method", "i": i} for i in (0, 1)]
        # The Kotlin entry, not the source-arity CLR facade, carries the
        # separate readable element and physical component arguments.
        entry = "dotkt$kotlin$" + helper
        call, = [node for node in objects(body) if node.get("memberRef", {}).get("name") == entry]
        assert call["method"] == entry and call["memberRef"]["assembly"] == "DotKt.Stdlib", (name, method)
        assert call.get("typeArgs") == arguments, (name, method, call.get("typeArgs"))
        assert call["memberRef"]["genericArity"] == 2, (name, method)

print("Generated array content calls preserve readable projection bounds and source generic frames")
