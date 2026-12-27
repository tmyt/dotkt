"""Compare the MSBuild target's returned classpath to the actual kotc response file."""

import os
from pathlib import Path
import shlex
import sys


def check(condition, message):
    if not condition:
        raise SystemExit(message)


project, returned, *arguments = sys.argv[1:]
check(arguments and len(arguments) % 2 == 0, "expected TFM[@RID] / response-file pairs")


def group_key(key):
    tfm, _, rid = key.partition("@")
    return tfm, rid


expected = {group_key(key): Path(rsp) for key, rsp in zip(arguments[::2], arguments[1::2])}
groups = {}
for record in Path(returned).read_text(encoding="utf-8-sig").splitlines():
    tfm, rid, kind, identity, source = record.split("|", 4)
    check(Path(identity).is_absolute() and Path(identity).exists(), f"invalid KLIB identity: {record}")
    if kind == "Stdlib":
        check(not source, f"the standard library row must not name a DLL: {record}")
    elif kind == "Reference":
        check(Path(source).is_absolute() and Path(source).is_file(), f"invalid source assembly: {record}")
    else:
        raise SystemExit(f"invalid classpath kind: {record}")
    groups.setdefault((tfm, rid), []).append((kind, identity))

check(groups.keys() == expected.keys(), f"unexpected classpath groups: {list(groups)}")
for key, rsp in expected.items():
    kinds, paths = zip(*groups[key])
    check(kinds == ("Stdlib",) + ("Reference",) * (len(paths) - 1),
          f"{key}: expected the standard library first, then only references")
    argv = shlex.split(rsp.read_text(encoding="utf-8-sig"))
    check(argv.count("-classpath") == 1, f"{key}: expected one -classpath argument in {rsp}")
    actual = argv[argv.index("-classpath") + 1].split(os.pathsep)
    check([Path(path).resolve() for path in paths] == [(Path(project) / path).resolve() for path in actual],
          f"{key}: compiler classpath differs from the returned MSBuild items")
