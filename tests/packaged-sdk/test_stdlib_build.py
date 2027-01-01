#!/usr/bin/env python3
"""Exercise the real stdlib/pack scripts with compilers that leave partial outputs."""

import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile
import time
import unittest


ROOT = Path(__file__).resolve().parents[2]
BUILDS = {
    "klib": ("build-stdlib-klib.sh", "need_fe_klib", "clr-stdlib-frontend-klib/kotlin-stdlib-clr-frontend.klib"),
    "ref": ("build-stdlib-ref.sh", "need_stdlib_ref", "clr-stdlib/dll/DotKt.Private.Stdlib.dll"),
    "rt": ("build-stdlib-rt.sh", "need_stdlib_rt", "clr-stdlib-rt/dll/DotKt.Stdlib.dll"),
}
STAGES = ("shared:kotc", "ref:bir2cir", "ref:ilemit", "klib:kotc", "rt:kotc", "rt:bir2cir", "rt:ilemit", "rt:link")
FAMILY_PACK_STAGES = ("shared:kotc", "ref:bir2cir", "ref:ilemit", "rt:bir2cir", "rt:ilemit", "rt:link", "klib:kotc")


def standalone_stage_owner(stage):
    return "ref" if stage == "shared:kotc" else stage.split(":")[0]

# Only compiler processes are replaced; script control flow, fingerprints and packaging remain real.
COMPILER = r'''#!/usr/bin/env python3
import json
import os
from pathlib import Path
import sys
import time

args = sys.argv[1:]
family = os.environ.get("DOTKT_STDLIB_FAMILY", "net10.0")
floor = "8.0" if family == "net8.0" else "10.0"
expected_ref = Path(os.environ["DOTKT_NET8_REFPACK_DIR" if family == "net8.0" else "DOTKT_NET10_REFPACK_DIR"]) / "Framework.dll"
if Path(sys.argv[0]).name == "kotc":
    source, = (a for a in args if not a.startswith("-") and a.endswith("/KotlinVersion.kt"))
    assert "/clr-stdlib-version/" in source
    assert "-Xfragment-sources=common:" + source in args
    common = next(a.split("=", 1)[1] for a in args if a.startswith("-Xcommon-sources="))
    assert source in common.split(",")
    output = Path(args[args.index("-d") + 1])
    stage = "kotc"
    if os.environ.get("DOTKT_BUILD_KLIB") == "1":
        kind = "klib"
        assert Path(os.environ["DOTKT_STDLIB_ROWS"]).is_file()
    else:
        kind = "shared" if "clr-stdlib-shared" in output.parts else ("rt" if "clr-stdlib-rt" in output.parts else "ref")
        output = output / "partial.bir.json"
    if "DOTKT_TEST_ORDERED_DICTIONARY" in os.environ:
        map_copy, = (a for a in args if not a.startswith("-") and a.endswith("/NativeMapCopies.kt"))
        assert "-Xfragment-sources=clr:" + map_copy in args
        assert not any(a.endswith(".kt.inc") for a in args)
        with open(os.environ["TRACE"] + ".map-copies", "a") as trace:
            trace.write(json.dumps([kind, map_copy, Path(map_copy).read_text()]) + "\n")
elif args[0] == "msbuild":
    dotnet = os.environ["DOTKT_TEST_REAL_DOTNET"]
    os.execv(dotnet, [dotnet, *args])  # Real property evaluation, never compiler/tool builds.
elif args[0] in ("build", "pack"):
    with open(os.environ["TRACE"], "a") as trace:
        trace.write(args[0] + "\n")
    if args[0] == "build" and "DOTKT_TEST_SOURCE_REVISION" in os.environ:
        # MSBuild can update SourceLink/PDB bytes after a commit without any C# source mtime changing.
        if args[1] == "toolchain/ir/DotKt.Ir.csproj":
            output = Path("toolchain/ir/bin/Release/net10.0")
            output.mkdir(parents=True, exist_ok=True)
            (output / "DotKt.Ir.dll").touch()
        else:
            output = Path(args[args.index("-o") + 1])
        output.mkdir(parents=True, exist_ok=True)
        (output / "SourceLink.pdb").write_text(os.environ["DOTKT_TEST_SOURCE_REVISION"])
        for dll in output.glob("*.dll"):
            # A changed deterministic PDB ID also changes the DLL's debug directory, which is part of
            # the backend DLL fingerprint even though its C# implementation sources are unchanged.
            dll.write_text(dll.name + " " + os.environ["DOTKT_TEST_SOURCE_REVISION"])
    assemblies = {"service": "DotKt.Service", "watch": "DotKt.Watch",
                  "agent": "DotKt.UpdateAgent", "debugger": "DotKt.Debugger"}
    if args[0] == "build" and Path(args[1]).suffix == ".csproj" and Path(args[1]).stem in assemblies:
        project = Path(args[1])
        output = Path(args[args.index("-o") + 1])
        output.mkdir(parents=True, exist_ok=True)
        assembly = assemblies[project.stem]
        for suffix in (".dll", ".pdb", ".deps.json"):
            (output / (assembly + suffix)).write_text("fixture " + assembly + suffix + "\n")
        if project.stem in ("watch", "debugger"):
            (output / (assembly + ".runtimeconfig.json")).write_text("{}\n")
            (output / "DotKt.Edits.dll").write_text("fixture DotKt.Edits.dll\n")
            (output / "DotKt.Service.dll").write_text("fixture DotKt.Service.dll\n")
            (output / "DotKt.Service.pdb").write_text("fixture DotKt.Service.pdb\n")
        if project.stem != "agent":
            # Emulate copy-local of the exact tool outputs, including any simulated SourceLink changes.
            build = next(parent for parent in project.parents if parent.name == "toolchain").parent / "build"
            for relative in ("msbuild-bin/DotKt.Build.dll", "backend-bin/DotKt.Backend.dll",
                             "bir2cir-bin/DotKt.Ir.dll", "bir2cir-bin/bir2cir.dll", "ilemit-bin/ilemit.dll"):
                dependency = build / relative
                (output / dependency.name).write_bytes(dependency.read_bytes())
        conflicting_tool, _, conflicting_file = os.environ.get("DOTKT_TEST_BAD_HOSTING_OUTPUT", "").partition("/")
        if conflicting_tool == project.stem:
            (output / conflicting_file).write_text("conflicting copy\n")
    sys.exit(0)
elif args[1] == "--stdlib-ordered-dictionary":
    assert args[2:] == ["--compile-refs", str(expected_ref)]
    print(os.environ.get("DOTKT_TEST_ORDERED_DICTIONARY", "absent"))
    sys.exit(0)
elif args[1] == "--link-stdlib":
    stage, kind = "link", "rt"
    output = Path(args[2] + ".links")
elif Path(args[0]).stem == "dll2klib":
    stage, kind = "dll2klib", "refs"
    output = Path(args[args.index("--out") + 1]) / "Framework.klib"
    rsp, = (a[1:] for a in args if a.startswith("@"))
    assert Path(rsp).read_text().splitlines() == [str(expected_ref)]
else:
    stage = Path(args[0]).stem
    output = Path(args[1])
    kind = "rt" if "clr-stdlib-rt" in output.parts else "ref"
    output = output / (args[2] + ".dll" if stage == "ilemit" else "partial.cir.json")
    assert args[args.index("--target-framework-moniker") + 1] == ".NETCoreApp,Version=v" + floor
    assert args[args.index("--compile-refs") + 1].split(";")[0] == str(expected_ref)
name = kind + ":" + stage
if stage == "bir2cir":
    configuration = args[args.index("--configuration") + 1]
    with open(os.environ["TRACE"] + ".configuration", "a") as config_trace:
        config_trace.write(kind + ":" + configuration + "\n")
with open(os.environ["TRACE"], "a") as trace:
    trace.write(name + "\n")
with open(os.environ["TRACE"] + ".family", "a") as trace:
    trace.write(family + ":" + name + "\n")
if stage in ("kotc", "ilemit"):
    version_input = source if stage == "kotc" else args[args.index("--assembly-options") + 1]
    with open(os.environ["TRACE"] + ".version", "a") as version_trace:
        version_trace.write(json.dumps([name, version_input]) + "\n")
output.parent.mkdir(parents=True, exist_ok=True)
output.write_text("partial output\n")
if stage == "dll2klib" and os.environ.get("PROJECTION_STARTED"):
    sentinel = output.parent / ("owned-" + str(os.getpid()))
    sentinel.write_text("this invocation owns its generation\n")
    Path(os.environ["PROJECTION_STARTED"]).write_text(str(sentinel))
    deadline = time.monotonic() + 20
    while not Path(os.environ["PROJECTION_RELEASE"]).exists():
        if time.monotonic() >= deadline:
            sys.exit("projection release timed out")
        time.sleep(0.01)
    if not sentinel.exists():
        sys.exit("concurrent builder deleted an active projection")
if name == os.environ.get("FAIL_STAGE") and family == os.environ.get("FAIL_FAMILY", family):
    print("error: compiler failed after writing partial output", file=sys.stderr)
    sys.exit(41)
if stage == "dll2klib":
    output.write_text("complete projection\n")
if stage == "ilemit":
    Path(str(output) + ".definitions").write_text(os.environ.get("DOTKT_TEST_SOURCE_REVISION", "rows"))
if stage in ("ilemit", "link") or kind == "klib":
    output.write_text(family + " " + name + "\n")
'''


class StdlibBuildTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="dotkt-stdlib-build-")
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name) / "repo with spaces"
        self.root.mkdir()
        self.trace = self.root / "trace"
        for name in ("lib.sh", "dotkt.sh", "pack-nuget.sh", "build-stdlib.sh", "build-stdlib-version.py", *(b[0] for b in BUILDS.values())):
            self.copy("scripts/" + name)
        self.copy("eng/DotKt.StdlibFamily.props")
        # Pack guards and staging use the repository's current versions/templates, not test duplicates.
        shutil.copytree(ROOT / "packaging", self.root / "packaging",
                        ignore=shutil.ignore_patterns("bin", "obj", "tools", "lib"))
        for name in ("global.json", "README.md", "docs/user/getting-started.md"):
            self.copy(name)
        for name in ("common/src", "clr/common", "src", "unsigned/src"):
            (self.root / "libraries/stdlib" / name).mkdir(parents=True, exist_ok=True)
        self.write("libraries/stdlib/src/Empty.kt", "// fixture source\n")
        self.copy("libraries/stdlib/src/kotlin/util/KotlinVersion.kt")
        self.write("toolchain/kotc/build/install/kotc/bin/kotc", COMPILER, executable=True)
        self.write("bin/dotnet", COMPILER, executable=True)
        self.write("gradlew", "#!/usr/bin/env bash\nexit 0\n", executable=True)
        for tool in ("bir2cir", "ilemit", "dll2klib"):
            self.write(f"build/{tool}-bin/{tool}.dll", "fixture tool\n")
            self.write(f"build/{tool}-bin/DotKt.Ir.dll", "fixture shared IR\n")
        self.write("build/msbuild-bin/DotKt.Build.dll", "fixture build task\n")
        self.write("build/backend-bin/DotKt.Backend.dll", "fixture hosted backend\n")
        self.write("refs/Framework.dll", "fixture reference\n")
        self.write("refs8/Framework.dll", "fixture net8 reference\n")
        self.env = dict(os.environ, PATH=str(self.root / "bin") + os.pathsep + os.environ["PATH"],
                        TRACE=str(self.trace), DOTKT_TEST_REAL_DOTNET=shutil.which("dotnet"),
                        DOTKT_NET10_REFPACK_DIR=str(self.root / "refs"),
                        DOTKT_NET8_REFPACK_DIR=str(self.root / "refs8"))
        self.env.pop("DOTKT_STDLIB_FAMILY", None)
        self.env.pop("DOTKT_BUILD_KLIB", None)
        self.env.pop("DOTKT_BUILD_CONFIGURATION", None)
        self.env.pop("DOTKT_TEST_ORDERED_DICTIONARY", None)
        self.env.pop("DOTKT_TEST_BAD_HOSTING_OUTPUT", None)
        self.env.pop("FAIL_STAGE", None)

    def copy(self, name):
        target = self.root / name
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(ROOT / name, target)

    def write(self, name, content, executable=False):
        target = self.root / name
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_text(content)
        if executable:
            target.chmod(0o755)

    def run_bash(self, command, fail_stage="", fail_family=None):
        env = dict(self.env, FAIL_STAGE=fail_stage)
        env.pop("FAIL_FAMILY", None)
        if fail_family:
            env["FAIL_FAMILY"] = fail_family
        return subprocess.run(["bash", "-c", command], cwd=self.root,
                              env=env,
                              capture_output=True, text=True, timeout=30)

    def calls(self):
        return self.trace.read_text().splitlines() if self.trace.exists() else []

    def test_version_inputs_are_shared_and_version_changes_rebuild(self):
        trace = Path(str(self.trace) + ".version")
        result = self.run_bash("bash scripts/build-stdlib.sh --emit && source scripts/lib.sh && need_fe_klib")
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        before = dict(map(json.loads, trace.read_text().splitlines()))
        self.assertEqual(before["shared:kotc"], before["klib:kotc"])
        self.assertEqual(before["ref:ilemit"], before["rt:ilemit"])

        props = self.root / "packaging/DotKt.Versions.props"
        text = props.read_text()
        kotlin = re.search(r"<DotKtKotlinVersion>([^<]+)", text)[1]
        major, minor, patch = map(int, kotlin.split("."))
        patch = (patch + 1) % 255  # A different version that can never equal the upstream placeholder.
        version = f"{major}.{minor}.{patch}"
        release = re.search(r"<DotKtVersionPrefix>([^<]+)", text)[1]
        series, _, revision = release.rpartition(".")
        next_release = f"{series}.{int(revision) + 1}"
        suffix = re.search(r"<DotKtVersionSuffix>([^<]*)", text)[1]
        release_core = next_release + (f"-{suffix}" if suffix else "")
        props.write_text(text.replace(f"<DotKtKotlinVersion>{kotlin}<", f"<DotKtKotlinVersion>{version}<")
                              .replace(f"<DotKtVersionPrefix>{release}<", f"<DotKtVersionPrefix>{next_release}<"))
        self.trace.unlink()
        trace.unlink()
        result = self.run_bash("source scripts/lib.sh; need_fe_klib; need_stdlib_rt")
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertEqual(self.calls(), list(STAGES))
        after = dict(map(json.loads, trace.read_text().splitlines()))
        source = after["shared:kotc"]
        self.assertEqual(source, after["rt:kotc"])
        self.assertEqual(source, after["klib:kotc"])
        self.assertNotEqual(source, before["shared:kotc"])
        self.assertIn(f"fun get(): KotlinVersion = KotlinVersion({major}, {minor}, {patch})", Path(source).read_text())
        self.assertEqual(after["ref:ilemit"], after["rt:ilemit"])
        options = json.loads(Path(after["rt:ilemit"]).read_text())
        self.assertEqual(options["assemblyMetadata"], {"KotlinVersion": version})
        before_attributes = json.loads(Path(before["rt:ilemit"]).read_text())["attributes"]
        self.assertEqual({a["type"]: a["value"] for a in before_attributes}["AssemblyVersion"], "0.10.0.0")
        self.assertEqual({a["type"]: a["value"] for a in options["attributes"]}, {
            "AssemblyVersion": "0.10.0.0",
            "AssemblyFileVersion": f"{next_release}.0",
            "AssemblyInformationalVersion": f"{release_core}+kotlin-{version}",
        })

    def test_ordered_dictionary_source_matches_target_in_every_builder(self):
        base = "libraries/stdlib/clr/kotlin/collections/NativeMapCopies.kt"
        fragment = base.removesuffix(".kt") + ".OrderedDictionary.kt.inc"
        self.copy(base)
        self.copy(fragment)
        trace = Path(str(self.trace) + ".map-copies")
        for capability in ("present", "absent"):
            with self.subTest(capability=capability):
                self.env["DOTKT_TEST_ORDERED_DICTIONARY"] = capability
                # A new compile catalog must refresh the capability, even if
                # the optional source staged by an earlier build still exists.
                self.write("refs/Framework.dll", capability + " target catalog\n")
                trace.unlink(missing_ok=True)
                result = self.run_bash("bash scripts/build-stdlib.sh --emit && "
                                       "bash scripts/build-stdlib-klib.sh && "
                                       "bash scripts/build-stdlib-ref.sh && bash scripts/build-stdlib-rt.sh")
                self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
                entries = list(map(json.loads, trace.read_text().splitlines()))
                self.assertEqual([kind for kind, _, _ in entries], ["shared", "klib", "shared", "rt"])
                expected = (self.root / base).read_text()
                if capability == "present":
                    expected += (self.root / fragment).read_text()
                for _, source, content in entries:
                    self.assertEqual(Path(source).name, "NativeMapCopies.kt")
                    self.assertEqual(content, expected)

    def assert_failed_at(self, result, stage):
        self.assertNotEqual(result.returncode, 0, result.stdout + result.stderr)
        calls = self.calls()
        self.assertIn(stage, calls)
        self.assertEqual(calls[-1], stage, calls)
        self.assertNotIn("pack", calls)
        # A completed reference-projection prerequisite may remain cached, but
        # a failed stdlib artifact itself must never receive a success stamp.
        kind = stage.split(":")[0]
        output = self.root / "build" / BUILDS.get(kind, BUILDS["ref"])[2]
        self.assertFalse(Path(str(output) + ".toolstamp").exists())
        if stage.endswith("ilemit") or kind == "klib":
            self.assertTrue(output.is_file(), "the failing process must have left a partial artifact")

    def test_produced_configuration_is_forwarded_and_invalidates_only_backend_artifacts(self):
        command = "source scripts/lib.sh; need_fe_klib; need_stdlib_ref; need_stdlib_rt"
        configuration_log = Path(str(self.trace) + ".configuration")
        for configuration, expected in ((None, "Debug"), ("Release", "Release"), ("release", None),
                                        ("Release", None), ("Debug", "Debug"), ("Profile", None)):
            with self.subTest(configuration=configuration, expected=expected):
                if configuration is not None:
                    self.env["DOTKT_BUILD_CONFIGURATION"] = configuration
                if self.trace.exists():
                    self.trace.unlink()
                if configuration_log.exists():
                    configuration_log.unlink()
                result = self.run_bash(command)
                self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
                if expected is None:
                    self.assertFalse(configuration_log.exists(), "unchanged configuration rebuilt stdlib")
                    self.assertFalse(self.calls())
                else:
                    self.assertEqual(configuration_log.read_text().splitlines(), ["ref:" + expected, "rt:" + expected])
                    if configuration is not None:
                        self.assertNotIn("klib:kotc", self.calls(), "physical carrier transport invalidated frontend KLIB")

    def test_partial_failures_stop_direct_builds(self):
        for stage in STAGES:
            with self.subTest(stage=stage):
                kind = standalone_stage_owner(stage)
                # A runtime build consumes an already-built reference assembly.
                self.write("build/" + BUILDS["ref"][2], "reference fixture\n")
                script = BUILDS[kind][0]
                self.assert_failed_at(self.run_bash(f"bash scripts/{script}" +
                                      (" --emit" if kind != "klib" else ""), stage), stage)

    def test_projection_failures_stop_all_stdlib_builders_without_stamp(self):
        for script in ("build-stdlib.sh", *(build[0] for build in BUILDS.values())):
            with self.subTest(script=script):
                result = self.run_bash(f"bash scripts/{script}", "refs:dll2klib")
                self.assertNotEqual(result.returncode, 0, result.stdout + result.stderr)
                self.assertEqual(self.calls()[-1], "refs:dll2klib")
                self.assertFalse(list((self.root / "build").rglob("*.toolstamp")))

    def test_partial_frontend_failures_stop_without_emit(self):
        for kind, stage in (("ref", "shared:kotc"), ("rt", "rt:kotc")):
            with self.subTest(kind=kind):
                self.assert_failed_at(self.run_bash(f"bash scripts/{BUILDS[kind][0]}", stage), stage)

    def test_direct_driver_selects_net8_family_from_net9(self):
        self.write("caller/global.json", '{"sdk":{"version":"0.0.0","rollForward":"disable"}}')
        self.write("caller/App.kt", 'fun main() { println("hello") }\n')
        # Real MSBuild evaluates the compatibility predicate in the tool's root, not the caller's SDK pin.
        # Stop at the first compiler stage: no app reference pack or real stdlib build is needed for this test.
        result = self.run_bash("cd caller && DOTKT_TFM=net9.0 bash ../scripts/dotkt.sh App.kt",
                               "shared:kotc", fail_family="net8.0")
        self.assert_failed_at(result, "shared:kotc")
        trace = Path(str(self.trace) + ".family").read_text().splitlines()
        self.assertEqual(trace[-1], "net8.0:shared:kotc")

    def test_unified_build_stops_at_each_failed_stage(self):
        for stage in ("shared:kotc", *STAGES[1:3], *STAGES[5:]):
            with self.subTest(stage=stage):
                self.assert_failed_at(self.run_bash("bash scripts/build-stdlib.sh --emit", stage), stage)
        self.assert_failed_at(self.run_bash("bash scripts/build-stdlib.sh", "shared:kotc"), "shared:kotc")
        result = self.run_bash("bash scripts/build-stdlib.sh --emit")
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.trace.unlink()
        result = self.run_bash("source scripts/lib.sh; need_fe_klib; need_stdlib_rt")
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertEqual(self.calls(), ["klib:kotc"], "frontend preparation rebuilt the unified pair")
        self.assertTrue((self.root / ("build/" + BUILDS["ref"][2] + ".links")).is_file())

    def test_failed_builders_do_not_stamp_in_tested_shell_contexts(self):
        for stage in STAGES:
            with self.subTest(stage=stage):
                kind = standalone_stage_owner(stage)
                # Existing stale artifacts must not turn a failed rebuild into a cache hit.
                self.write("build/" + BUILDS[kind][2], "stale artifact\n")
                self.write("build/" + BUILDS["ref"][2], "reference fixture\n")
                command = "source scripts/lib.sh; if " + BUILDS[kind][1] + "; then exit 0; else exit $?; fi"
                self.assert_failed_at(self.run_bash(command, stage), stage)

    def test_pack_never_packages_partial_builds(self):
        for stage in FAMILY_PACK_STAGES:
            with self.subTest(stage=stage):
                # Each attempt starts without successful stamps from an earlier pack.
                for stamp in (self.root / "build").rglob("*.toolstamp"):
                    stamp.unlink()
                result = self.run_bash("bash scripts/pack-nuget.sh", stage)
                self.assertNotEqual(result.returncode, 0, result.stdout + result.stderr)
                calls = self.calls()
                self.assertEqual(calls[-1], stage, calls)
                self.assertNotIn("pack", calls)
                artifact = self.root / "build" / BUILDS.get(stage.split(":")[0], BUILDS["ref"])[2]
                self.assertFalse(Path(str(artifact) + ".toolstamp").exists())

    def test_pack_stops_if_the_second_family_is_incomplete(self):
        result = self.run_bash("bash scripts/pack-nuget.sh", "rt:ilemit", "net8.0")
        self.assertNotEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertNotIn("pack", self.calls())
        build = self.root / "build"
        self.assertTrue((build / (BUILDS["rt"][2] + ".toolstamp")).is_file())
        self.assertFalse((build / "stdlib-families/net8.0" / (BUILDS["rt"][2] + ".toolstamp")).exists())

    def test_pack_rejects_inconsistent_hosting_dependencies(self):
        for path, message in (("service/DotKt.Backend.dll",
                               "missing or inconsistent DotKt.Backend.dll in compiler service output"),
                              ("watch/DotKt.Service.dll", "missing or inconsistent DotKt.Service.dll in cli output"),
                              ("debugger/DotKt.Edits.dll", "inconsistent shared hosting output in debugger: DotKt.Edits.dll")):
            with self.subTest(path=path):
                self.env["DOTKT_TEST_BAD_HOSTING_OUTPUT"] = path
                result = self.run_bash("bash scripts/pack-nuget.sh")
                self.assertNotEqual(result.returncode, 0)
                self.assertIn(message, result.stderr)
                self.assertNotIn("pack", self.calls())

    def test_successful_pack_stamps_and_reuses_artifacts(self):
        command = "bash scripts/pack-nuget.sh"
        result = self.run_bash(command)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        family_calls = Path(str(self.trace) + ".family").read_text().splitlines()
        self.assertEqual(family_calls, [f"{family}:{stage}" for family in ("net10.0", "net8.0")
                                      for stage in ("refs:dll2klib", *FAMILY_PACK_STAGES)])
        self.assertEqual(self.calls().count("pack"), 5)
        self.assertEqual(len(list((self.root / "build").rglob("*.toolstamp"))), 8)
        tools = self.root / "packaging/DotKt.Toolchain/tools"
        for assembly in ("DotKt.Service", "DotKt.Watch", "DotKt.Debugger", "DotKt.Edits",
                         "DotKt.Build", "DotKt.Backend", "DotKt.Ir", "bir2cir", "ilemit"):
            self.assertTrue((tools / "hosting" / f"{assembly}.dll").is_file())
        self.assertTrue((tools / "watch/agent/DotKt.UpdateAgent.dll").is_file())
        self.assertEqual(list(tools.rglob("DotKt.Service.dll")), [tools / "hosting/DotKt.Service.dll"])
        self.assertEqual([p.name for p in (tools / "watch").iterdir()], ["agent"])
        for family in ("net10.0", "net8.0"):
            toolchain = self.root / f"packaging/DotKt.Toolchain/tools/stdlib/{family}"
            for name in ("kotlin-stdlib-clr-frontend.klib", "DotKt.Private.Stdlib.dll", "DotKt.Private.Stdlib.dll.links"):
                self.assertTrue((toolchain / name).read_text().startswith(family + " "))
            runtime = self.root / f"packaging/DotKt.Stdlib/lib/{family}/DotKt.Stdlib.dll"
            self.assertTrue(runtime.read_text().startswith(family + " "))
        self.trace.unlink()
        result = self.run_bash(command)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertFalse([c for c in self.calls() if ":" in c], self.calls())
        self.assertEqual(self.calls().count("pack"), 5)

    def test_preparing_pack_inputs_leaves_the_packed_feed_untouched(self):
        result = self.run_bash("bash scripts/pack-nuget.sh")
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.write("build/nuget-feed/DotKt.Toolchain.nupkg", "existing package bytes\n")
        package = self.root / "build/nuget-feed/DotKt.Toolchain.nupkg"
        timestamp = package.stat().st_mtime_ns
        self.trace.unlink()

        result = self.run_bash("bash scripts/pack-nuget.sh --prepare-only")
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertEqual(package.read_text(), "existing package bytes\n")
        self.assertEqual(package.stat().st_mtime_ns, timestamp)
        self.assertFalse([c for c in self.calls() if c == "pack" or ":" in c], self.calls())

    def set_package_version(self, suffix):
        # Exercise both release modes regardless of which one the checkout is preparing.
        props = self.root / "packaging/DotKt.Versions.props"
        text = props.read_text()
        prefix = re.search(r"<DotKtVersionPrefix>([^<]+)", text)[1]
        current = re.search(r"<DotKtVersionSuffix>([^<]*)", text)[1]
        props.write_text(text.replace(f"<DotKtVersionSuffix>{current}</DotKtVersionSuffix>",
                                      f"<DotKtVersionSuffix>{suffix}</DotKtVersionSuffix>"))
        old = prefix + ("-" + current if current else "")
        new = prefix + ("-" + suffix if suffix else "")
        for name in ("global.json", "packaging/DotKt.Sdk/Sdk/Sdk.props", "packaging/DotKt.Sdk.Mpp/Sdk/Sdk.props"):
            path = self.root / name
            path.write_text(path.read_text().replace(old, new))
        return new

    def test_preview_skips_only_documentation_versions(self):
        version = self.set_package_version("preview")
        self.write("README.md", "DotKt.Sdk/0.0.1\n")
        self.write("docs/user/getting-started.md", "dotnet new install DotKt.Templates@0.0.1\n")
        result = self.run_bash("bash scripts/pack-nuget.sh")
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        template = self.root / "packaging/DotKt.Templates/content/dotkt-cli/DotKtApp.csproj"
        original = template.read_text()
        template.write_text(original.replace("DOTKT_SDK_VERSION", version))
        result = self.run_bash("bash scripts/pack-nuget.sh")
        self.assertIn("lost its 'DotKt.Sdk/DOTKT_SDK_VERSION' placeholder", result.stderr)
        template.write_text(original)
        pins = self.root / "global.json"
        pins.write_text(pins.read_text().replace(version, "0.0.1"))
        result = self.run_bash("bash scripts/pack-nuget.sh")
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("global.json DotKt.Sdk version", result.stderr)

    def test_documentation_examples_track_stable_release_version(self):
        version = self.set_package_version("")
        self.write("README.md", f"DotKt.Sdk/{version}\n")
        self.write("gradlew", '#!/bin/sh\nprintf "gradle\\n" >> "$TRACE"\n', executable=True)
        guide = self.root / "docs/user/getting-started.md"
        command = f"dotnet new install DotKt.Templates@{version}"
        original = f"DotKt.Sdk/{version}\n{command}\n"
        stale_command = command + "-stale"
        missing = "no 'dotnet new install DotKt.Templates@"
        for name, content, message in (
            ("sdk", original.replace(f"DotKt.Sdk/{version}", "DotKt.Sdk/0.0.1"), "SDK-version fragment"),
            ("stale", original.replace(command, stale_command), missing),
            ("mixed", original + "\n" + stale_command + "\n", "stale Templates install version"),
            ("missing", original.replace(command, ""), missing),
        ):
            with self.subTest(example=name):
                guide.write_text(content)
                result = self.run_bash("bash scripts/pack-nuget.sh")
                self.assertNotEqual(result.returncode, 0, result.stdout + result.stderr)
                self.assertIn(message, result.stderr)
                self.assertEqual(self.calls(), [], "version drift must fail before compiler builds")
        guide.write_text(original)
        self.write("CHANGELOG.md", stale_command + "\n")
        result = self.run_bash("bash scripts/pack-nuget.sh")
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertEqual(self.calls().count("pack"), 5)

    def prepare_make(self):
        self.copy("Makefile")
        self.write("toolchain/kotc/build.gradle.kts", "// fixture build\n")
        self.write("settings.gradle.kts", "// fixture settings\n")
        for tool in ("ilemit", "bir2cir", "dll2klib", "msbuild", "backend"):
            self.write(f"toolchain/{tool}/Fixture.cs", "// unchanged compiler source\n")
        for name in ("SdkAssemblyOptions", "AssemblyVersions"):
            self.write(f"toolchain/ilemit/{name}.cs", "// unchanged linked source\n")

    def test_make_refreshes_commit_metadata_before_baking_stdlib(self):
        self.prepare_make()
        for jobs in (1, 4):
            with self.subTest(jobs=jobs):
                # Preserve already-built tools, then simulate a Kotlin-only commit. Compiler-source mtimes
                # stay unchanged; only the next MSBuild invocation knows its SourceLink metadata is stale.
                self.env["DOTKT_TEST_SOURCE_REVISION"] = f"previous-{jobs}"
                result = self.run_bash("bash scripts/pack-nuget.sh")
                self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
                self.trace.unlink()
                self.write("libraries/stdlib/src/Empty.kt", f"// Kotlin-only edit {jobs}\n")
                self.env["DOTKT_TEST_SOURCE_REVISION"] = f"current-{jobs}"
                command = f"make -j{jobs} pack"
                result = self.run_bash(command)
                self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
                for stage in FAMILY_PACK_STAGES:
                    self.assertEqual(self.calls().count(stage), 2, (stage, self.calls()))
                self.assertEqual(self.calls().count("pack"), 5)
                for tool in ("ilemit", "bir2cir", "dll2klib", "msbuild"):
                    self.assertEqual((self.root / f"build/{tool}-bin/SourceLink.pdb").read_text(),
                                     f"current-{jobs}")

                stamps = {p: p.stat().st_mtime_ns for p in (self.root / "build").rglob("*.toolstamp")}
                self.trace.unlink()
                result = self.run_bash(command)
                self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
                self.assertFalse([c for c in self.calls() if ":" in c], self.calls())
                self.assertEqual({p: p.stat().st_mtime_ns for p in stamps}, stamps)

    def test_standalone_make_checks_content_without_normal_prerequisite_changes(self):
        self.prepare_make()
        cases = ((1, "stdlib", ("klib", "ref", "rt"), "tools"),
                 (4, "stdlib", ("klib", "ref", "rt"), "tools"),
                 (1, "stdlib-ref", ("ref",), "tools"),
                 (1, "stdlib-klib", ("ref", "klib"), "tools"),
                 (4, "build/" + BUILDS["rt"][2], ("ref", "rt"), "tools"),
                 (4, "build/" + BUILDS["rt"][2], ("rt",), "reference"))
        for index, (jobs, goal, kinds, changed) in enumerate(cases):
            with self.subTest(jobs=jobs, goal=goal, changed=changed):
                self.env["DOTKT_TEST_SOURCE_REVISION"] = f"previous-{index}"
                # Start with coherent artifacts and settle all timestamp prerequisites, including the launcher.
                result = self.run_bash("bash scripts/pack-nuget.sh && make stdlib")
                self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
                self.trace.unlink()
                # Neither tool metadata nor reference bytes must rely on a source/output mtime signal.
                if changed == "tools":
                    self.env["DOTKT_TEST_SOURCE_REVISION"] = f"current-{index}"
                else:
                    reference = self.root / "build" / BUILDS["ref"][2]
                    previous = reference.stat()
                    reference.write_text("changed reference content\n")
                    os.utime(reference, ns=(previous.st_atime_ns, previous.st_mtime_ns))
                command = f"make -j{jobs} {goal}"
                result = self.run_bash(command)
                self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
                for stage in STAGES:
                    expected = int(standalone_stage_owner(stage) in kinds)
                    self.assertEqual(self.calls().count(stage), expected, (stage, self.calls()))
                self.assertNotIn("pack", self.calls())
                for kind in kinds:
                    result = self.run_bash('source scripts/lib.sh; _stamp_fresh '
                                           f'"$ROOT/build/{BUILDS[kind][2]}" "$(_toolstamp_{kind})"')
                    self.assertEqual(result.returncode, 0, result.stdout + result.stderr)

                paths = [self.root / "build" / b[2] for b in BUILDS.values()]
                paths.extend((self.root / "build").rglob("*.toolstamp"))
                times = {p: p.stat().st_mtime_ns for p in paths}
                self.trace.unlink()
                result = self.run_bash(command)
                self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
                self.assertFalse([c for c in self.calls() if ":" in c], self.calls())
                self.assertEqual({p: p.stat().st_mtime_ns for p in times}, times)

    def test_framework_and_projector_changes_invalidate_the_dependent_artifacts(self):
        command = "bash scripts/pack-nuget.sh"
        for changed, families in (("refs/Framework.dll", 1), ("refs8/Framework.dll", 1), ("build/dll2klib-bin/dll2klib.dll", 2)):
            with self.subTest(changed=changed):
                result = self.run_bash(command)
                self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
                self.trace.unlink()
                self.write(changed, "changed input\n")
                result = self.run_bash(command)
                self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
                self.assertEqual([c for c in self.calls() if ":" in c],
                                 ["refs:dll2klib", *FAMILY_PACK_STAGES] * families)
                self.trace.unlink()

    def test_each_tool_local_ir_dll_is_an_independent_stdlib_input(self):
        # Query stdlib freshness directly: packing correctly rejects differing copies of DotKt.Ir.
        command = 'export DOTKT_BUILD_CONFIGURATION=Release; source scripts/lib.sh; need_fe_klib && need_stdlib_rt'
        result = self.run_bash("bash scripts/pack-nuget.sh")
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        for tool in ("bir2cir", "ilemit", "dll2klib"):
            with self.subTest(tool=tool):
                self.trace.unlink(missing_ok=True)
                path = self.root / f"build/{tool}-bin/DotKt.Ir.dll"
                previous = path.stat()
                path.write_text(f"changed {tool} shared IR content\n")
                os.utime(path, ns=(previous.st_atime_ns, previous.st_mtime_ns))

                expected = (["refs:dll2klib", *STAGES] if tool == "dll2klib" else list(STAGES) if tool == "bir2cir"
                            else [stage for stage in STAGES if not stage.startswith("klib:")])
                result = self.run_bash(command)
                self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
                self.assertEqual([c for c in self.calls() if ":" in c], expected)
                stamps = {p: p.stat().st_mtime_ns for p in (self.root / "build").rglob("*.toolstamp")}

                self.trace.unlink()
                result = self.run_bash(command)
                self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
                self.assertEqual([c for c in self.calls() if ":" in c], [])
                self.assertEqual({p: p.stat().st_mtime_ns for p in stamps}, stamps)

    def test_parallel_frontend_and_reference_builds_do_not_delete_active_projection(self):
        started = self.root / "projection-started"
        release = self.root / "projection-release"
        first = subprocess.Popen(["bash", "scripts/build-stdlib-klib.sh"], cwd=self.root,
                                 env=dict(self.env, PROJECTION_STARTED=str(started), PROJECTION_RELEASE=str(release)),
                                 stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True)
        try:
            deadline = time.monotonic() + 10
            while not started.exists() and first.poll() is None and time.monotonic() < deadline:
                time.sleep(0.01)
            self.assertTrue(started.exists(), "first projector did not reach the synchronization point")
            second = self.run_bash("bash scripts/build-stdlib-ref.sh --emit")
            self.assertEqual(second.returncode, 0, second.stdout + second.stderr)
        finally:
            release.touch()
            stdout, stderr = first.communicate(timeout=25)
        self.assertEqual(first.returncode, 0, stdout + stderr)

    def test_failed_new_catalog_cannot_poison_restored_successful_catalog(self):
        command = 'source scripts/lib.sh; stdlib_reference_args; printf "%s\\n" "${STDLIB_REFERENCE_ARGS[1]}"'
        first = self.run_bash(command)
        self.assertEqual(first.returncode, 0, first.stdout + first.stderr)
        self.assertEqual(Path(first.stdout.strip()).read_text(), "complete projection\n")
        self.write("refs/Framework.dll", "changed reference\n")
        failed = self.run_bash(command, "refs:dll2klib")
        self.assertNotEqual(failed.returncode, 0)
        self.write("refs/Framework.dll", "fixture reference\n")
        restored = self.run_bash(command)
        self.assertEqual(restored.returncode, 0, restored.stdout + restored.stderr)
        self.assertEqual(Path(restored.stdout.strip()).read_text(), "complete projection\n")


if __name__ == "__main__":
    unittest.main()
