# Getting started with DotKt (Kotlin on .NET)

DotKt compiles **Kotlin to a normal .NET assembly**. You write ordinary Kotlin, build with
`dotnet build`, and get a dll/exe that runs on the CLR and can be referenced from C#.

Next steps after this page:

- [Using .NET from Kotlin](using-dotnet-from-kotlin.md) — `import System.X` and everything interop.
- [Kotlin on the CLR — what's different](kotlin-on-clr-differences.md) — the friendly tour of
  deviations from Kotlin/JVM.
- [Supported features](supported-features.md) — the scannable ✅/🚧/❌ matrix.

## 1. Prerequisites

- Use the **.NET 10 SDK** to target `net8.0`, `net9.0`, or `net10.0`, or the **.NET 11 SDK** to
  target `net11.0`. Install the project's targeting pack to build and its matching runtime
  to run. The compiler tools themselves need a **.NET 10 runtime (10.0.12 or later in the
  10.0 line)** on the build machine (`dotnet --list-runtimes`).
- **A Java runtime** — a JDK or JRE, **version 21 or newer** (`java -version`). The
  DotKt Kotlin compiler front-end (`kotc`) runs on the JVM, so a Java runtime is required to *build*
  a DotKt project. (Nothing Java is needed to *run* the emitted assembly — it is plain .NET IL.)
  By default the launcher uses `JAVA_HOME`, or `java` on `PATH` if no home is set.
  You can also [use the bundled JRE](#build-without-installing-java-dotkt-0943-and-later).
  To select an installed runtime for just the compiler, set the MSBuild property `DotKtJavaHome`
  to its home directory (for example, `dotnet build -p:DotKtJavaHome="/opt/java 21"`).

NuGet selects the .NET 8 Kotlin stdlib for `net8.0` and `net9.0`, and the .NET 10 Kotlin stdlib
for `net10.0` and `net11.0`. A `net9.0` project still sees the .NET 9 framework APIs, but Kotlin
extensions that need the newer stdlib, such as `toClrOrderedDictionary`, are not in its classpath.

### Build without installing Java (DotKt 0.9.43 and later)

Use the [feed configuration below](#2-install) and install DotKt.Templates
0.9.43 or later. Then run
`dotnet new dotkt-cli --use-bundled-jre -o hello` or
`dotnet new dotkt-mpp --use-bundled-jre -o hello`.
The switch adds this setting to the project. You can also add it to an existing
project or to `Directory.Build.props`.

```xml
<PropertyGroup>
  <DotKtUseBundledJre>true</DotKtUseBundledJre>
</PropertyGroup>
```

A nonempty `DotKtJavaHome` always wins and skips the JRE download.
With the option enabled and no override, the SDK adds a private, implicit
`PackageReference` to `DotKt.Build.Jre.<host-rid>` for the machine running
MSBuild. The floating range `[21.*,22.0.0)` keeps the JRE on Temurin 21.
Windows, macOS, Linux and musl Linux hosts support x64 and Arm64.
Cross-compiling uses the same host JRE regardless of the output RID.
Only `kotc` receives this Java home. It stays out of application output,
published files and library dependencies.

Run `dotnet restore` after changing the setting or switching hosts.
You can then use `dotnet build --no-restore` offline with the restored cache.
The SDK never downloads Java during compilation.

Omitting the switch or passing `--use-bundled-jre false` leaves the property
out of the project, so workspace settings still apply. With the property unset
or false, the launcher keeps using `JAVA_HOME` or `PATH` and restore skips the
JRE even if Java is missing.

#### Updating the build JRE

A regular restore can reuse a previously resolved version. To pick up the
latest available stable 21.x package without changing the SDK or template,
run `dotnet restore --force-evaluate`. This re-evaluates other floating
dependencies too. If you use lock files, update them outside locked mode
and review the changes before committing.

The package ID depends on the build host. Sharing one `packages.lock.json`
between Linux and Windows rewrites the lock on a normal restore and fails
with `NU1004` in locked mode. For builds on multiple hosts, put the following
in the project or `Directory.Build.targets` and commit a lock file per host.
Run `dotnet restore` on each host before using `dotnet restore --locked-mode`
in CI. Use the same Java selection settings when creating and using a lock.

```xml
<PropertyGroup>
  <RestorePackagesWithLockFile>true</RestorePackagesWithLockFile>
  <NuGetLockFilePath>packages.$(MSBuildProjectName).$(NETCoreSdkPortableRuntimeIdentifier).lock.json</NuGetLockFilePath>
</PropertyGroup>
```

## 2. Install

DotKt ships five packages together. The optional
[Temurin packages](https://github.com/tmyt/dotkt.build.jre) have their own
release cycle.

| Package | What it is |
|---|---|
| `DotKt.Sdk` | the MSBuild project SDK — `<Project Sdk="DotKt.Sdk">` is all a project needs |
| `DotKt.Sdk.Mpp` | the SDK for multiplatform projects using `expect`/`actual` in one CLR compilation |
| `DotKt.Toolchain` | the compiler pipeline (build-time only; pulled in automatically by the Sdk) |
| `DotKt.Stdlib` | the Kotlin standard library compiled for the CLR |
| `DotKt.Templates` | `dotnet new` project templates |

For the examples below, create a workspace directory and save this `NuGet.Config` at its root.
The projects created inside it inherit the package sources. For an existing solution, add the
DotKt source to its NuGet configuration without removing sources it already needs.

```xml
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="dotkt" value="https://dotkt.utatane.dev/nuget/index.json" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="dotkt">
      <package pattern="DotKt.*" />
    </packageSource>
    <packageSource key="nuget.org">
      <package pattern="*" />
    </packageSource>
  </packageSourceMapping>
</configuration>
```

From that workspace, install the templates. **Pin the version** to select a known toolchain
across feed updates:

```bash
dotnet new install DotKt.Templates@0.9.43 --nuget-source https://dotkt.utatane.dev/nuget/index.json
```

The template install's source argument does not configure package restore for generated projects;
keep the `NuGet.Config` above in place.

## 3. Hello world

```bash
dotnet new dotkt-cli -o hello
cd hello
dotnet run
# Hello, World, from DotKt — Kotlin on .NET!
```

The template generates two files: `hello.csproj` and `Program.kt`. The project uses
`DotKt.Sdk`, so the `.csproj` extension does not make it a C# compilation. The project file:

```xml
<Project Sdk="DotKt.Sdk/0.9.43">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
  </PropertyGroup>
</Project>
```

And `Program.kt`:

```kotlin
fun main(args: Array<String>) {
    val who = args.firstOrNull() ?: "World"
    println("Hello, $who, from DotKt — Kotlin on .NET!")
}
```

Every `.kt` file under the project directory is compiled automatically (like `.cs` in a C#
project). There is no required Kotlin-specific configuration.

### Multiplatform (`expect`/`actual`)

From the workspace root again, use `dotkt-mpp` for a Kotlin multiplatform project with a common
`expect` fragment under `common/` and a CLR `actual` fragment under `clr/`:

```bash
dotnet new dotkt-mpp -o hello-mpp
cd hello-mpp
dotnet run
# Hello, World, from a DotKt multiplatform app on .NET!
```

It uses `<Project Sdk="DotKt.Sdk.Mpp">` and ships a `global.json` next to the project. The
`global.json` is **required**: the MPP SDK imports the base `DotKt.Sdk` through a version-less
nested import, and the NuGet MSBuild-SDK resolver reads that nested SDK's version *only* from
`global.json`'s `msbuild-sdks` map — so both `DotKt.Sdk.Mpp` and `DotKt.Sdk` are pinned there. The
template generates it for you, so the project builds out of the box.

## 4. Build and run

```bash
dotnet build        # compile only
dotnet run          # compile + run
```

The SDK tracks `.kt` edits in MSBuild's up-to-date checks. Editor project and launch support
vary; `dotnet build` and `dotnet run` do not depend on that integration. A C# project can
reference the output assembly directly via `<ProjectReference>`.

The SDK caches up to 256 KLIB ZIP readers per compilation to avoid repeatedly opening the
CLR reference libraries. Set `DotKtKlibZipFileAccessorCacheLimit` to adjust this bound, or `0` to
disable caching. Direct `kotc` invocation retains Kotlin's upstream default of 64 and accepts
`-Xklib-zip-file-accessor-cache-limit`. Projects with more than 256 reference KLIBs can raise
the SDK bound to avoid cache churn.

Intermediate BIR files default to MessagePack with fast DEFLATE in both Debug
and Release. The SDK passes CIR directly from lowering to the emitter without
writing files unless you request export. To inspect both stages as JSON, run
`dotnet build -p:DotKtBirFormat=json -p:DotKtCirFormat=json`.
The properties are independent: changing BIR recompiles Kotlin, while changing only
CIR export reruns lowering and emission without recompiling unchanged Kotlin.
Neither setting changes the embedded DLL metadata codec.
Direct kotc invocations accept `-P plugin:dotkt:bir-format=json|msgpack` (also in
Kotlin argument files), and bir2cir accepts `--cir-format=json|msgpack`.

`Optimize` controls the emitted assembly's JIT optimization policy. The normal SDK defaults are
`false` for Debug and `true` for Release; explicit overrides such as
`dotnet build -c Release -p:Optimize=false` are honored. Unoptimized output carries
`DebuggableAttribute` with JIT tracking and optimization suppression, without advertising Edit and
Continue. `DebugSymbols` and `DebugType` do not choose the optimization policy.

Starting with 0.9.20, the SDK normally emits a Portable PDB next to the Kotlin DLL. Use the
matching pair and the original `.kt` files to set a line breakpoint on an executable Kotlin statement in a .NET
debugger. Set `DebugType=none` to omit the PDB; `DebugType=portable` also works with
`Optimize=true`. The SDK supports external Portable PDBs, not embedded PDBs.

If VS Code does not find a launch target for a `.ktproj`, use a
[`coreclr` launch configuration](https://code.visualstudio.com/docs/csharp/debugger-settings)
with `program` pointing to the built DLL. The Kotlin editor's JVM Run/Debug action is not a
substitute for launching the .NET debugger.

Basic breakpoint binding and step-over were tested with NetCoreDbg 3.2.0-1092 on Linux and
.NET 10.0.12. Optimized code may step differently. Inlined code within one build retains its
original document, but breakpoint binding and stepping around multi-document methods depend on
the debugger. Code inlined from another assembly does not carry the producer's source paths into
the consumer's PDB. Ordinary Kotlin locals that have an actual IL slot are exposed by their
source names within their lexical ranges, including same-build inline locals. Generated
temporaries are not exposed as source locals. Captured cells, coroutine-spilled locals, and
locals eliminated by compilation are not reconstructed. Kotlin expression evaluation,
coroutine logical stepping, SourceLink, and Edit and Continue are not provided.

### Kotlin compiler plugins

Register a JVM compiler plugin in a Kotlin project:

```xml
<ItemGroup>
  <DotKtCompilerPlugin Include="tools/my-plugin.jar" />
  <DotKtCompilerPluginOption Include="com.example.plugin:mode" Value="full" />
</ItemGroup>
```

This is equivalent to passing `-Xplugin=tools/my-plugin.jar -P plugin:com.example.plugin:mode=full`
to `kotc`. FIR declarations and IR transformations run in the compiler JVM before DotKt
emits BIR. Use trusted JARs built for the embedded Kotlin compiler version; a plugin that
requires the Kotlin/JVM backend or a JVM runtime library is not automatically CLR-compatible.
The JAR is a build input, not a runtime dependency of your application.

A NuGet package can ship its JAR under `tools/` and register these items in
`build/<PackageId>.props`. Use a path relative to the import, for example
`Include="$(MSBuildThisFileDirectory)../tools/my-plugin.jar"`. Use
`buildTransitive/<PackageId>.props` instead only when projects referencing the
package indirectly should also execute that plugin. Requests for the same absolute JAR
path are loaded once. Options retain declaration order and repetitions; each plugin
decides which options may repeat. Changing or removing a registration, option, or
JAR content invalidates Kotlin compilation.

Visual Studio checks file timestamps before invoking MSBuild. If plugin tooling
can replace a JAR while preserving its timestamp, set
`<DisableFastUpToDateCheck>true</DisableFastUpToDateCheck>` in the project
so Build/F5 runs the same content check as `dotnet build`.

### Reference assemblies and native resources

Starting with 0.9.20, set `ProduceReferenceAssembly=true` to also
emit a declaration-only reference DLL for project-reference compilation. It preserves signatures,
generic constraints and Kotlin metadata so C# and Kotlin consumers can compile against it. The
implementation DLL is still used at runtime; the reference DLL is not a runnable artifact and
does not have its own PDB. The default remains implementation-only.

Use [managed resources](../application-manifest.md#managed-resources) to embed files in the DLL with
`EmbeddedResource`. See [Windows application manifests](../application-manifest.md) for `ApplicationManifest`, native
resources and assembly-version settings.

## 5. Working in the DotKt repository itself (contributors)

If you have the source repo rather than the NuGet packages:

```bash
make help                      # list all targets
make all                       # build the full toolchain + stdlib
make dev SRC=path/to/Foo.kt RUN=1 # compile + run one Kotlin file through the pipeline
make verify                    # run all compiler, IR, MSBuild, roundtrip, and package gates
make pack                      # produce the NuGet packages into a local feed
```

(`./scripts/dotkt.sh --run path/to/Foo.kt` is the underlying one-shot wrapper. Omit `RUN=1` from
`make dev` to compile without running.)

Release libraries may compress sufficiently large compiler metadata attributes with raw DEFLATE;
Debug builds retain uncompressed metadata, and both can consume either form. Repository stdlib
helpers default to Debug; set `DOTKT_BUILD_CONFIGURATION=Release` to select Release metadata emission.
Packaging and canonical verification default their produced stdlib to Release and include
that setting in artifact fingerprints. This setting is independent of the compiler tools' build mode.
