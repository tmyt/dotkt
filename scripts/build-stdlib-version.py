#!/usr/bin/env python3
"""Prepare the Kotlin source and ilemit options from evaluated release properties."""

import hashlib
import json
import os
from pathlib import Path
import re
import sys
import tempfile


def publish(root, name, content):
    # Every build sees a stable source path for the same source bytes. A
    # concurrent build can publish the same file, but never a partial one.
    directory = root / hashlib.sha256(content).hexdigest()
    directory.mkdir(parents=True, exist_ok=True)
    path = directory / name
    if path.is_file() and path.read_bytes() == content:
        return path
    with tempfile.NamedTemporaryFile(dir=directory, delete=False) as staged:
        staged.write(content)
    try:
        os.replace(staged.name, path)
    finally:
        Path(staged.name).unlink(missing_ok=True)
    return path


def main():
    source, output = map(Path, sys.argv[1:])
    props = json.load(sys.stdin)["Properties"]
    kotlin = props["DotKtKotlinVersion"]
    components = kotlin.split(".")
    if len(components) != 3 or any(not re.fullmatch(r"0|[1-9][0-9]*", n) or int(n) > 255 for n in components):
        sys.exit(f"Invalid Kotlin stdlib version: {kotlin}")
    version_source, count = re.subn(
        rb"(?<=fun get\(\): KotlinVersion = KotlinVersion\()[0-9]+, [0-9]+, 255"
        rb"(?=\) // value is written here automatically during build)",
        ", ".join(components).encode(), source.read_bytes())
    if count != 1:
        sys.exit(f"Expected one upstream KotlinVersion build placeholder: {source}")

    attributes = {"AssemblyVersion": props["DotKtStdlibAssemblyVersion"],
                  "AssemblyFileVersion": props["FileVersion"],
                  "AssemblyInformationalVersion": props["InformationalVersion"]}
    options = {"outputType": "Library",
               "attributes": [{"type": name, "value": value} for name, value in attributes.items()],
               "assemblyMetadata": {"KotlinVersion": kotlin}}
    print(publish(output, source.name, version_source))
    print(publish(output, "assembly-options.json", json.dumps(options).encode()))


if __name__ == "__main__":
    main()
