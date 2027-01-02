"""Test the current writer against immutable stable outputs; never run an old compiler."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile
import urllib.request
import zipfile

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
FIRST = "0.10.0"


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def core(version):
    return tuple(map(int, version.partition("-")[0].split(".")))


def prior_stable(version):
    # A shallow checkout has no tag history. Ask for refs only; the new
    # release tag already exists on the release runner and is not a baseline.
    refs = subprocess.check_output(
        ["git", "ls-remote", "--refs", "--tags", "origin", "v[0-9]*"], cwd=ROOT, text=True)
    tags = re.findall(r"refs/tags/v(\d+\.\d+\.\d+)$", refs, re.MULTILINE)
    return max((t for t in tags if core(FIRST) <= core(t) < core(version)),
               key=core, default=FIRST)


def baselines(version, pins):
    # The first stable writer is permanent. Keep later first writers of
    # additional profiles and the latest cumulative surface alongside it.
    if core(version) > core(FIRST) and FIRST not in pins:
        raise SystemExit(f"Missing the first stable DotKt ABI baseline ({FIRST})")
    if core(version) > core(FIRST) and os.environ.get("GITHUB_ACTIONS"):
        latest = prior_stable(version)
        if latest not in pins:
            raise SystemExit(f"Missing the latest stable DotKt ABI baseline ({latest})")
    for tag, sha in pins.items():
        if "-" in tag or "+" in tag or core(tag) < core(FIRST):
            raise SystemExit(f"Not a stable DotKt ABI baseline: {tag}")
        yield tag, sha


def asset(version):
    return f"DotKt-abi-{version}.zip"


def restore(version, expected, work):
    cache = Path(os.environ.get("XDG_CACHE_HOME", Path.home() / ".cache")) / "dotkt/abi"
    archive = cache / f"{expected}.zip"
    if not archive.exists():
        cache.mkdir(parents=True, exist_ok=True)
        url = f"https://github.com/tmyt/dotkt/releases/download/v{version}/{asset(version)}"
        with tempfile.TemporaryDirectory(dir=cache) as temp:
            download = Path(temp) / asset(version)
            urllib.request.urlretrieve(url, download)
            if digest(download) != expected:
                raise SystemExit(f"Unexpected ABI archive for {version}")
            download.replace(archive)
    elif digest(archive) != expected:
        raise SystemExit(f"Corrupt ABI cache: {archive}")
    output = work / version
    with zipfile.ZipFile(archive) as package:
        package.extractall(output)
    return output


def check_packages(inspector, version, graph, previous):
    command = ["dotnet", "msbuild", HERE / "CheckAbiPackages.proj", "-nologo",
               "-t:CheckPackages", f"-p:Candidate={graph.resolve()}", f"-p:Writer={version}",
               f"-p:ApiCompatInspector={inspector}"]
    for snapshot in previous or [None]:
        baseline = [] if snapshot is None else [f"-p:Previous={snapshot.resolve()}",
                                                f"-p:BaselineVersion={snapshot.name}"]
        # Report files are temporary evidence, not part of the candidate ABI snapshot.
        with tempfile.TemporaryDirectory(prefix="api-differences.", dir=graph.parent.resolve()) as reports:
            subprocess.run([*command, *baseline, f"-p:ApiCompatReportDirectory={reports}"], check=True)


def build_inspector(project, work):
    output = work.resolve() / project.stem
    subprocess.run(["dotnet", "build", project, "-c", "Release", "--nologo", "-v", "quiet",
                    "--artifacts-path", output / "artifacts", "-o", output / "bin"], check=True)
    return output / "bin" / (project.stem + ".dll")


def families():
    return (("net8.0", None), ("net10.0", "net8.0"))


def target_project(graph, family):
    return graph.parent / "projects/kotlin/obj/Release" / family


def check_portable_operations(inspector, graph, previous, tools):
    # Depend only on the selected operation, not on the writer's row number,
    # physical twin or private SDK. A lower-family library can be imported on
    # a higher target even when there is no shipped MethodDef to compare.
    # These are substitution edges exercised by run.sh, not an inference
    # from the numeric ordering of arbitrary target frameworks.
    for family, lower in families():
        reference = tools / "stdlib" / family
        output = graph / family / "stdlib-operations.json"
        inputs = [p / family / output.name for p in previous if (p / family).is_dir()]
        if lower:
            # The current lower ledger already includes all its retained keys.
            inputs.append(graph / lower / output.name)
        command = ["dotnet", inspector, "--stdlib-portable-roots",
                   reference / "kotlin-stdlib-clr-frontend.klib",
                   reference / "DotKt.Private.Stdlib.dll", graph / family / "DotKt.Stdlib.dll",
                   target_project(graph, family)]
        subprocess.run([*command, output, *inputs], check=True)
        if not previous and not lower:
            check_operation_controls(command, output)


def check_operation_controls(command, output):
    # Before a stable pin exists, simulate a prior writer that also published
    # a callable as an operand. The binding survives, but not that use today.
    current = json.loads(output.read_text())
    role = "kotlin.body.method"
    published = {r["key"] for r in current if r["role"] == role}
    key = next(r["key"] for r in current if r["role"] == "dotkt.method" and r["key"] not in published)
    retained = dict(key=key, role=role, reason="prior inline body")
    with tempfile.TemporaryDirectory(dir=output.parent) as scratch:
        prior = Path(scratch) / "prior.json"
        result = Path(scratch) / "retained.json"
        prior.write_text(json.dumps([retained]))
        subprocess.run([*command, result, prior], check=True)
        if retained not in json.loads(result.read_text()):
            raise SystemExit("a prior executable binding disappeared from the cumulative ledger")

        # The same selected row is a valid callable-reference identity but
        # cannot satisfy a previously published call merely by still existing.
        callable_keys = {r["key"] for r in current if r["role"] != "dotkt.stdlibContractReference"}
        identity_only = [dict(r, role=role) for r in current if r["key"] not in callable_keys]
        prior.write_text(json.dumps(identity_only))
        rejected = subprocess.run([*command, result, prior], capture_output=True, text=True)
        if rejected.returncode != 1 or not any(
            f"no current realization for portable stdlib definition {r['key']}:" in rejected.stderr
            for r in identity_only
        ):
            raise SystemExit(f"an identity alone was accepted as a call: {rejected.stderr}")

        missing = "0" * 64
        prior.write_text(json.dumps([dict(retained, key=missing)]))
        rejected = subprocess.run([*command, result, prior], capture_output=True, text=True)
        if rejected.returncode != 1 or f"missing portable stdlib definition {missing}" not in rejected.stderr:
            raise SystemExit(f"missing operation did not fail as expected: {rejected.stderr}")


def check_images(inspector, graph, previous, snapshots):
    # The first dry run restores a copy of this build for same-family checks.
    # It does not introduce a second lower-family cohort.
    for family, lower in families():
        current = graph / family
        same_family = [p / family for p in snapshots if (p / family).is_dir()]
        lower_family = [p / lower for p in (graph, *previous) if (p / lower).is_dir()] if lower else []
        subprocess.run(["dotnet", inspector, "--compare-layouts", current, *same_family], check=True)
        target = target_project(graph, family)
        if lower_family:
            subprocess.run(["dotnet", inspector, "--compare-family-layouts",
                            target, current, *lower_family], check=True)
        # Only the fixture's own ref and implementation share a FIR payload.
        # The public stdlib package supplies a single image per target.
        for image in ("AbiProducer.dll", "AbiMiddle.dll"):
            subprocess.run(["dotnet", inspector, "--compare-roles",
                            current / "ref" / image, current / image], check=True)
        for mode, replaced, inputs in (("--compare-published-roles", same_family, []),
                                       ("--compare-family-roles", lower_family, [target])):
            for frozen in replaced:
                for image in ("AbiProducer.dll", "AbiMiddle.dll", "DotKt.Stdlib.dll"):
                    subprocess.run(["dotnet", inspector, mode, frozen / image, current / image, *inputs], check=True)


def capture(feed, full_version, work):
    version = full_version.partition("+")[0]
    graph = work / "current"
    manifest = {
        "writer": full_version,
        "configuration": "Release",
        "targets": sorted(d.name for d in graph.glob("net*") if d.is_dir()),
        "revision": subprocess.check_output(
            ["git", "rev-parse", "HEAD"], cwd=ROOT, text=True).strip(),
        "dotnet": subprocess.check_output(["dotnet", "--version"], cwd=work, text=True).strip(),
        "packages": {p.name: digest(p) for p in sorted(feed.glob("DotKt.*.nupkg"))},
        "files": {p.relative_to(graph).as_posix(): digest(p)
                  for p in sorted(graph.rglob("*")) if p.is_file()},
    }
    (graph / "manifest.json").write_text(json.dumps(manifest, indent=2) + "\n")
    archive = work / asset(version)
    shutil.make_archive(str(archive.with_suffix("")), "zip", graph)
    return archive


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("feed", type=Path)
    parser.add_argument("version")
    parser.add_argument("work", type=Path)
    parser.add_argument("--release", action="store_true")
    args = parser.parse_args()
    version = args.version.partition("+")[0]
    pins = json.loads((HERE / "abi-baselines.json").read_text())
    required = list(baselines(version, pins))
    if args.release and ("-" in version or core(version) < core(FIRST)):
        # Validate required pins even on preview tags, but only Verify
        # replays them for previews. Previews never become baselines.
        return
    # Replay the same required pins against the exact feed supplied by Verify or
    # by the release pack job before capturing a new baseline.
    previous = [restore(tag, sha, args.work / "previous") for tag, sha in required]
    subprocess.run(["bash", HERE / "abi-baseline/run.sh", args.feed, version, args.work,
                    *previous], check=True)
    graph = args.work / "current"
    shutil.copyfile(args.feed / f"DotKt.Stdlib.{version}.nupkg", graph / "DotKt.Stdlib.nupkg")
    inspector = build_inspector(
        ROOT / "tests/roundtrip/metadata-inspector/CompanionMetadataInspector.csproj", args.work)
    tools = args.work / "packages" / "dotkt.toolchain" / version / "tools"
    check_portable_operations(inspector, graph, previous, tools)
    snapshots = previous
    if not previous and not args.release:
        # Exercise the archive paths and directional API check before V1.
        snapshot = args.work / "previous" / version
        shutil.unpack_archive(capture(args.feed, args.version, args.work), snapshot)
        snapshots = [snapshot]
    check_packages(inspector, version, graph, snapshots)
    check_images(inspector, graph, previous, snapshots)
    if args.release:
        archive = capture(args.feed, args.version, args.work)
        print(f"ABI baseline pin: {json.dumps({version: digest(archive)})}")
        if "GITHUB_OUTPUT" in os.environ:
            with open(os.environ["GITHUB_OUTPUT"], "a") as github:
                print(f"archive={archive.name}", file=github)


if __name__ == "__main__":
    main()
