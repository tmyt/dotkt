import json
from pathlib import Path
import sys

source, target = map(Path, sys.argv[1:])
bir = json.loads(source.read_text(encoding="utf-8"))


def objects(value):
    if isinstance(value, dict):
        yield value
        for child in value.values():
            yield from objects(child)
    elif isinstance(value, list):
        for child in value:
            yield from objects(child)


calls = [
    node
    for node in objects(bir)
    if node.get("k") == "callInstance"
    and node.get("prop") == "get"
    and node.get("method") == "value"
    and node["target"]["ownerType"].get("classifier", {}).get("name") == "AccessorParent"
]
assert len(calls) == 1, "expected the star-projected inherited getter call"
call = calls[0]
selected = call["target"].pop("declarationId")
assert any(edge.get("declarationId") == selected for edge in call["target"]["overrides"])
call["target"].pop("overrides")
call["method"] = "other"
target.write_text(json.dumps(bir), encoding="utf-8")
