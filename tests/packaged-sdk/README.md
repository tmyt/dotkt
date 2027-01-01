# Packaged SDK tests

Run `make verify-packaged-sdk` to test the shipping NuGet packages through real
restore, build, and execution. [`run.sh`](run.sh) packs the checkout into
`build/nuget-feed` locally; CI uses the feed built and checked for the same
checkout. Unlike the [in-repo MSBuild tests](../msbuild/README.md), the projects
under test resolve the SDK and toolchain from the feed.

The local command runs all groups in sequence. CI runs the same groups on
separate runners; retry the failed job rather than the entire workflow.
List groups with `bash tests/packaged-sdk/run.sh --list-shards`. To replay
one group with the same commit's `ci-nuget-feed` in `build/nuget-feed`:

```sh
DOTKT_VERIFY_PREBUILT_FEED=1 DOTKT_PACKAGED_SDK_SHARD=interop make verify-packaged-sdk-shard
```

Use separate checkouts for concurrent runs: each invocation replaces its
scratch workspace, including the writable feed for test libraries.

## Coverage

The runner is the scenario inventory. Cases cover package and assembly identity,
CLI and MPP templates, C# and Kotlin consumers, and references across .NET
target families. The [stdlib family test](stdlib-families/run.sh) runs the same .NET 8 producer
DLL against both stdlib families and verifies it with each runtime's references.
The multi-target and Exe cases compare the evaluated frontend
classpath with actual compiler inputs. The Exe case also exercises the in-memory
backend against the packaged tools, which must share the same `DotKt.Ir.dll`.
The coroutine case uses a real suspension across a packaged assembly boundary
and IL-verifies producer and consumer.

The [linked NativeAOT case](linked-aot/run.sh) runs a C# host with both untrimmed
and ILLink-processed inputs to ILC. It replays a frozen Kotlin caller against a
replacement producer that no longer uses its companion, checking that the
old caller can still discover the retained singleton. The replacement project
supplies the stdlib linker hook transitively. This case requires the NativeAOT
toolchain on Linux x64.

Separate scenarios cover [native Windows resources](application-manifest/run.sh),
[managed resources](embedded-resource/run.sh), [assembly versions](managed-versions/run.sh),
[JIT metadata](jit-debugging/run.sh), [Portable PDBs](portable-pdb/run.sh), and
[reference assemblies](reference-assembly/run.sh). They inspect emitted artifacts
and use same-target C# controls where applicable. Windows resource tests inspect
the native apphost and managed output on the build host; they do not run a
Windows UI. PDB checks verify binary identities and source mappings, not an
interactive debugger. The [debugger edits case](debugger-edits/run.sh) checks
the separate edit admission, generation chain and Portable PDB deltas. Pass a
fourth argument, the absolute path to supported NetCoreDbg, to also exercise
active edits, safe breakpoint relocation, refusal of ambiguous breakpoint
moves, stepping and locals in a live
debugger. The default gate does not download a debugger.

The reference-assembly case uses the .NET SDK's ApiCompat to check the fixture's
public and protected CLR surface from reference to implementation, then from
implementation to replacement. This supplements the Kotlin metadata and
unchanged-client runtime checks; it does not validate exact CLR dispatch, native
layout, or the Kotlin publication format. This is not a general API evolution
check: for example, ApiCompat can reject a new concrete static interface method
even though it imposes no obligation on old implementers.

The [bundled JRE case](bundled-jre.py) checks template switches, launcher
selection, Unix permissions, and isolation with a probe launcher. The
[JRE repository](https://github.com/tmyt/dotkt.build.jre) tests the real Temurin
packages. Third-party full-source builds and public-feed release smoke are not
part of this local gate.

The version and manifest tests share the same inspector. Version permutations
check encoded attributes and VERSIONINFO bytes with the SDK tasks and a Roslyn
control. Real builds cover identity and reference changes, apphost updates,
publishing, and the CLR JIT flags with and without symbols.

## Shared MSBuild scenarios

Both entry points run the same scripts in isolated workspaces. The development
import covers state transitions; the packaged SDK checks the installed targets
with real consumers.

| Scenario | Development import | Packaged SDK |
| --- | --- | --- |
| [Incremental emission](../msbuild/incremental-emission.sh) | Rebuild existing Kotlin and C# consumers across a revision change. Check unchanged producer images, downstream no-op, hook failure and retry, missing artifacts, runtime-only references, BIR recovery, source removal and clean. | Run the producer and both consumers, select Java through `JAVA_HOME` and `DotKtJavaHome`, and check the compilation hook, hosted backend, reference DLL and PDB. |
| [Carrier compression](../msbuild/carrier-compression.sh) | Inspect both codecs on implementation and reference assemblies, switch configurations, replay shifted type tokens and consume both images. | Inspect compressed Release carriers and run a Debug consumer against that DLL. |

[Target-universe](../target-universe/run.sh) checks codec changes, BIR versus
CIR invalidation and identical DLL output. The incremental test exercises
custom export paths, repairs missing exports and protects unrelated files.
In the individual build logs, `DotKt: lowering BIR and emitting CIL` identifies
a hosted backend invocation, not a skipped target or a standalone replay.

## Isolation and diagnostics

Scenarios use a fresh `build/verify-packaged-sdk` workspace and isolated NuGet
cache. The five shipping packages come only from `build/nuget-feed`; test
libraries are packed into the workspace's `fixture-feed`. The Windows manifest
case also maps `Microsoft.NETCore.App.Host.*` to nuget.org, and the linked NativeAOT
case maps its Microsoft runtime, linker, and compiler packs there. Templates
use a separate template hive per case. Logs and outputs remain in the scratch
workspace until the next run replaces it.

Building the toolchain and restoring the cached metadata checker in
`build/verify-packaged-sdk-tool` are outside that isolation boundary and may
use the normal Gradle and NuGet caches. The SDK group calls
[`test_stdlib_build.py`](test_stdlib_build.py) to exercise stage failure,
fingerprints, and package reuse with controlled compiler processes. Run it
alone with `python3 tests/packaged-sdk/test_stdlib_build.py`. Local runs also
check pack reuse and invalidation with [`verify-pack-idempotency.sh`](verify-pack-idempotency.sh).
