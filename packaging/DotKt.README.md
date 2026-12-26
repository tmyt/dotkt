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

Use the .NET 10 SDK for `net10.0` or the .NET 11 SDK for `net11.0`. Both builds require Java 21
or newer and the .NET 10 runtime (10.0.12 or later in the 10.0 line) for the compiler tools.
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

Editor and analysis integrations can depend on the public `DotKtResolveKlibReferences` target. Once it completes:

- `@(DotKtResolvedKlibReference)` contains every generated reference KLIB. Its item identity is the absolute KLIB path;
  `SourceAssembly` is the MSBuild-selected source DLL, and `TargetFramework` / `RuntimeIdentifier` identify the
  inner build that resolved it. `RuntimeIdentifier` is empty for framework-dependent builds.
- On a project declaring `TargetFrameworks`, invoking the target without an explicit `TargetFramework` dispatches
  to every inner build and returns their combined, TFM-specific items.
- `$(DotKtStdlib)` is the evaluation-time path to DotKt's embedded frontend standard-library KLIB; the target does
  not produce or mutate it.
- `$(DotKtKotlinVersion)` identifies the embedded Kotlin toolchain.

The item contains only the KLIB set projected from references selected by MSBuild for each TFM. It deliberately does
not duplicate `$(DotKtStdlib)` inside the item or synthesize a second "complete frontend input set" contract. A
consumer that needs kotc's complete frontend classpath composes `$(DotKtStdlib)` with the returned item set.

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
