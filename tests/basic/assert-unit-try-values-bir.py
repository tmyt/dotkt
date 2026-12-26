#!/usr/bin/env python3
"""Try joins receive their Kotlin values before physical lowering, without a temporary-name protocol."""
import json
import sys


def objects(node):
    if isinstance(node, dict):
        yield node
        for child in node.values():
            yield from objects(child)
    elif isinstance(node, list):
        for child in node:
            yield from objects(child)


with open(sys.argv[1], encoding="utf-8") as stream:
    bir = json.load(stream)
methods = {method["name"]: method for method in bir["methods"]}


def join(name):
    blocks = [node for node in objects(methods[name]["body"])
              if node.get("k") == "valueBlock" and node.get("result", {}).get("k") == "local"
              and any(stmt.get("k") == "try" for stmt in node.get("stmts", []))]
    assert len(blocks) == 1, blocks
    block = blocks[0]
    binding = block["result"]["binding"]
    declaration = next(stmt for stmt in block["stmts"]
                       if stmt.get("k") == "var" and stmt["binding"] == binding)
    body = next(stmt for stmt in block["stmts"] if stmt.get("k") == "try")
    return binding, declaration, body


binding, declaration, body = join("unitTryBranchValue")
unit = {"t": "fqn", "name": "kotlin.Unit"}
assert declaration["type"] == unit, declaration
for branch in [body["body"], *(catch["body"] for catch in body["catches"])]:
    last = branch[-1]
    assert last == {"k": "setLocal", "binding": binding,
                    "value": {"k": "const", "type": unit, "value": None}}, last
assert not any(node.get("k") == "setLocal" and node["binding"] == binding
               for node in objects(body.get("finally", []))), body

binding, _, body = join("unitTryNullableBranch")
last = body["catches"][0]["body"][-1]
assert last["k"] == "setLocal" and last["binding"] == binding, last
assert last["value"]["k"] == "const" and last["value"]["value"] is None, last
assert last["value"]["type"] != unit, last
print("Unit and null try branches explicitly assign their Kotlin result before physical lowering")
