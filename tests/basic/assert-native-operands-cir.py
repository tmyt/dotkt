"""CLR object slots must not hide concrete loads behind projected-array publication."""
import json
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "roundtrip"))
from cir_operands import objects, operand


cir = json.loads(Path(sys.argv[1]).read_text())
view = next(t for t in cir["types"] if t["name"] == "NativeOperandView")
methods = {m["name"]: m for m in view["methods"]}
native_calls = {"clrStatic", "clrGenericStatic", "clrInstance", "clrGenericInstance", "delegateInvoke"}


def check(name, temporaries, publication=None, *, definition=None):
    body = (methods[name] if definition is None else definition)["body"]
    nodes = list(objects(body))
    saved = []
    # Staging is local to the block producing the native call. Exclude source
    # locals and null-check temporaries, and match the call's actual slot reads.
    for block in nodes:
        if block.get("k") != "valueBlock" or block["result"]["k"] not in native_calls:
            continue
        call = block["result"]
        values = ([call["recv"]] if "recv" in call else []) + call["args"]
        reads = [value for value in values if operand(body, call, value) is not value]
        assert [n["slot"] for n in block["stmts"] if n["k"] == "var"] == [
            value["operand"]["index"] for value in reads
        ], (name, block)
        saved.extend(reads)
    calls = [n for n in nodes if n.get("k") == "callStatic" and n["method"].startswith("exposeProjected")]
    assert len(saved) == temporaries, (name, len(saved))
    actual = [c["method"] for c in calls]
    assert actual == ([publication] if publication else []), (name, actual)
    if publication:
        published = calls[0]["args"]
        if publication == "exposeProjectedArrays":
            assert len(published) == 1 and published[0]["k"] == "newArray", (name, published)
            published = published[0]["elems"]
        assert [value["ptr"] if value["k"] == "byrefLoad" else value for value in published] == saved, (
            name, published, saved
        )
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
for method in ("vector", "clear", "dynamic", "list"):
    check(method, 1, "exposeProjectedValue")

# The typed CLR entry forwards to the source declaration's selected local
# MethodDef. The Kotlin implementation, not the facade, owns publication.
forwarder, = (node for node in check("generic", 0) if node.get("k") == "callInstance")
assert forwarder["ownerType"]["localDefinition"] and forwarder["ownerType"]["name"] == view["name"], forwarder
slot = forwarder["localMethodDefinitionSlot"]
core, = (method for method in view["methods"] if method.get("localMethodDefinitionSlot") == slot)
assert core["definitionKey"] and forwarder["sig"] == [p["type"] for p in core["params"]], forwarder
check("generic", 1, "exposeProjectedValue", definition=core)
check("batch", 2, "exposeProjectedArrays")
print("native operands: exact staged slots and projected-array publication")
