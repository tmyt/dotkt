# Resolve the Kotlin classpath for an editor

Use `DotKtResolveFrontendClasspath` to ask the SDK for the classpath it uses to
compile a project. This target replaces the split API in **DotKt 0.9.44**.
Ordinary application and library projects do not need to call the target:
`dotnet build` already uses it.

## Query a restored project

From the workspace root of the [library example](libraries.md), or with your
own DotKt project, restore before querying MSBuild:

```bash
dotnet restore App/App.csproj
dotnet msbuild App/App.csproj -getTargetResult:DotKtResolveFrontendClasspath
```

Use the same project, configuration and runtime identifier (RID) as the build
you are analyzing. For example, if that build specifies a RID, restore for it
and pass the same `RuntimeIdentifier` MSBuild property when querying the target.
Restore again when the target, RID, or references change. This command runs
MSBuild targets, not just project evaluation. It can build projects referenced
by `ProjectReference` and generate missing KLIBs. Allow for writes to build
directories and handle build failures before using the returned classpath.

The target returns `@(DotKtResolvedFrontendClasspath)` in compiler classpath
order. The MSBuild JSON result exposes the items under
`TargetResults.DotKtResolveFrontendClasspath.Items`.

| Field | Meaning |
| --- | --- |
| `Identity` | Absolute path to the KLIB. |
| `Kind` | `Stdlib` on the first entry for the target, then `Reference` for each projected assembly, in resolution order. |
| `SourceAssembly` | Absolute path to the DLL used to create a `Reference` entry; absent on the stdlib entry. |
| `TargetFramework` | Target framework moniker, such as `net10.0`. |
| `RuntimeIdentifier` | The target RID, or empty if none was set. |
| `KotlinFriend` | `true` on a selected reference from an explicit `ProjectReference` marked `KotlinFriend="true"`; absent otherwise. |

For example, with `jq` installed, print the classpath for `net10.0` with no
RID, keeping the returned order:

```bash
dotnet msbuild App/App.csproj -getTargetResult:DotKtResolveFrontendClasspath |
  jq -r '.TargetResults.DotKtResolveFrontendClasspath.Items[]
    | select(.TargetFramework == "net10.0" and (.RuntimeIdentifier // "") == "")
    | .Identity'
```

For a [multi-target project](targeting.md), the outer build queries every
inner target and returns their combined rows. Select one group by both
`TargetFramework` and `RuntimeIdentifier`. Do not sort the paths, deduplicate
across groups, or combine groups into one classpath. A group may contain only a
stdlib entry. The SDK has already selected the correct stdlib and .NET
references; do not infer them from target names or from directories inside
the toolchain package.

Within the selected group, use the identities marked `KotlinFriend=true` as
Kotlin friend paths as well as ordinary classpath entries. This grants Kotlin
source access to `internal` declarations; it does not grant CLR
`InternalsVisibleTo` access.

## Migrate from the split classpath API

Replace `DotKtResolveKlibReferences` with `DotKtResolveFrontendClasspath`.
The old `$(DotKtStdlib)` property and `@(DotKtResolvedKlibReference)` item have
been removed. Use the new items as returned, with the stdlib already first.
If you only need projected references, filter for `Kind=Reference`.
`$(DotKtKotlinVersion)` still identifies the embedded Kotlin version.

For SDK installation see [Getting started](getting-started.md). For debugging
the built assembly, see [Debugging](debugging.md); the editor classpath is not a
.NET debugger launch configuration.
