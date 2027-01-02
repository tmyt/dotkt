#!/usr/bin/env python3
"""Consume a prepacked DotKtX graph with an isolated candidate SDK."""
import argparse
import io
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tarfile
import xml.etree.ElementTree as ET
from xml.sax.saxutils import quoteattr
from zipfile import ZipFile


SDK = ("DotKt.Sdk", "DotKt.Sdk.Mpp", "DotKt.Stdlib", "DotKt.Toolchain")
STDLIB, TOOLCHAIN = SDK[-2:]
ATOMIC, COROUTINES = "DotKtX.AtomicFU", "DotKtX.Coroutines"
CORE, JSON = "DotKtX.Serialization.Core", "DotKtX.Serialization.Json"
COMPOSE = "DotKtX.AndroidX.Compose.Runtime"
COMPILER = "DotKtX.AndroidX.Compose.Compiler"
CASES = (
    ("coroutines", "smoke", "smoke", (COROUTINES, ATOMIC), None),
    ("compose", "package-smoke", "compose-smoke",
     (COMPOSE, "DotKtX.AndroidX.Annotation", COMPOSE + ".Annotation",
      "DotKtX.AndroidX.Collection", COROUTINES, ATOMIC, COMPILER), COMPILER),
    ("serialization", "package-smoke", "json", (JSON, CORE), CORE),
)
TARGETS = ("net8.0", "net10.0")
VERSION = r"[0-9]+\.[0-9]+\.[0-9]+"


def need(ok, message):
    if not ok:
        raise SystemExit(message)


def numbers(version):
    return tuple(map(int, version.split("-", 1)[0].split(".")))


def select(directory, ids, candidate, previous=False, sdk=False):
    wanted = {name.lower(): name for name in ids}
    result = {}
    for path in sorted(directory.glob("*.nupkg")):
        with ZipFile(path) as archive:
            spec, = [entry for entry in archive.namelist() if entry.lower().endswith(".nuspec") and "/" not in entry]
            metadata = ET.fromstring(archive.read(spec)).find("{*}metadata")
        name = wanted.get(metadata.findtext("{*}id").lower())
        # NuGet omits build metadata (e.g. the upstream library version) in assets keys.
        version = metadata.findtext("{*}version").partition("+")[0]
        if name is None or sdk and version != candidate:
            continue
        need(name not in result, f"Multiple packages for {name}: {result.get(name)}, {path}")
        if not sdk:
            private = {item.lower() for item in (*SDK[:2], TOOLCHAIN, "DotKtX.AtomicFU.Compiler")}
            need(not any(d.get("id").lower() in private for d in metadata.findall(".//{*}dependency")),
                 f"Private build dependency in {path.name}")
            if name != COMPILER:
                groups = metadata.findall("{*}dependencies/{*}group")
                need(groups, f"Missing runtime dependency groups in {path.name}")
                for group in groups:
                    floors = [d.get("version", "") for d in group.findall("{*}dependency")
                              if d.get("id").lower() == STDLIB.lower()]
                    valid = floors == [candidate] if not previous else (
                        len(floors) == 1 and re.fullmatch(VERSION, floors[0])
                        and (0, 10, 0) <= numbers(floors[0]) < numbers(candidate))
                    need(valid, f"Wrong Stdlib floor in {path.name} ({group.get('targetFramework')}): {floors}")
        result[name] = (path, version)
    need(result.keys() == set(ids), f"Missing packages in {directory}: {', '.join(sorted(ids - result.keys()))}")
    return result


def archive_consumer(checkout, src, project_dir, oracle_dir):
    git_env = dict(os.environ, GIT_NO_LAZY_FETCH="1")
    commit = subprocess.check_output(["git", "-C", checkout, "rev-parse", "HEAD"], env=git_env, text=True).strip()
    paths = {f"tests/{project_dir}", f"tests/{oracle_dir}"}
    data = subprocess.check_output(["git", "-C", checkout, "archive", commit, "Directory.Build.props", *sorted(paths)],
                                   env=git_env)
    with tarfile.open(fileobj=io.BytesIO(data)) as archive:
        archive.extractall(src, (f for f in archive if Path(f.name).name.lower() != "nuget.config"), filter="data")
    print(f"{checkout.name} consumer at {commit}", flush=True)


def check_assets(artifacts, project, ids, plugin, packages, cache, feed, config, tfm):
    obj = artifacts / "obj" / project
    bin_dir = artifacts / "bin" / project / "Release" / tfm
    assets = json.loads((obj / "project.assets.json").read_text())
    restore = assets["project"]["restore"]
    need(set(restore["sources"]) == {str(feed)} and restore["configFilePaths"] == [str(config)]
         and set(map(Path, assets["packageFolders"])) == {cache}, f"Non-isolated restore: {obj}")
    graph = {key.lower(): row for key, row in assets["targets"][tfm].items()}
    direct = {key.lower() for key in assets["project"]["frameworks"][tfm]["dependencies"]}
    need(direct == {name.lower() for name in (ids[0], STDLIB, TOOLCHAIN)}, f"Wrong direct dependencies: {obj} {tfm}")
    expected = {f"{name}/{packages[name][1]}".lower(): name for name in (*ids, STDLIB, TOOLCHAIN)}
    need(graph.keys() == expected.keys(), f"Wrong package closure: {obj} {tfm}: {sorted(graph)}")
    plugins = set()
    for key, name in expected.items():
        row = graph[key]
        need(row["type"] == "package", f"Not a package: {obj} {tfm} {key}")
        with ZipFile(packages[name][0]) as archive:
            entries = set(archive.namelist())
            if name not in (COMPILER, TOOLCHAIN):
                lib = f"lib/{tfm}/{name}.dll"
                if lib not in entries and name != STDLIB:
                    lib = f"lib/net8.0/{name}.dll"
                ref = "ref/" + lib[4:]
                need((ref if ref in entries else lib) in row.get("compile", {}) and lib in row.get("runtime", {}),
                     f"Wrong compile/runtime assets: {obj} {tfm} {key}")
                need((bin_dir / f"{name}.dll").read_bytes() == archive.read(lib),
                     f"Wrong deployed library: {bin_dir} {key}")
            if name == plugin:
                for jar in sorted(e for e in entries if e.startswith("tools/") and e.endswith(".jar")):
                    path = cache / key / jar
                    need(path.read_bytes() == archive.read(jar), f"Wrong packaged plugin bytes: {path}")
                    plugins.add(f"-Xplugin={path}")
                need(plugins, f"No packaged plugin JAR: {key}")
    rsp = obj / "Release" / tfm / "dotkt-plugins.rsp"
    actual = {json.loads(line) for line in rsp.read_text(encoding="utf-8").splitlines()
              if line.startswith('"-Xplugin=')} if rsp.exists() else set()
    need(actual == plugins, f"Wrong compiler plugins in {rsp}: {actual}; expected {plugins}")
    return bin_dir


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for arg in ("sdk_feed", "sdk_version", "packages", "checkouts", "work"):
        parser.add_argument(arg, type=str if arg == "sdk_version" else lambda p: Path(p).resolve())
    parser.add_argument("--previous", action="store_true")
    args = parser.parse_args()
    version, work = args.sdk_version, args.work
    need(re.fullmatch(VERSION + r"(?:-[a-zA-Z0-9.-]+)?", version), f"Invalid candidate version: {version}")
    ids = {name for _, _, _, graph, _ in CASES for name in graph}
    packages = select(args.sdk_feed, set(SDK), version, sdk=True)
    packages.update(select(args.packages, ids, version, previous=args.previous))
    work.mkdir()
    feed, cache, config = work / "feed", work / "packages", work / "NuGet.Config"
    feed.mkdir()
    (work / "tmp").mkdir()
    for path, _ in packages.values():
        shutil.copyfile(path, feed / path.name)
    config.write_text(f'<configuration><packageSources><clear/><add key="local" value={quoteattr(str(feed))}/>'
                      '</packageSources><fallbackPackageFolders><clear/></fallbackPackageFolders></configuration>\n')
    (work / "global.json").write_text(json.dumps({"msbuild-sdks": dict.fromkeys(SDK[:2], version)}))
    # Keep the committed compiler options, but do not inherit options outside the checked plugin response file.
    env = dict(((key, value) for key, value in os.environ.items() if key.lower() != "dotktkotcoptions"),
               DOTNET_CLI_HOME=str(work / "dotnet"), NUGET_PACKAGES=str(cache), TMPDIR=str(work / "tmp"),
               DOTNET_NOLOGO="1", DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="true",
               DOTNET_ROLL_FORWARD="LatestPatch")
    for component, project, oracle, graph, plugin in CASES:
        src = work / component
        archive_consumer(args.checkouts / f"dotktx.{component}", src, project, oracle)
        project_path = src / "tests" / project / f"{project}.ktproj"
        tree = ET.parse(project_path)
        if component == "coroutines":
            # The tracked source smoke uses the producer directly. Keep its code and oracle, not the source edge.
            reference = tree.find(".//ProjectReference")
            if reference is not None:
                need(reference.get("Include") == "../../src/DotKtX.Coroutines/DotKtX.Coroutines.ktproj",
                     f"Unexpected source reference in {project_path}")
                reference.tag = "PackageReference"
                reference.attrib.update(Include=COROUTINES, Version=f"[{packages[COROUTINES][1]}]")
                props = tree.find("PropertyGroup")
                ET.SubElement(props, "TargetFramework")
                ET.SubElement(props, "TargetFrameworks").text = ";".join(TARGETS)
                tree.write(project_path)
        assembly = tree.findtext(".//AssemblyName", project)
        subprocess.run(["dotnet", "build", project_path, "-c", "Release", "-m:1", "--disable-build-servers",
                        "-p:UseAppHost=false", "-p:ImportDirectoryBuildTargets=false",
                        f"-p:RestoreSources={feed}", f"-p:RestoreConfigFile={config}",
                        "-p:RestoreAdditionalProjectSources=", "-p:RestoreFallbackFolders=",
                        "-p:RestoreAdditionalProjectFallbackFolders=", "-p:NuGetAudit=false",
                        "-p:WarningsAsErrors=NU1603%3BNU1605%3BNU1608"],
                       check=True, cwd=src, env=env)
        expected = src / "tests" / oracle / "expected.txt"
        for tfm in TARGETS:
            output = check_assets(src / "artifacts", project, graph, plugin, packages, cache, feed, config, tfm)
            actual = work / f"{component}-{tfm}.actual"
            with actual.open("wb") as log:
                subprocess.run(["dotnet", output / f"{assembly}.dll"], check=True, cwd=src, env=env, stdout=log)
            need(actual.read_text() == expected.read_text(), f"Smoke output differs: {actual} vs. {expected}")
            print(f"PASS {component} {tfm}", flush=True)


if __name__ == "__main__":
    main()
