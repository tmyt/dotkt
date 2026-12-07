#!/usr/bin/env python3
"""Hand the exact successful NUnit outputs to the CI-wide IR and IL gates."""
from pathlib import Path
import shutil
import sys


ROOT = Path(__file__).resolve().parents[2]
IR = "nunit-ir-corpus.list"
IL = "nunit-ilverify.list"
KINDS = {IR: (".bir.json", ".cir.json"), IL: (".dll",)}


def records(manifest, root, kinds):
    paths = set()
    for name in manifest.read_text(encoding="utf-8-sig").splitlines():
        path = (root / name).resolve(strict=True)
        if not path.is_file() or not path.name.endswith(kinds):
            raise ValueError(f"unexpected corpus file: {name}")
        paths.add(path.relative_to(root))
    if not paths or any(not any(p.name.endswith(kind) for p in paths) for kind in kinds):
        raise ValueError(f"incomplete corpus: {manifest}")
    return sorted(paths)


def stage(root, output):
    output.mkdir(parents=True, exist_ok=False)
    for manifest, kinds in KINDS.items():
        files = records(root / "build" / manifest, root, kinds)
        payload = files if manifest == IR else {
            dep.relative_to(root)
            for asm in files
            for dep in (root / asm.parent).glob("*.dll")
            if dep.is_file()
        }
        for path in payload:
            dest = output / "files" / path
            dest.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(root / path, dest)
        (output / manifest).write_text("".join(f"{p}\n" for p in files), encoding="utf-8")


def join(root, shards):
    joined = {}
    for manifest, kinds in KINDS.items():
        emitted = {}
        for shard in shards:
            files = (shard / "files").resolve()
            for path in records(shard / manifest, files, kinds):
                if path in emitted:
                    raise ValueError(f"multiple NUnit shards produced {path}")
                emitted[path] = files / path
        joined[manifest] = emitted
    for manifest, files in joined.items():
        (root / "build" / manifest).write_text(
            "".join(f"{files[p]}\n" for p in sorted(files)), encoding="utf-8"
        )


if __name__ == "__main__":
    args = sys.argv[1:]
    if len(args) == 2 and args[0] == "stage":
        stage(ROOT, Path(args[1]))
    elif len(args) == 3 and args[0] == "join":
        join(ROOT, [Path(path) for path in args[1:]])
    else:
        sys.exit("usage: ci_corpus.py stage <output> | join <core-output> <roundtrip-output>")
