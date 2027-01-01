"""Check that re-synthesized default closures retain their representation metadata."""
from carrier_inspection import type_payloads
import json
import sys

with open(sys.argv[1], encoding="utf-8") as source:
    document = json.load(source)

closures = [declaration for declaration in document["types"]
            if "roundtrip_defaultcompanion_DefaultCompanionCallbackKt$Closure" in declaration["name"]]
assert closures, "No materialized default closures were emitted"
source_arities = set()
frames = type_payloads(closures, facet="nullableFrame")
for declaration in closures:
    assert id(declaration) in frames, (declaration["name"], "Missing declaration-owned frame metadata")
    frame = frames[id(declaration)]
    source_arities.add(frame["sourceArity"])
    assert frame["nullable"] == [0], (declaration["name"], frame)
    # Capturing T and R does not add the callback body's storage demand to
    # the closure declaration. Its nullable capture remains in the frame.
    assert frame["storage"] == frame["nullableStorage"] == [], (declaration["name"], frame)
    assert len(declaration["typeParams"]) == frame["sourceArity"] + len(frame["nullable"])
    assert frame["order"] == list(range(len(declaration["typeParams"])))
assert source_arities == {1, 2}, source_arities
print("Default closure source-to-physical frames are preserved")
