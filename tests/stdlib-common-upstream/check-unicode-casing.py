#!/usr/bin/env python3
"""Offline check of the exact pinned, upstream-generated full-casing sources."""
import hashlib
import json
from pathlib import Path

root = Path(__file__).resolve().parents[2]
manifest = json.loads((Path(__file__).with_name("unicode-casing-v2.4.21.json")).read_text())
def require(value, message):
    if not value:
        raise SystemExit(f"Unicode casing: {message}")

require(manifest["revision"] == "9180ce6a7a7d3627f88b424717583f28ddca052d", "unexpected Kotlin revision")
require(manifest["unicodeVersion"] == "13.0.0", "unexpected Unicode data version")
require(len(manifest["files"]) == 11, "source membership changed")
names = set()
for row in manifest["files"]:
    require(row["name"] not in names, f"duplicate {row['name']}")
    names.add(row["name"])
    path = root / manifest["targetDirectory"] / row["name"]
    source = path.read_bytes()
    adaptation = row.get("adaptation")
    if adaptation:
        require(row["name"] == "_TitlecaseMappings.kt", "unexpected adapted source")
        require(adaptation == "pinned-uppercase-fallback-and-final-newline", "unexpected adaptation")
        before, after = b"return uppercaseChar()", b"return uppercaseCharImpl()"
        require(source.count(after) == 1 and before not in source, "titlecase fallback changed")
        # CLR's public uppercaseChar remains host-backed. The full titlecase
        # path needs the pinned fallback; the upstream file has no final LF.
        require(source.endswith(b"\n"), "titlecase final newline missing")
        source = source.replace(after, before)[:-1]
    require(len(source) == row["bytes"], f"{path}: upstream byte count differs")
    blob = b"blob " + str(len(source)).encode("ascii") + b"\0" + source
    require(hashlib.sha1(blob).hexdigest() == row["gitBlob"], f"{path}: pinned source/table differs")
print(f"Unicode casing: {len(names)} exact Kotlin {manifest['kotlinVersion']} generated sources, Unicode {manifest['unicodeVersion']} (offline)")
