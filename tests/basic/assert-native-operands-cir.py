"""CLR object slots must not hide concrete loads behind projected-array publication."""
import json
import sys
from pathlib import Path


def walk(value):
    if isinstance(value, dict):
        yield value
        for item in value.values():
            yield from walk(item)
    elif isinstance(value, list):
        for item in value:
            yield from walk(item)


cir = json.loads(Path(sys.argv[1]).read_text())
view = next(t for t in cir["types"] if t["name"] == "NativeOperandView")
methods = {m["name"]: m for m in view["methods"]}


def check(name, temporaries, publication=None):
    nodes = list(walk(methods[name]))
    saved = [n for n in nodes if n.get("k") == "var" and n["name"].startswith("$nativeOperand$")]
    calls = [n for n in nodes if n.get("k") == "callStatic" and n["method"].startswith("exposeProjected")]
    assert len(saved) == temporaries, (name, len(saved))
    actual = [c["method"] for c in calls]
    assert actual == ([publication] if publication else []), (name, actual)
    return nodes


def operands(nodes):
    return [arg["k"] for n in nodes if n.get("k") in ("clrStatic", "clrGenericStatic")
            for arg in n["args"]]


assert operands(check("load", 0)) == ["this"]
check("boxed", 0)
check("invoke", 0)
check("enqueue", 1, "exposeProjectedValue")
assert operands(check("typed", 0)) == ["local", "local"]
assert operands(check("mixed", 1, "exposeProjectedValue")) == ["this", "local"]
assert operands(check("swap", 1, "exposeProjectedValue")) == ["local", "this"]
for method in ("vector", "clear", "dynamic", "generic", "list"):
    check(method, 1, "exposeProjectedValue")
check("batch", 2, "exposeProjectedArrays")
