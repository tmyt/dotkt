# Getting started with DotKt (Kotlin on .NET)

DotKt compiles **Kotlin to a normal .NET assembly**. You write ordinary Kotlin, build with
`dotnet build`, and get a dll/exe that runs on the CLR and can be referenced from C#.

Next steps after this page:

- [Target frameworks](targeting.md) — choose a .NET version or build for several.
- [Debug Kotlin](debugging.md) — set breakpoints, step through code, and inspect locals.
- [Build and distribute a library](libraries.md) — use project references or package your library for NuGet.
- [Using .NET from Kotlin](using-dotnet-from-kotlin.md) — `import System.X` and everything interop.
- [Kotlin on the CLR — what's different](kotlin-on-clr-differences.md) — the friendly tour of
  deviations from Kotlin/JVM.
- [Supported features](supported-features.md) — the scannable ✅/🚧/❌ matrix.

## 1. Prerequisites

This quickstart uses .NET 10. Check the [build and run prerequisites](targeting.md#build-and-run-prerequisites)
for the .NET SDK, compiler host runtime, Java, and application runtime. If you do not
want to install Java separately, set up the bundled JRE as described below.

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
| `DotKt.Sdk` | the MSBuild SDK for Kotlin projects; adds the matching toolchain and stdlib automatically |
| `DotKt.Sdk.Mpp` | the SDK for multiplatform projects using `expect`/`actual` in one CLR compilation |
| `DotKt.Toolchain` | the compiler pipeline (build-time only) |
| `DotKt.Stdlib` | the Kotlin standard library compiled for the CLR |
| `DotKt.Templates` | `dotnet new` project templates |

For the examples below, create a workspace directory and save this `NuGet.Config` at its root.
The mapping sends `DotKt.*`, including the optional JRE, to the public DotKt feed and
uses nuget.org for other packages. The projects created inside the workspace inherit it.
For an existing solution, add the DotKt source and mapping to its NuGet configuration
without removing sources it already needs.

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

From that workspace, install the templates. This quickstart pins a stable release so it
works the same way across feed updates:

```bash
dotnet new install DotKt.Templates@0.9.44 --nuget-source https://dotkt.utatane.dev/nuget/index.json
```

The template install's source argument does not configure package restore for generated projects;
keep the `NuGet.Config` above in place. The generated project pins the matching DotKt SDK.

Use stable packages by default. Stable releases and published previews share the same feed.
To opt into a preview, pick its exact published version, including the prerelease suffix,
when installing the templates. For an existing project, update the `Sdk` version (or the
`msbuild-sdks` pins in `global.json`) to that same version. An unpinned template install
does not select previews.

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
<Project Sdk="DotKt.Sdk/0.9.44">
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

By default the project compiles its `.kt` files automatically. To change the .NET version
or build for more than one version, see [Target frameworks](targeting.md).

### Multiplatform (`expect`/`actual`)

From the workspace root again, use `dotkt-mpp` for a Kotlin multiplatform project with a common
`expect` fragment under `common/` and a CLR `actual` fragment under `clr/`:

```bash
dotnet new dotkt-mpp -o hello-mpp
cd hello-mpp
dotnet run
# Hello, World, from a DotKt multiplatform app on .NET!
```

The template uses `<Project Sdk="DotKt.Sdk.Mpp">` and writes a `global.json` next to the project.
Keep that file: it pins both `DotKt.Sdk.Mpp` and the base `DotKt.Sdk` that it imports. When
upgrading, update both `msbuild-sdks` pins together.

## 4. Build and run

```bash
dotnet build        # compile only
dotnet run          # compile + run
```

The SDK tracks `.kt` edits in MSBuild's up-to-date checks. You can build and run from the terminal
without editor integration. For breakpoints, stepping, and launch setup, see
[Debug Kotlin](debugging.md). For editor tool authors, see [Editor integration](editor-integration.md).
Other Kotlin or C# projects can use a [project reference](libraries.md).

### Inspect compiler intermediates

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

See [Build and distribute a library](libraries.md) for project references and NuGet packages.
To also emit a declaration-only reference DLL for project-reference compilation, set
`ProduceReferenceAssembly=true`. It preserves signatures, generic constraints and Kotlin
metadata. Run and debug the implementation DLL, not the reference DLL.

Use [managed resources](../application-manifest.md#managed-resources) to embed files in the DLL with
`EmbeddedResource`. See [Windows application manifests](../application-manifest.md) for `ApplicationManifest`, native
resources and assembly-version settings.

## 5. Working in the DotKt repository itself (contributors)

To build, test, or package DotKt itself, see [Building DotKt from source](../building-from-source.md).
