"""Bind synthetic test operands to the reference image emitted for this run."""
import re
import struct
import sys
from pathlib import Path


def definition_rows(path):
    with Path(path).open("rb") as rows:
        module = rows.read(32).decode("ascii")
        while header := rows.read(8):
            token, length = struct.unpack("<II", header)
            yield rows.read(length).decode(), f"{module}:{token:08X}"


if __name__ == "__main__":
    bindings = dict(definition_rows(sys.argv[1]))
    for path in Path(sys.argv[2]).glob("*.bir.json"):
        original = path.read_text()
        bound = re.sub(r'("(?:declarationId|constructorDeclarationId|delegationDeclarationId)"\s*:\s*")([^"]+)"',
                       lambda m: m[1] + bindings.get(m[2], m[2]) + '"', original)
        if original != bound:
            (Path(sys.argv[3]) / path.name).write_text(bound)
