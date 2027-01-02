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

**DotKt 0.10.0 is the first stable ABI release.** Applications can upgrade
to a compatible newer SDK without rebuilding older libraries within the
[ABI support window](docs/user/libraries.md#binary-compatibility).
If you are upgrading from 0.9.x or a 0.10.0 preview, rebuild your Kotlin
libraries and their callers together once. See the [changelog](CHANGELOG.md)
for breaking changes.

## Quick start

Install the [.NET SDK and compiler prerequisites](docs/user/targeting.md).
Then use the DotKt templates from NuGet.org to create and run a Kotlin
console app on .NET 10:

```sh
dotnet new install DotKt.Templates@0.10.0
dotnet new dotkt-cli --use-bundled-jre -o Hello
cd Hello
dotnet run
```

This prints `Hello, World, from DotKt — Kotlin on .NET!`. Omit
`--use-bundled-jre` to use your installed Java 21 or newer.
See [installation](docs/user/getting-started.md#2-install) for workspaces with
custom NuGet sources or package source mappings.

## Run the example

Replace `Hello/Program.kt` with the Kotlin code above and run `dotnet run`
from `Hello` again. It reads its own source and prints `6 non-blank lines`.
The generated `.csproj` uses the Kotlin SDK (for example,
`<Project Sdk="DotKt.Sdk/0.10.0">`), so there is no C# source to maintain.

## Using DotKt

| I want to… | Guide |
|---|---|
| Start an app or use Kotlin `expect` and `actual` | [Getting started](docs/user/getting-started.md) |
| Choose a .NET version or target several | [Target frameworks](docs/user/targeting.md) |
| Call .NET APIs from Kotlin | [Interop](docs/user/using-dotnet-from-kotlin.md) · [Coroutines and tasks](docs/coroutine-abi.md) |
| Set breakpoints and inspect locals | [Debug Kotlin](docs/user/debugging.md) |
| Apply Kotlin edits to a running Debug app | [Hot Reload](docs/user/hot-reload.md) |
| Share code between projects or distribute a NuGet package | [Build a library](docs/user/libraries.md) |
| Read the compiler classpath from MSBuild | [Editor integration](docs/user/editor-integration.md) |
| Check language support | [Supported features](docs/user/supported-features.md) · [Differences from Kotlin/JVM](docs/user/kotlin-on-clr-differences.md) |

## Related projects

These projects release separately. See their repositories for installation
instructions and compatible DotKt SDK versions.

| Project | What it provides |
| --- | --- |
| [dotktx.coroutines](https://github.com/tmyt/dotktx.coroutines) | Structured concurrency, flows, and channels |
| [dotktx.atomicfu](https://github.com/tmyt/dotktx.atomicfu) | Atomic operations |
| [dotktx.serialization](https://github.com/tmyt/dotktx.serialization) | CLR port of `kotlinx.serialization` (Core and JSON) |
| [dotktx.compose](https://github.com/tmyt/dotktx.compose) | Compose runtime for .NET |
| [dotktx.compose.ui](https://github.com/tmyt/dotktx.compose.ui) | Compose UI using native WinUI 3 and AppKit controls |
| [dotktx.experimental.lspsupport](https://github.com/tmyt/dotktx.experimental.lspsupport) | Experimental Kotlin language server support for DotKt projects |

## How it works

The [compiler architecture](docs/architecture.md) explains how DotKt connects
the Kotlin frontend to .NET metadata and emits CIL. See the [documentation index](docs/README.md)
for language semantics, intermediate formats and design notes.

## Building DotKt from source

[Contributor setup and build commands](docs/building-from-source.md) · [Issue tracker](https://github.com/tmyt/dotkt/issues)
