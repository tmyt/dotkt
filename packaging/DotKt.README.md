# DotKt — Kotlin → .NET (CLR)

DotKt compiles **Kotlin to a normal .NET assembly**. It reuses the official Kotlin frontend
(`kotlin-compiler-embeddable` — Configuration / FIR / Fir2Ir, so resolution and type checking are
the real thing) and replaces only the backend, lowering Kotlin IR → CIL that runs on `dotnet`.

## The packages

| Package | Role |
|---|---|
| `DotKt.Sdk` | The MSBuild SDK: build Kotlin (`.kt`) projects to .NET assemblies. Pulls in the toolchain (build-only) and the runtime stdlib. |
| `DotKt.Sdk.Mpp` | The SDK for multiplatform projects (common/actual `expect`/`actual` in one CLR compilation). |
| `DotKt.Toolchain` | The compiler tools (`kotc`, `bir2cir`, `ilemit`, `dll2klib`), the hosted SDK backend, the frontend stdlib klib and the compile-time stdlib reference assembly. Build-only. |
| `DotKt.Stdlib` | The Kotlin standard library **runtime** assembly (`DotKt.Stdlib.dll`) apps link and ship against. |
| `DotKt.Templates` | `dotnet new` project templates (`dotkt-cli`, `dotkt-mpp`). |

## Getting started

Use the .NET 10 SDK for `net8.0`, `net9.0`, or `net10.0`, and the .NET 11 SDK for `net11.0`.
Install the targeting pack for the project and the matching runtime to run it. The compiler tools still
require Java 21 or newer and the .NET 10 runtime (10.0.12 or later in the 10.0 line).
The `net8.0` and `net9.0` targets share the .NET 8 Kotlin standard-library family; the remaining targets
share the .NET 10 family. Application .NET references always come from the project's own target.
Add `--use-bundled-jre` to either project template to restore a private Temurin 21
JRE through NuGet. By default the compiler uses your installed Java.
Configure the workspace's NuGet sources as shown
in the [Getting started guide](https://github.com/tmyt/dotkt/blob/main/docs/user/getting-started.md#2-install).
Then replace `<version>` with this package's version; an unpinned install skips pre-releases.

```
dotnet new install DotKt.Templates@<version> --nuget-source https://dotkt.utatane.dev/nuget/index.json
dotnet new dotkt-cli -o hello
cd hello
dotnet run
```

## Provenance & licensing

- Licensed under **Apache-2.0**. See the repository `LICENSE`.
- Source & issues: <https://github.com/tmyt/dotkt>
- `DotKt.Toolchain` redistributes third-party components (the Kotlin compiler/runtime,
  kotlinx-coroutines, JetBrains annotations, `System.Reflection.MetadataLoadContext`).
  Their licenses are listed in `THIRD-PARTY-NOTICES.md`, shipped in the `DotKt.Toolchain` package.

Full documentation, the supported-feature matrix, and the "Kotlin on the CLR — what's different"
guide live in the repository: <https://github.com/tmyt/dotkt>.

## MSBuild integration contract

Run `DotKtResolveFrontendClasspath` to get `@(DotKtResolvedFrontendClasspath)`. Its absolute KLIB paths
identify the ordered classpath used by the compiler, even if the compiler response uses an equivalent
relative spelling. Each inner build returns one `Kind=Stdlib` row first, followed by `Kind=Reference` rows in
resolution order. Reference rows carry the absolute `SourceAssembly` DLL path; the stdlib row does not.
Every row carries its `TargetFramework` and `RuntimeIdentifier` (empty if unset). To inspect the returned
items after restoring a project, use `dotnet msbuild App.ktproj -getTargetResult:DotKtResolveFrontendClasspath`.

An outer build dispatches to every inner target and returns their combined items. Group them by
`TargetFramework` and `RuntimeIdentifier`, keeping the order within each group. The same KLIB path can
appear in multiple groups; don't deduplicate across groups. `$(DotKtKotlinVersion)` still identifies the
embedded Kotlin toolchain.

To migrate from `DotKtResolveKlibReferences`, use the new target and consume its returned classpath as-is.
The old `@(DotKtResolvedKlibReference)` item and `$(DotKtStdlib)` property have been removed. If you only
need projected reference KLIBs, filter the returned items by `Kind=Reference`.

Names beginning with `_DotKt` and the layout below `$(DotKtToolchainDir)` remain private implementation details.

The SDK lowers and emits in one MSBuild task without writing CIR. To inspect
the same graph that it emitted, build with `-p:DotKtCirFormat=json` or
`-p:DotKtCirFormat=msgpack`. Exports default to `cir` under the current
configuration and target's intermediate directory. If you set
`DotKtIntermediateCirPath`, keep it distinct for each project, configuration
and target. The SDK cleans up only its own exports and refuses to overwrite
an unrelated file. Changing export settings does not recompile unchanged
Kotlin. The standalone `bir2cir` and `ilemit` CLIs still support file-based
workflows.
