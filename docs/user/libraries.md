# Build and distribute a Kotlin library

A DotKt library builds to a .NET DLL. Use a `ProjectReference` while developing
the library and its consumer together, or pack it as a NuGet package for
consumers in other workspaces.

This walkthrough uses **DotKt 0.10.0** for both projects. See
[Getting started](getting-started.md) for the build prerequisites. The example
needs both the .NET 8 and .NET 10 targeting packs; it runs the app on .NET 10.

## Choose a library target

Start with the lowest [target framework](targeting.md) that provides the APIs
you need and supports your dependencies. A `net8.0` library can serve a
`net10.0` app without publishing a separate `net10.0` DLL. The library builds
against .NET 8 APIs; the app builds against .NET 10 APIs and uses the .NET 10
Kotlin stdlib family. The app does not need the .NET 8 runtime just because it
references a `net8.0` library.

Use `<TargetFrameworks>net8.0;net10.0</TargetFrameworks>` when you want to ship
separate implementations or expose additional APIs on the higher target. The
SDK builds each target separately, and NuGet selects a compatible asset for the
consumer. Build and test every target you ship. Public signatures as well as
implementation code must use APIs available for that target, and each dependency
must provide suitable assets. A higher-target app cannot make an API available
when the library itself is being compiled for a lower target.

## Reference the library from a project

Create a workspace with this layout and make an empty `local-feed` directory:

```text
global.json
NuGet.Config
Library/
  Library.csproj
  Greeting.kt
App/
  App.csproj
  Program.kt
local-feed/
```

Use NuGet.org for the released SDK, as in
[Getting started](getting-started.md#2-install), and a local source for the
example package. For a workspace just for this example, use this `NuGet.Config`.
If you are testing a locally built SDK, add its package directory as a separate
source and map `DotKt.*` to it. Keep NuGet.org enabled for other dependencies;
map `DotKt.Build.Jre.*` to NuGet.org too if you use the bundled JRE.
For a local SDK build, set `NUGET_PACKAGES` to a fresh directory before the
first restore and keep it set for every command in this example. Otherwise
a cached package of the same version can hide the build you want to test.

```xml
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
    <add key="local" value="./local-feed" />
  </packageSources>
  <packageSourceMapping>
    <clear />
    <packageSource key="nuget.org">
      <package pattern="*" />
    </packageSource>
    <packageSource key="local">
      <package pattern="Example.Greetings" />
    </packageSource>
  </packageSourceMapping>
</configuration>
```

Pin both projects to the same SDK in `global.json`:

```json
{
  "msbuild-sdks": {
    "DotKt.Sdk": "0.10.0"
  }
}
```

`Library/Library.csproj`:

```xml
<Project Sdk="DotKt.Sdk">
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>
    <PackageId>Example.Greetings</PackageId>
    <Version>1.0.0</Version>
  </PropertyGroup>
</Project>
```

`Library/Greeting.kt`:

```kotlin
package greetings

public inline fun greet(name: String): String = "Hello, $name!"
```

`App/App.csproj`:

```xml
<Project Sdk="DotKt.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <OutputType>Exe</OutputType>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="../Library/Library.csproj" />
  </ItemGroup>
</Project>
```

`App/Program.kt`:

```kotlin
import greetings.greet

fun main() {
    println(greet("DotKt"))
}
```

From the workspace root:

```bash
dotnet run --project App/App.csproj
# Hello, DotKt!
```

The app compiles against the library's DLL, not against `Greeting.kt`. DotKt
reads the Kotlin metadata from the referenced assembly, including the body
needed to inline `greet` into the app. This small example deliberately uses
`inline` to exercise that path. Kotlin may warn that inlining a function
this simple is unlikely to improve performance.

## Expose a member indexer to C#

Eligible public instance `operator fun get` and `operator fun set` on Kotlin
classes and interfaces can also be used as ordinary C# indexers. No C# 15
extension support is needed:

```kotlin
class Box {
    private val values = IntArray(2)
    operator fun get(index: Int): Int = values[index]
    operator fun set(index: Int, value: Int) { values[index] = value }
}
```

```csharp
var box = new Box();
box[1] = 42;
Console.WriteLine(box[1]); // 42
```

A getter alone exposes a read-only indexer. A get/set pair shares an indexer
only when both are declared on the same type and their index and value types
match. An override still dispatches through the inherited indexer. The original
methods and their CLR names are unchanged. Generic methods and operators that
need extra context arguments or suspend are not indexers.

Default indexed properties and ordinary `Item` properties can coexist. The
indexer's generated accessors have their own CLR names. Avoid choosing those
synthetic names with `@ClrName`: an exact signature collision preserves the
explicitly named method and can change the generated accessor's binary name.

## Expose an extension indexer to C# 15

Declare the operators at the top level in your Kotlin library:

```kotlin
package bags

class Bag(var number: Int)
operator fun Bag.get(index: Int): Int = number + index
operator fun Bag.set(index: Int, value: Int) { number = value - index }
```

Import the namespace in the C# project:

```csharp
using bags;

var bag = new Bag(0);
bag[3] = 17;
Console.WriteLine(bag[2]); // 16
```

The operators remain callable as static methods. Only public extension
operators contribute accessors. A getter may stand alone, as may a setter.
To read and write through one indexer, use matching receiver, index and value
types and generic constraints. C# must be able to infer all generic arguments
from the receiver. For example, `operator fun Bag.get(i: Int): Box<*>`
does not expose an indexer: a `Box<String>` is not a `Box<object>` on
the CLR. Use the original static method when a slot requires a projection.
Suspend functions and functions requiring context parameters or hidden
runtime type information also have no C# indexer.

## Pack the library and consume it through NuGet

Pack the library into the local feed:

```bash
dotnet pack Library/Library.csproj -c Release -o ./local-feed
```

Replace the `ProjectReference` in `App/App.csproj` with:

```xml
<PackageReference Include="Example.Greetings" Version="1.0.0" />
```

Restore again so the app uses the package, then run it:

```bash
dotnet restore App/App.csproj --force
dotnet run --project App/App.csproj --no-restore
# Hello, DotKt!
```

Your package contains the library for each target you packed and records its
NuGet dependencies. The SDK supplies the normal `DotKt.Stdlib` dependency;
`DotKt.Toolchain` is a private build dependency and is not required to run the
library. Declare your own dependencies with `PackageReference`, and do not mark
one private if consumers need it to compile or run. When retesting a changed
package, increment its version and update the reference so an existing NuGet
cache cannot select the old package with the same ID and version.

For a build, pin `DotKt.Sdk` and, if used, `DotKt.Sdk.Mpp` to the same version.
The SDK selects an exact private Toolchain and checks the resolved standard
library for each target, including direct references and the runtime copy.
If the build reports `DOTKTSDK003` or `DOTKTSDK004`, align the SDK pins, remove
conflicting overrides or direct references, and restore. Do not pin the
runtime to an exact version in a library package: its dependency is a minimum.

## Binary compatibility

**DotKt 0.10.0 stable is the first stable ABI (V1).** When moving from
0.9.x or a 0.10.0 preview, rebuild and repack Kotlin libraries first, then
rebuild their Kotlin and .NET callers. Preview builds do not set a baseline.

**Referencing an existing DLL from Kotlin.** The SDK checks the DLL's
`DotKt.Abi` generation, not its NuGet version. Several SDK releases can
share one generation. Only V1 exists in 0.10.0.

| Library ABI relative to the consuming SDK | What the compiler does |
|---|---|
| Current | Imports the full Kotlin API without an ABI warning. |
| One generation behind | Warns and still imports the full Kotlin API, including inline functions and default arguments. |
| Two or more generations behind | Warns and imports the DLL as an ordinary .NET assembly. Only the CLR API is available. |

For example, when V2 is current, a V1 library still works as Kotlin. When
V3 is current, you can call the library's accessible CLR methods, but cannot
rely on Kotlin names, omitted arguments or inline bodies from its metadata.
To keep the Kotlin API, update the dependency or ask its author for a build
using a supported ABI. Keep the published Kotlin metadata in both the library
and its reference DLL if you ship one.

**Running already compiled code.** The import policy applies when compiling,
not when loading a DLL at runtime. Existing managed callers, subclasses and
interface implementations can use a compatible replacement without recompiling.
This requires compatible public contracts, targets and runtime dependencies.
CLR import does not supply missing methods or make incompatible runtimes work.

**Publishing a library.** For a package built with 0.10.0 stable, use a
minimum `DotKt.Stdlib` dependency of `0.10.0`, not an exact `[0.10.0]` pin.
You do not need to republish for each SDK release. A newer library may
require a newer SDK or runtime. Build intermediates and compiler plugins are
outside the [published binary contract](../design-binary-compatibility.md#the-promise).
