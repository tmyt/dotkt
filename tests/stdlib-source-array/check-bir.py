import json
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from stdlib_rows import definition_rows


def nodes(value):
    if isinstance(value, dict):
        yield value
        for child in value.values():
            yield from nodes(child)
    elif isinstance(value, list):
        for child in value:
            yield from nodes(child)


def fqn(name):
    return {"t": "fqn", "name": name}


root = Path(sys.argv[1])
probe = json.loads((root / "SourceArrayProbe.bir.json").read_text())
# Executing the ordinary vararg body can produce the same array as the intrinsic.
# Check both declarations at the selection boundary, before either is lowered.
standard = json.loads((root / "UIntArray.bir.json").read_text())
for file, expected in [(standard, "arrayOf"), (probe, None)]:
    factory, = [method for method in file["methods"] if method["name"] == "uintArrayOf"]
    assert factory.get("stdlibFactory") == expected, factory

methods = {method["name"]: method for method in probe["methods"] if method["name"] != "chooseArray"}
native_array = {**fqn("System.Array"), "assembly": "System.Runtime"}
families = ["Byte", "Short", "Int", "Long", "Float", "Double", "Char", "Boolean",
            "UByte", "UShort", "UInt", "ULong", "Generic"]
for family in families:
    method = methods[f"source{family}Array"]
    calls = [node for node in nodes(method["body"]) if node.get("k") == "callStatic"
             and node.get("method") == "consumeNativeArray"]
    assert len(calls) == 1, family
    call = calls[0]
    assert call["memberSignature"] == [native_array], family
    assert call["memberReturnType"] == method["ret"] == native_array, family
    assert call["args"][0]["k"] == "local", f"unexpected argument conversion: {family}"

for name, expected in [("sourceArrayOverload", native_array), ("sourceObjectOverload", fqn("kotlin.Any"))]:
    calls = [node for node in nodes(methods[name]["body"]) if node.get("method") == "chooseArray"]
    assert len(calls) == 1 and calls[0]["memberSignature"] == [expected], name

native = [node for node in nodes(methods["sourceArrayNativeLength"]["body"])
          if node.get("k") == "callInstance" and node.get("method") == "Length"]
assert len(native) == 1 and native[0]["target"]["ownerType"] == native_array, native
assert native[0]["recv"]["type"] == native_array, native
key = native[0]["target"]["nativeMethodKey"]
reference, = [node for node in nodes(methods["sourceArrayUnboundLength"]["body"])
              if node.get("k") == "new" and "propertyFunction" in node]
lifted_type, = [declaration for declaration in probe["types"]
                if any(ctor.get("declarationId") == reference["constructorDeclarationId"]
                       for ctor in declaration.get("ctors", []))]
for entry in ("get", "invoke"):
    method, = [method for method in lifted_type["methods"] if method["name"] == entry]
    receiver, = method["params"]
    assert receiver["type"] == fqn("kotlin.CharArray"), receiver
    call, = [node for node in nodes(method["body"])
             if node.get("k") == "callInstance" and node.get("method") == "Length"]
    recv = call["recv"]
    assert recv["k"] == "local" and recv["binding"] == receiver["binding"], (entry, recv, receiver)
    assert call["target"]["ownerType"] == native_array and call["target"]["nativeMethodKey"] == key, call
bound = [node for node in nodes(methods["sourceArrayBound"]["body"]) if node.get("method") == "boundedArray"]
assert len(bound) == 1 and bound[0]["typeArgs"] == [fqn("kotlin.CharArray")], bound
assert bound[0]["memberMethodTypeParams"][0]["constraints"] == [native_array], bound

expected = {"kotlin.Array"} | {"kotlin." + family + "Array" for family in families if family != "Generic"}
found = set()
for path in root.glob("*.bir.json"):
    for declaration in json.loads(path.read_text()).get("types", []):
        name = declaration["name"]
        if name not in expected:
            continue
        assert name not in found, f"duplicate source array declaration: {name}"
        found.add(name)
        assert declaration["base"] is None, f"native lookup base leaked into {name}"
        assert len(declaration.get("typeParams", [])) == (1 if name == "kotlin.Array" else 0), name
assert found == expected, (found, expected)

stub_name = "kotlin.reflect.ClrPropertyStub"
stub = [declaration for path in root.glob("ClrPropertyStub.bir.json")
        for declaration in json.loads(path.read_text())["types"] if declaration["name"] == stub_name]
assert len(stub) == 1 and len(stub[0]["ctors"]) == 1, stub
bindings = dict(definition_rows(sys.argv[3]))
ctor_id = bindings[stub[0]["ctors"][0]["declarationId"]]
properties = json.loads((Path(sys.argv[2]) / "MetadataPropertyReference.bir.json").read_text())
delegations = [ctor for declaration in properties["types"]
               if (declaration.get("base") or {}).get("name") == stub_name for ctor in declaration["ctors"]]
assert len(delegations) == 1 and delegations[0]["delegationDeclarationId"] == ctor_id, delegations
allocations = [node for node in nodes(properties) if node.get("k") == "new"
               and node["type"].get("name") == stub_name]
assert allocations and all(node["constructorDeclarationId"] == ctor_id for node in allocations), allocations
print("source array calls, bounds and property constructor ownership: OK")
