# Hot Reload

From a DotKt SDK application directory, run:

```console
dotnet watch --project App.ktproj --property:DotKtHotReload=true
```

Use the .NET 10 SDK and a framework-dependent, unoptimized .NET 10 Debug
executable. The toolchain NuGet package includes the development tools.
No additional global tool or compiler checkout is needed. If the machine
does not have Java, set [`DotKtUseBundledJre`](getting-started.md#build-without-installing-java-dotkt-0943-and-later)
to `true` so NuGet restores the build JRE too.

To opt in for all local Debug runs, set this in the application project
and run `dotnet watch`:

```xml
<PropertyGroup Condition="'$(Configuration)' == 'Debug'">
  <DotKtHotReload>true</DotKtHotReload>
</PropertyGroup>
```

This also changes `dotnet run` for those runs. It does not add an update
agent to your published app. Pass application arguments after `--`.
With the SDK launcher, .NET does not append `commandLineArgs` from
`launchSettings.json`. Supply those arguments explicitly, for example
`dotnet watch --project App.ktproj -- --mode demo` with project opt-in.

## Edit and recover

Wait for `watch: ready pid=…`, then save a change to an existing Kotlin
source file. An applied generation changes future calls without re-running
`main`. Try changing an event handler from `count++` to `count += 2`.
The compiler checks the whole module, so a large save can take time.

- **Compilation failed:** the app keeps running the last good version.
  Fix the source and save again.
- **Restart required:** the edit could not be applied safely. Undo it or
  change it to a supported edit and save again. Changes are always compared
  with the last applied version, not the previous save.
- **Updates stopped:** exit and start a fresh session. Also restart after
  adding files, changing dependencies or changing project settings.
  Starting a new process loses its in-memory state.

## Compose

Use a [host that registers its recomposer](../compiler-session.md#optional-development-compose-refresh)
and the Compose package's compiler plugin. The SDK builds the refresh hook
against the app's own references. A notification confirms that handlers ran,
not that a window rendered. Without a registered host, an update to code
alone does not schedule a frame.

In an existing composable, try appending a button with its own state at the
end of a layout. Removing that button disposes its state. Adding it back
starts fresh. These changes preserve unaffected earlier state. A change
that would move existing unkeyed state, such as inserting a new `remember`
in front of another, can require a restart. For insertions or reordering
among declared siblings, see [keyed regions](../compiler-session.md#edit-a-static-list-of-keyed-siblings).

## Editor integration

Editors can obtain an evaluated [launch and compilation plan](../compiler-session.md#development-only-watch-and-run)
from MSBuild. Use [debugger-owned updates](debugging.md#opt-in-editing-under-netcoredbg-development-cli)
for supported debugging sessions. Attaching a debugger to a watch app
disables watch updates; the two update mechanisms cannot own the same process.
