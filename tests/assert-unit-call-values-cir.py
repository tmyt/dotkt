#!/usr/bin/env python3
"""Unit value edges must contain an honest void statement and an exact singleton read."""
import json
import sys


def objects(value):
    if isinstance(value, dict):
        yield value
        for child in value.values():
            yield from objects(child)
    elif isinstance(value, list):
        for child in value:
            yield from objects(child)


def unit_read(node):
    return (node.get("k") == "staticField" and node.get("name") == "INSTANCE"
            and node.get("ownerType") == {"t": "fqn", "name": "kotlin.Unit"})


def executable(stmts):
    return [stmt for stmt in stmts if stmt.get("k") != "sourcePoint"]


lane, path = sys.argv[1:]
with open(path, encoding="utf-8") as stream:
    cir = json.load(stream)
methods = {node["name"]: node for node in objects(cir)
           if "name" in node and "params" in node and "body" in node}
blocks = [node for node in objects(cir)
          if node.get("k") == "valueBlock" and unit_read(node.get("result", {}))
          and node.get("type") == {"t": "fqn", "name": "kotlin.Unit"}]
assert blocks, "no Unit result materialization exercised"
for block in blocks:
    assert block["type"] == {"t": "fqn", "name": "kotlin.Unit"}, block
    statements = executable(block["stmts"])
    assert len(statements) == 1 and statements[0]["k"] == "exprStmt", block
    call = statements[0]["expr"]
    if call["k"] == "delegateInvoke":
        result = call["funcType"]["ret"]
    else:
        result = (call.get("memberRef", {}).get("returnType")
                  or methods.get(call.get("method"), {}).get("ret") or call.get("ret") or call.get("type"))
    assert result in ({"t": "fqn", "name": "void"}, {"t": "fqn", "name": "System.Void"}), call
    field = block["result"]["fieldRef"]
    assert field["kind"] == "field" and field["name"] == "INSTANCE", field
    assert field["assembly"] == "DotKt.Stdlib", field
    assert field["declaringType"] == {"t": "fqn", "name": "kotlin.Unit"}, field
    assert field["returnType"] == {**field["declaringType"], "assembly": "DotKt.Stdlib"}, field

if lane == "basic":
    returned = executable(methods["unitReturnedValue"]["body"])[0]["value"]
    assert returned in blocks, returned
    discarded = methods["unitDiscardedCall"]["body"]
    assert not any(unit_read(node) for node in objects(discarded)), discarded
    assert sum(node.get("method") == "unitValueEffect" for node in objects(discarded)) == 1
    constrained = methods["unitConstrainedValue"]["body"]
    assert not any(unit_read(node) for node in objects(constrained)), constrained
    carrier = {"t": "fqn", "name": "UnitCallSource$star"}
    calls = [node for node in objects(constrained)
             if node.get("k") in ("constrainedCall", "callInstance")
             and node.get("iface", node.get("ownerType")) == carrier]
    assert len(calls) == 1, calls
    assert calls[0]["ret"] == calls[0]["calleeRet"], calls
    assert calls[0]["ret"] in ({"t": "fqn", "name": "object"}, {"t": "fqn", "name": "System.Object"}), calls
    if calls[0]["k"] == "callInstance":
        assert calls[0]["virtual"] is True and calls[0]["recv"]["type"] == carrier, calls
    projections = [node for node in objects(constrained)
                   if node.get("k") == "cast" and node.get("e") is calls[0]]
    assert len(projections) == 1 and projections[0]["type"] == {"t": "fqn", "name": "kotlin.Unit"}, projections
elif lane == "consumer":
    returned = executable(methods["referencedUnitReturn"]["body"])[0]["value"]
    assert returned in blocks, returned
    assert executable(returned["stmts"])[0]["expr"]["memberRef"]["returnType"]["name"] in ("void", "System.Void")
else:
    raise AssertionError(f"unknown fixture lane: {lane}")
print(f"{lane}: consumed Unit values use exact void calls and resolved singleton reads")
