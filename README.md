# DotKt — Kotlin for .NET

DotKt is an independent project built for fun. It is not affiliated with JetBrains, Google, or Microsoft.

DotKt compiles Kotlin source into .NET assemblies. You can import types from .NET
libraries, call them from Kotlin, and reference the resulting DLL from another
Kotlin or C# project. Java runs the Kotlin compiler at build time. Your application
runs on the CLR without a JVM.

```kotlin
import System.IO.File

suspend fun main() {
    val lines = File.ReadAllLinesAsync("Program.kt").await()
    val count = lines.count { it.isNotBlank() }
    println("$count non-blank lines")
}
```

Here, `ReadAllLinesAsync` is a .NET method, `await()` suspends the Kotlin coroutine
until the task completes, and `count` comes from the Kotlin standard library.

> [!WARNING]
> DotKt is experimental. Compiler metadata and the internal ABI can change between
> releases. When upgrading, rebuild your Kotlin libraries and their consumers with
> the same SDK. See the [changelog](CHANGELOG.md) for public API changes.

## Quick start

With the .NET 10 SDK and the [DotKt NuGet feed](docs/user/getting-started.md#2-install)
configured, DotKt 0.9.43 and later can build a project without a separate Java installation.

```sh
dotnet new install DotKt.Templates
dotnet new dotkt-cli --use-bundled-jre -o Hello
cd Hello
dotnet run
```

The switch also works with `dotkt-mpp`. It asks NuGet to restore a private
Temurin 21 JRE for the compiler. Omit it to keep using your existing Java setup.
The application itself only needs .NET.

## Run the example

Use the .NET 10 SDK for this example. The compiler tools need the .NET 10 runtime
(10.0.12 or later in the 10.0 line) and Java 21 or newer. You can also target
`net8.0` or `net9.0` with their respective targeting packs, or `net11.0` with
the .NET 11 SDK installed alongside the .NET 10 runtime.

In a new directory, save the Kotlin example as `Program.kt` and create
`Hello.csproj` next to it:

```xml
<Project Sdk="DotKt.Sdk/0.9.43">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
  </PropertyGroup>
</Project>
```

The SDK in the first line tells MSBuild to compile Kotlin. The `.csproj` extension
lets .NET tools recognize the project. You can also use `.ktproj`.

For this standalone example, save the following as `NuGet.Config` in the same
directory. In an existing workspace, [add the DotKt feed](docs/user/getting-started.md#2-install)
without removing your other sources.

```xml
<configuration>
  <packageSources>
    <clear />
    <add key="dotkt" value="https://dotkt.utatane.dev/nuget/index.json" />
  </packageSources>
</configuration>
```

Run `dotnet run` from that directory. The program prints `6 non-blank lines`.
If MSBuild cannot find `DotKt.Sdk`, run `dotnet nuget list source` there and
check that the DotKt feed is enabled.

Prefer a template? The [getting started guide](docs/user/getting-started.md)
covers `dotnet new dotkt-cli` and `dotnet new dotkt-mpp`. The latter supports
Kotlin `expect` and `actual` declarations in one CLR build.

## Using DotKt

- [Calling .NET from Kotlin](docs/user/using-dotnet-from-kotlin.md) — reference a
  NuGet package or C# project, then use its types, delegates, events, and
  `ref`/`out` parameters from Kotlin.
- [Coroutines and .NET awaitables](docs/coroutine-abi.md) — Kotlin callers use
  `suspend` functions directly. C# callers can await their `Task` or `Task<T>` bridges.
- [Building and debugging](docs/user/getting-started.md#4-build-and-run) — Kotlin
  source locations in Portable PDBs, compiler plugins, and reference assemblies.
- [Supported features](docs/user/supported-features.md) and
  [differences from Kotlin/JVM](docs/user/kotlin-on-clr-differences.md) — language
  support, standard library behavior, and CLR interop limits.

## Related projects

| Project | What it provides |
| --- | --- |
| [dotktx.coroutines](https://github.com/tmyt/dotktx.coroutines) | Structured concurrency, flows, and channels |
| [dotktx.atomicfu](https://github.com/tmyt/dotktx.atomicfu) | Atomic operations |
| [dotktx.serialization](https://github.com/tmyt/dotktx.serialization) | CLR port of `kotlinx.serialization` (Core and JSON) |
| [dotktx.compose](https://github.com/tmyt/dotktx.compose) | Compose runtime for .NET |
| [dotktx.compose.ui](https://github.com/tmyt/dotktx.compose.ui) | Compose UI using native WinUI 3 and AppKit controls |
| [dotktx.experimental.lspsupport](https://github.com/tmyt/dotktx.experimental.lspsupport) | Experimental Kotlin language server support for DotKt projects |

## How it works

1. `dll2klib` projects the .NET references selected by MSBuild into metadata-only
   Kotlin libraries (KLIBs). For DotKt assemblies it combines Kotlin frontend
   metadata with the corresponding CLR declarations.
2. `kotc` uses the Kotlin 2.5.0 frontend for name resolution and type checking.
   It records the selected declarations and Kotlin semantics in BIR.
3. `bir2cir` maps Kotlin types and calls to their CLR representations in CIR.
   The SDK supplies the mapping between the reference and runtime assemblies of
   the Kotlin standard library.
4. `ilemit` emits the specified CLR types, members, and instructions as CIL.

The MSBuild SDK runs lowering and emission together in-process. It does not
write CIR by default; specify `-p:DotKtCirFormat=json` to inspect the emitted
CLR representation. Both backend command-line tools remain available.

See the [architecture](docs/architecture.md), [Kotlin-to-CLR semantics](docs/dotkt-semantics.md),
and [BIR/CIR specification](docs/bir-cir-spec.md) for details.

## Building DotKt from source

To build the compiler, use the .NET 10 SDK, JDK 21, Bash, and Make.
Building the standard library and packages also requires Python 3. `make pack`
needs the .NET 8 targeting pack as well: install the .NET 8 SDK, or set
`DOTKT_NET8_REFPACK_DIR` to the targeting pack's `ref/net8.0` directory.
For `make verify`, also install the .NET 9 and 11 SDKs, the .NET 8 runtime,
`jq`, a C compiler (`cc`), and [the version of ILVerify used by CI](.github/workflows/verify.yml).
Before building an in-repo `.ktproj` directly, run `make stdlib`; add
`DOTKT_STDLIB_FAMILY=net8.0` if it targets .NET 8 or 9.
Application developers only need the published SDK and its
[prerequisites](docs/user/getting-started.md#1-prerequisites).

```bash
make help                          # List build and test targets
make pack                          # Build the toolchain, stdlib, and five packages in build/nuget-feed
make dev SRC=path/to/Foo.kt RUN=1  # Compile and run one Kotlin file
make verify                        # Run the full verification suite
```

[Documentation index](docs/README.md) · [Issue tracker](https://github.com/tmyt/dotkt/issues)
