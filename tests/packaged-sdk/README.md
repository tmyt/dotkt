# Packaged SDK tests

Run `make verify-packaged-sdk` to test the shipping NuGet packages through real
restore, build, and execution. [`run.sh`](run.sh) packs the checkout into
`build/nuget-feed` locally; CI uses the feed built and checked for the same
checkout. Unlike the [in-repo MSBuild tests](../msbuild/README.md), the projects
under test resolve the SDK and toolchain from the feed.

## Coverage

The runner is the scenario inventory. Cases cover package and assembly identity,
CLI and MPP templates, C# and Kotlin consumers, and references across .NET
target families. The multi-target and Exe cases compare the evaluated frontend
classpath with actual compiler inputs. The Exe case also exercises the in-memory
backend against the packaged tools, which must share the same `DotKt.Ir.dll`.
The coroutine case uses a real suspension across a packaged assembly boundary
and IL-verifies producer and consumer.

Separate scenarios cover [native Windows resources](application-manifest/run.sh),
[managed resources](embedded-resource/run.sh), [assembly versions](managed-versions/run.sh),
[JIT metadata](jit-debugging/run.sh), [Portable PDBs](portable-pdb/run.sh), and
[reference assemblies](reference-assembly/run.sh). They inspect emitted artifacts
and use same-target C# controls where applicable. Windows resource tests inspect
the native apphost and managed output on the build host; they do not run a
Windows UI. PDB checks verify binary identities and source mappings, not an
interactive debugger.

The [bundled JRE case](bundled-jre.py) checks template switches, launcher
selection, Unix permissions, and isolation with a probe launcher. The
[JRE repository](https://github.com/tmyt/dotkt.build.jre) tests the real Temurin
packages. Third-party full-source builds and public-feed release smoke are not
part of this local gate.

## Isolation and diagnostics

Scenarios use a fresh `build/verify-packaged-sdk` workspace and isolated NuGet
cache. DotKt packages come only from the local feed; the Windows manifest case
also maps `Microsoft.NETCore.App.Host.*` to nuget.org. Templates use a separate
template hive per case. Logs and outputs remain in the scratch workspace until
the next run replaces it.

Building the toolchain and restoring the cached metadata checker in
`build/verify-packaged-sdk-tool` are outside that isolation boundary and may
use the normal Gradle and NuGet caches. The runner first calls
[`test_stdlib_build.py`](test_stdlib_build.py) to exercise stage failure,
fingerprints, and package reuse with controlled compiler processes. Run it
alone with `python3 tests/packaged-sdk/test_stdlib_build.py`. Local runs also
check pack reuse and invalidation with [`verify-pack-idempotency.sh`](verify-pack-idempotency.sh).
