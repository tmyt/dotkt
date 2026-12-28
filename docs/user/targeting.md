# Choose a .NET target

The target framework moniker (TFM) in your project, such as `net10.0`, determines
which .NET APIs you can compile against and which runtime you need to run the app.
It does not select the runtime that hosts the compiler.

## Build and run prerequisites

| What | What to install or select |
|---|---|
| .NET build SDK | Use the .NET 10 SDK for `net8.0`, `net9.0`, or `net10.0`, and the .NET 11 SDK for `net11.0`. Run `dotnet --version` in your workspace to check which SDK is selected. |
| Compiler host runtime | Use `Microsoft.NETCore.App` **10.0.12 or later in the .NET 10.0 line**, or **.NET 11**. The packaged compiler tools use a compatible .NET 10 runtime when present and can run on .NET 11 without .NET 10 installed. Check the available runtimes with `dotnet --list-runtimes`. |
| Targeting packs | The build needs the reference assemblies for each target, not its runtime. These come from the .NET targeting packs; restore can acquire missing packs from your configured sources. |
| Java | The Kotlin frontend needs a JDK or JRE **21 or newer** to build. The launcher uses `JAVA_HOME`, or `java` on `PATH` when `JAVA_HOME` is unset. Set `DotKtJavaHome` to a Java home directory to override it for DotKt (for example, `dotnet build -p:DotKtJavaHome="/opt/java 21"`), or [restore the bundled JRE](getting-started.md#build-without-installing-java-dotkt-0943-and-later). |
| Application runtime | To run a framework-dependent app, install the .NET runtime for its target. For example, a `net8.0` app can build on a machine with only the .NET 10 runtime and the .NET 8 targeting pack, but running it normally needs the .NET 8 runtime. The app does not need Java or the DotKt compiler. |

The .NET build SDK is separate from the **DotKt project SDK** selected in the
project file or `global.json`. Support for `net8.0` and `net9.0` starts with
DotKt 0.9.44. If your project pins an older DotKt SDK, upgrade the pin before
switching to either target.

## Framework APIs and the Kotlin standard library

The SDK uses your target's .NET reference assemblies and selects a compatible
Kotlin standard-library family. These are separate choices:

| Target framework | .NET framework APIs | Kotlin stdlib family |
|---|---|---|
| `net8.0` | .NET 8 | `net8.0` |
| `net9.0` | .NET 9 | `net8.0` |
| `net10.0` | .NET 10 | `net10.0` |
| `net11.0` | .NET 11 | `net10.0` |

For example, a `net9.0` project can use .NET's
`System.Collections.Generic.OrderedDictionary<K, V>`, but it cannot use the
Kotlin `toClrOrderedDictionary()` extension, which is only in the `net10.0`
stdlib family. `toClrDictionary()` is available in both families. No extra SDK
settings are needed to select the family.

## Build for one or more targets

Use `TargetFramework` if you only need one target. To build the
[`hello.csproj` example](getting-started.md#3-hello-world) for both .NET 8 and
.NET 10, keep its DotKt SDK pin and replace the `TargetFramework` line with
this line inside the existing `PropertyGroup`:

```xml
<TargetFrameworks>net8.0;net10.0</TargetFrameworks>
```

From the `hello` project directory, build both targets and select one at a time
to run:

```sh
dotnet build hello.csproj
dotnet run --project hello.csproj --framework net8.0
dotnet run --project hello.csproj --framework net10.0
```

The SDK builds each target separately and writes its output under
`bin/Debug/<tfm>/`. Shared source and dependencies must work for every target
you build, or you must select different inputs for different targets. If you
are choosing targets for a NuGet package, see
[Build and distribute a library](libraries.md).
