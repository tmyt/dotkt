# Packaged SDK tests

`make verify-packaged-sdk` runs `run.sh`: it packs the current SDK into a local NuGet feed, checks
the packaged tool versions, and builds and runs Exe, Library, C# consumer, multi-target reference,
cross-module asynchronous coroutine, multiplatform, CLI-template, and MPP-template scenarios. The coroutine
scenario builds a packaged Kotlin producer and a separately compiled Kotlin consumer, proves that
`Task.Delay().await()` returns before resuming across the assembly boundary, and IL-verifies both outputs.
These are shell scenarios because package restore, template installation, isolated NuGet state, and separate
compilation are the behavior under test.

The Exe fixture also runs an in-memory backend host against the restored toolchain: `ilemit` accepts
the exact CIR objects returned by `Bir2Cir.Lower`. The package inventory check requires identical
`DotKt.Ir.dll` copies beside all three managed CLIs.

The Exe and multi-target fixtures compare `DotKtResolveFrontendClasspath` output with the real compiler
response files. The outer build must retain one frontend stdlib row for each inner target even when both
targets share the same KLIB path.

The family fixture builds one project for .NET 8, 9, 10, and 11, comparing each
actual compiler response file, runtime/compile reference choice, and framework
pack. It runs and IL-verifies each output against its own runtime, checks the
.NET 9 native/stdlib declaration boundary, and exercises an empty reference
set, a nonempty RID, and older-path incremental invalidation. The two shipped
stdlib assemblies from each family also pass strict IL verification.

The bundled JRE scenario checks both template switches and builds with a small launcher that
records the SDK's Java selection and delegates to the installed JDK. It checks Windows launcher
selection through MSBuild and verifies Unix permission repair and package isolation on Linux.
The [JRE repository](https://github.com/tmyt/dotkt.build.jre) tests the real Temurin packages.

The application-manifest scenario cross-builds `win-x64` Kotlin and same-target C# applications and reads
`RT_MANIFEST/1/0` from the final native `.exe` as well as the managed DLL (ID 2 for Library). It compares the full manifest XML and exact DotKt payload bytes, including a BOM,
checks build/publish, content changes, selection changes, clearing, true no-op builds and missing/unusable
files, and verifies that manifest edits do not recompile Kotlin. It also compares native resource IDs and
payloads byte-for-byte against a same-identity C# control for default/disabled manifests, Exe/WinExe/Library,
and file/product version changes, including the final build/publish apphost and no-apphost output.
This scenario maps only DotKt packages to
the local feed; the SDK-selected `Microsoft.NETCore.App.Host.*` pack may come from nuget.org in its isolated
cache. Explicit `.res` inputs are checked against the selected SDK's Roslyn; COFF is not a supported
input. The test inspects Windows PE files on the build host; it does not execute Windows UI or validate OS policy.

The manifest and managed-version scenarios use the same inspector in the packaged gate. The
manifest scenario reuses the matching default C# control when re-enabling the manifest or
clearing resources or icons. It checks the actual Kotlin outputs at each transition.

The managed-version scenario runs the SDK's emit-option and native-resource tasks directly for
version prefix/suffix, revision composition, attribute spellings, opt-outs and duplicate rejection.
It checks the encoded version attributes and compares VERSIONINFO bytes with the same SDK's
Roslyn writer without compiling either application for each permutation.
Real Kotlin and C# outputs check defaults, explicit changes, quoting, empty attributes, disabling and
restoring generation, and library publication. Kotlin builds also check wildcard expansion,
incremental invalidation and no-op behavior. Separately compiled Kotlin and C# consumers check
nonzero AssemblyRef versions and execution.

The JIT-debugging scenario checks configuration, optimization and independent symbol choices in the
SDK's resolved options. Debug/Release defaults and overrides also run against real assembly
`DebuggableAttribute` metadata and same-target C# controls.
It verifies target-BCL identity, rejects unintended Edit and Continue/symbol-store flags, runs the Kotlin
outputs, and checks no-op builds plus emission-only invalidation when optimization changes.

The Portable PDB scenario checks Kotlin documents and ordered sequence points, the DLL's matching
CodeView identity, and symbol selection, incremental emission, publish and clean. This is a binary
and runtime test, not an interactive debugger test. The reference-assembly scenario checks the
opt-in declaration-only DLL, signature and Kotlin metadata preservation, and separate C# and Kotlin
project-reference consumers.

The incremental-emission and carrier-compression scenarios share fixtures with the development
import. Their assertions are split by the boundary they exercise:

| Previously replayed in both entries | Where verified now |
| --- | --- |
| Java launcher selection, hosted DLL/reference/PDB output, executable and separate Kotlin/C# consumers | Both entries. The packaged smoke runs each project once, probing inherited `JAVA_HOME` on the producer and explicit `DotKtJavaHome` on the Kotlin consumer. |
| Revision-only emission and consumer compatibility; an unrelated C# option; true downstream no-op | Development incremental matrix. It builds both consumers before and after revision emission, compares the unchanged implementation/reference images after the C# option, then makes one no-op C# graph build and runs the existing outputs. |
| Failed hook/retry, lost DLL/PDB/reference, runtime-only inputs, partial and total BIR loss, relocated BIR inventory, last-source removal and clean | Development incremental matrix, with real builds across each state transition. |
| JSON/MessagePack switches, disabling CIR export without a Kotlin recompile, and ownership of unrelated files | Target-universe, also checking BIR versus CIR invalidation and byte-identical DLLs. The development incremental matrix keeps external-directory export, deleted-export repair, and external output ownership on disable, source removal and clean. |
| Actual Debug/Release metadata and body codecs on implementation/reference DLLs, configuration switch, shifted TypeDef replay, and consumption from both DLL kinds | Development carrier matrix. The packaged smoke checks actual compressed Release carriers and runs the Debug consumer built against that packaged-SDK implementation. The independent packaged reference-assembly scenario still checks project-reference selection. |

Both fixtures retain a separate normal-verbosity log per build. The
`DotKt: lowering BIR and emitting CIL` lines distinguish actual hosted backend runs from
MSBuild invocations. The standalone shifted-TypeDef replay is separate.

The state the scenarios create stays inside the repository, all of it gitignored: the scratch workspace
`build/verify-packaged-sdk` and the local feed `build/nuget-feed`, both wiped at the start of every run, plus
the cached refcheck tool in `build/verify-packaged-sdk-tool`, which is kept between runs on purpose. Within
that boundary the DotKt SDK-resolution path restores through a per-run `nuget.config` with a `<clear/>`ed source
list, the local feed only (except the separately mapped apphost pack described above), and a scratch `globalPackagesFolder`, and each template case installs into a
template hive of its own (`dotnet new --debug:custom-hive`) rather than the machine-wide store.
The scratch workspace is retained for diagnosis and replaced on the next run.

Building the toolchain the scenarios then exercise is deliberately outside that boundary: `scripts/pack-nuget.sh`
drives Gradle (Maven Central and `~/.gradle`) and the toolchain's own NuGet restore, and the refcheck tool
restores from the user's configured NuGet sources — both into `~/.nuget/packages`, whose extraction is
lock-protected and safe for concurrent worktrees. `~/.gradle` is the one shared resource with a history of
cross-worktree contention; `gradle.properties` carries the mitigation and names the next lever if it recurs.
Before packing, `test_stdlib_build.py` exercises the real stdlib/pack scripts in temporary repositories with
controlled compiler processes. A failed stage must stop subsequent stages, stamping and packaging even if it
leaves partial outputs; successful builds must retain fingerprint-based reuse. It can also be run standalone
with `python3 tests/packaged-sdk/test_stdlib_build.py` without building the toolchain.
Two more reaches outside the repository, neither of them shared mutable state: `run-ilverify.sh` locates
ILVerify under `$HOME/.dotnet` (a read; the ILVerify check itself is part of the coroutine scenario's verdict),
and `verify-pack-idempotency.sh` checks standalone and Make pack reuse and content invalidation
using a `mktemp -d` scratch it removes on exit.

Full-source build and smoke CI for third-party projects are outside this repository's scope. This gate
intentionally keeps only the compiler-facing packaged-SDK/cross-module slice and does not copy external source trees.
