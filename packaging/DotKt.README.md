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
Install Java 21 or newer, the project's targeting pack and the matching runtime to run the app.
The emitter runs inside MSBuild. With the .NET 10 SDK, use runtime 10.0.12 or a later 10.0 patch.
The .NET 11 SDK can build a `net11.0` app using only the .NET 11 runtime.
See [target frameworks](https://github.com/tmyt/dotkt/blob/main/docs/user/targeting.md) for
multi-target builds and [library distribution](https://github.com/tmyt/dotkt/blob/main/docs/user/libraries.md)
for a cross-target NuGet example.
Add `--use-bundled-jre` to either project template to restore a private Temurin 21
JRE through NuGet. By default the compiler uses your installed Java.
Install the templates from NuGet.org. If your workspace customizes package sources
or mappings, see the [Getting started guide](https://github.com/tmyt/dotkt/blob/main/docs/user/getting-started.md#2-install).
Replace `<version>` with this package's version; an unpinned install skips pre-releases.

```
dotnet new install DotKt.Templates@<version>
dotnet new dotkt-cli -o hello
cd hello
dotnet run
```

## Binary compatibility

DotKt 0.10.0 stable establishes the first binary compatibility baseline.
Rebuild Kotlin libraries and their consumers when moving from 0.9.x or a
0.10.0 preview. A library built with a stable SDK can use a newer compatible
`DotKt.Stdlib` without recompilation. See the
[ABI support window](https://github.com/tmyt/dotkt/blob/main/docs/user/libraries.md#binary-compatibility)
for how newer SDKs import existing DLLs.

## Provenance & licensing

- Licensed under **Apache-2.0**. See the repository `LICENSE`.
- Source & issues: <https://github.com/tmyt/dotkt>
- `DotKt.Toolchain` redistributes third-party components (the Kotlin compiler/runtime,
  kotlinx-coroutines, JetBrains annotations, `System.Reflection.MetadataLoadContext`).
  Their licenses are listed in `THIRD-PARTY-NOTICES.md`, shipped in the `DotKt.Toolchain` package.

Full documentation, the supported-feature matrix, and the "Kotlin on the CLR — what's different"
guide live in the repository: <https://github.com/tmyt/dotkt>.

## MSBuild integration contract

Starting with DotKt 0.9.44, use `DotKtResolveFrontendClasspath` instead of
`DotKtResolveKlibReferences` and `$(DotKtStdlib)`. The returned
`@(DotKtResolvedFrontendClasspath)` already includes the stdlib for each target.
See the [editor migration guide](https://github.com/tmyt/dotkt/blob/main/docs/user/editor-integration.md)
for item metadata, grouping by target and runtime identifier, and a query example.
Ordinary builds do not need to query the classpath.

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
