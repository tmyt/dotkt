# Hot Reload

From a DotKt SDK application directory, run:

```console
dotnet watch
```

Use .NET SDK 10.0.300 or newer and a framework-dependent, unoptimized .NET 10
Debug executable. The toolchain NuGet package includes the development tools.
No additional global tool or compiler checkout is needed. If the machine
does not have Java, set [`DotKtUseBundledJre`](getting-started.md#build-without-installing-java-dotkt-0943-and-later)
to `true` so NuGet restores the build JRE too.

No Hot Reload property is needed. Use `dotnet run` to run normally, or
`dotnet watch --no-hot-reload` to rebuild and restart instead of applying
updates to the current process. The SDK does not add an update agent to
normal builds or published applications.

Look for **`watch: ready pid=…`** to confirm that Kotlin edits are active.
The .NET watch banner alone does not tell you that. If your project runs
through a custom launcher, requires post-compilation targets, or uses options
that the [compilation plan](../compiler-session.md) cannot represent,
DotKt keeps the normal launch command and prints
`DotKt Hot Reload disabled:` with the reason.

If the directory has more than one project, specify the app. Pass application
arguments after `--`:

```console
dotnet watch --project App.ktproj -- --mode demo
```

During Hot Reload, .NET does not append `commandLineArgs` from
`launchSettings.json` to the SDK launcher's arguments. Supply them explicitly.

## Edit and recover

Once ready, save a change to an existing Kotlin source file.
An applied generation changes future calls without re-running
`main`. Try changing an event handler from `count++` to `count += 2`.
The compiler checks the whole module, so a large save can take time.
Look for **`DotKt: Kotlin changes applied.`** The outer .NET watcher may
report “No managed code changes to apply” for the same save. That message
refers to its own update mechanism, not to the Kotlin edit.

To compile a file without triggering updates when it is saved, set
`<KotlinCompile Update="Generated.kt" Watch="false" />` in an `ItemGroup`.
The next save of a watched source compiles the current contents of both files.

- **Compilation failed:** the app keeps running the last good version.
  Fix the source and save again.
- **Restart required:** the edit could not be applied safely. Undo it or
  change it to a supported edit and save again. Changes are always compared
  with the last applied version, not the previous save.
- **Update notification failed:** the code changed, but an update handler
  failed. The UI may still show the previous content.
- **Updates stopped:** exit and start a fresh session. Also restart after
  adding files, changing dependencies or changing project settings.
  Starting a new process loses its in-memory state.

For troubleshooting, set `DOTKT_WATCH_VERBOSE=1` in the environment before
starting `dotnet watch`. DotKt then includes reference selection, generation
numbers, state recreation reasons and notification status. For an ordinary
build, use `dotnet build -v:detailed` to see reference selection.

## Compose

Use a [host that registers its recomposer](../compiler-session.md#optional-development-compose-refresh)
and matching SDK and Compose Runtime packages. The Runtime package
registers the refresh hook automatically for Hot Reload. Look for `watch: Compose recomposer registered.`
to confirm that the host connected. A notification confirms that handlers ran,
not that a window rendered. Without a registered host, an update to code
alone does not schedule a frame.

In an existing `Grid`, try adding a row and inserting a button between two
others, then moving it or removing it. You can use ordinary Kotlin and
Compose calls. You don't have to register the children with the watcher.
Try changing a click handler to update a different counter in the same
save. Existing callbacks that escaped to other code keep their original
captures; new callbacks use the new ones.

If two similar controls cannot be matched safely, the edited section can
start fresh instead of transferring one control's state to another.
Removing a button disposes the state owned by its subtree. Adding it back starts fresh.
For an edit that could shift an existing `remember` slot, watch can print
`DotKt: UI state may reset at Program.kt:7.` after the code update. This
does not restart the app. On the next recomposition the affected composable
starts fresh, including its effects.
State outside it stays in place. Put independently edited sections in
separate composables to keep their lifetimes independent.

If the compiler cannot identify the code or a safe boundary for the edit,
the last working UI remains available. For explicit control of identity
among declared siblings, see [keyed regions](../compiler-session.md#edit-a-static-list-of-keyed-siblings).

## Editor integration

Editors can obtain an evaluated [launch and compilation plan](../compiler-session.md#development-only-watch-and-run)
from MSBuild. Use [debugger-owned updates](debugging.md#opt-in-editing-under-netcoredbg-development-cli)
for supported debugging sessions. The debugger can refresh a registered
Compose host after supported body and structural edits. Its additional
stack, symbol, and breakpoint checks can require a restart where watch
would accept the edit. Attaching a debugger to a watch app
disables watch updates; the two update mechanisms cannot own the same process.
