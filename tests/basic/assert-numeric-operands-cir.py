#!/usr/bin/env python3
"""Mixed arithmetic conversions are authored in CIR, not silently injected by ilemit."""
import json
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "roundtrip"))
from cir_operands import objects


def fqn(name):
    return {"t": "fqn", "name": "System." + name}


with open(sys.argv[1], encoding="utf-8") as stream:
    cir = json.load(stream)
methods = {node["name"]: node for node in objects(cir)
           if "name" in node and "params" in node and "body" in node}


def binary(name, op):
    nodes = [node for node in objects(methods[name]["body"])
             if node.get("k") == "binOp" and node.get("op") == op]
    assert len(nodes) == 1, (name, nodes)
    return nodes[0]


def argument_operand(node, method, index):
    # Primitive consumer boundaries may state the parameter's existing type.
    # They must not replace the separately required numeric widening conversion.
    casts = []
    while node.get("k") == "cast":
        casts.append(node.get("type"))
        node = node["e"]
    assert node == {"k": "local", "operand": {"kind": "argument", "index": index}}, (method, node)
    parameter_type = methods[method]["params"][index]["type"]
    assert all(target == parameter_type for target in casts), (method, casts, node)


for name, op, converted, target in (
        ("numericLongLeft", "/", "rhs", "Int64"),
        ("numericLongRight", "+", "lhs", "Int64"),
        ("numericDoubleLeft", "/", "rhs", "Double"),
        ("numericDoubleRight", "+", "lhs", "Double"),
        ("numericFloatRight", "*", "lhs", "Single"),
        ("numericUnsigned", "/", "rhs", "UInt64")):
    node = binary(name, op)
    conversion = node[converted]
    assert conversion.get("k") == "conv" and conversion.get("to") == fqn(target), (name, node)
    argument_operand(conversion["e"], name, int(converted == "rhs"))
    other = node["rhs" if converted == "lhs" else "lhs"]
    argument_operand(other, name, int(converted == "lhs"))

addition = binary("numericChained", "+")
division = binary("numericChained", "/")
assert addition["lhs"]["k"] == "conv" and addition["lhs"]["to"] == fqn("Int64"), addition
assert division["lhs"]["k"] == "conv" and division["lhs"]["to"] == fqn("Double"), division
addition_input = division["lhs"]["e"]
while addition_input.get("k") == "cast" and addition_input.get("type") == fqn("Int64"):
    addition_input = addition_input["e"]
assert addition_input == addition, division

# Small storage types occupy Int32 evaluation-stack slots; Char's declared result still truncates explicitly.
small = binary("numericSmall", "+")
for side in ("lhs", "rhs"):
    assert small[side]["k"] == "conv" and small[side]["to"] == fqn("Int32"), small
char = binary("numericChar", "+")
assert char["lhs"]["k"] == "conv" and char["lhs"]["to"] == fqn("Int32"), char
assert any(node.get("k") == "conv" and node.get("to") == fqn("Char")
           and node.get("e") == char for node in objects(methods["numericChar"]["body"]))

shift = binary("numericShift", ">>>")
argument_operand(shift["lhs"], "numericShift", 0)
distance = shift["rhs"]
assert distance.get("k") == "binOp" and distance.get("op") == "&", shift
argument_operand(distance["lhs"], "numericShift", 1)
assert distance["rhs"].get("value") == {"a": "i32", "value": 63}, shift
assert not any(node.get("k") == "conv" for node in objects(distance)), shift
for name, op, side, target in (
        ("numericLoopRange", "+", "rhs", "Int64"),
        ("numericLoopUntil", "+", "lhs", "Int64"),
        ("numericLoopDownTo", "/", "lhs", "Double")):
    node = binary(name, op)
    assert node[side].get("k") == "conv" and node[side].get("to") == fqn(target), (name, node)
print("numeric operands: explicit widths, unsigned/narrow categories, nested operations and Int32 shift distance")
