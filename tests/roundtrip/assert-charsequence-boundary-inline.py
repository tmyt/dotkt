import json
import sys
from pathlib import Path
from carrier_inspection import executable_payload


def walk(value):
    if isinstance(value, dict):
        yield value
        for child in value.values():
            yield from walk(child)
    elif isinstance(value, list):
        for child in value:
            yield from walk(child)


polymorphic = sys.argv[1] == "--polymorphic"
paths = sys.argv[2:] if polymorphic else sys.argv[1:]
producer, bir, cir = [json.loads(Path(path).read_text()) for path in paths[:3]]
method, = [method for method in producer["methods"] if method.get("name") == "inlineSequenceIndex"]
attribute, = [attribute for attribute in method.get("attrs", [])
              if attribute.get("attr", {}).get("name") == "DotKt.Runtime.CompilerServices.KotlinBodyAttribute"]
payload = executable_payload(attribute, paths[3])
assert payload.get("body"), "missing producer inline body"
assert any(node.get("k") == "callInline" and node.get("callee", "").endswith(".inlineSequenceIndex")
           for node in walk(bir)), "consumer stopped exercising the imported inline declaration"
method_name = ("importedInlineReceiversAdaptStringsAndRetainCustomSequences" if polymorphic else
               "importedReceiverBodiesAndInlineSplicesUseTheSelectedRepresentation")
consumer_method, = [node for node in walk(cir) if node.get("name") == method_name and node.get("body")]
assert not any(node.get("method") == "inlineSequenceIndex" and node.get("k") in {"callStatic", "callInstance"}
               for node in walk(cir)), "consumer fell back to a non-spliced wrapper call"
nodes = list(walk(consumer_method["body"]))
for name, native in (("get_length", "nativeLength"), ("get", "nativeChar")):
    assert any(node.get("method") == native for node in nodes), f"missing native {name} path"
    assert any(node.get("memberRef", {}).get("name") == name
               and node["memberRef"].get("declaringType", {}).get("name") == "dotkt$CharSequence"
               and node["memberRef"].get("assembly") == "DotKt.Stdlib"
               for node in nodes), f"missing nominal {name} dispatch"
print("CharSequence producer payload is consumed by actual cross-DLL inline splicing")
