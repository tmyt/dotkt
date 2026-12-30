# Debug Kotlin on .NET

Build in Debug and launch the implementation DLL with a .NET debugger. DotKt
normally writes an external Portable PDB alongside the DLL. Use the matching
DLL and PDB from the same build, and keep the original `.kt` files available.
Set a breakpoint on an executable Kotlin statement, such as the `println`
call in the [Hello world example](getting-started.md#3-hello-world).

## Launch from VS Code

If clicking the gutter in a `.kt` file does not set a breakpoint, enable
**Debug: Allow Breakpoints Everywhere** (`debug.allowBreakpointsEverywhere`)
in the workspace settings. This lets you place a breakpoint even if no
extension registers Kotlin for debugging. Binding it still requires a matching
PDB and an executable source location.

Open the `hello` project directory as your workspace and run
`dotnet build hello.csproj -c Debug` there. With a .NET debugger that supports
[`coreclr` launch settings](https://code.visualstudio.com/docs/csharp/debugger-settings),
save this as `.vscode/launch.json`:

```json
{
  "version": "0.2.0",
  "configurations": [
    {
      "name": "Debug hello",
      "type": "coreclr",
      "request": "launch",
      "program": "${workspaceFolder}/bin/Debug/net10.0/hello.dll",
      "cwd": "${workspaceFolder}"
    }
  ]
}
```

Launch **Debug hello** from Run and Debug. Rebuild after changing the source;
this launch configuration does not build automatically. If you changed the
target framework, point `program` at the corresponding output DLL.
The Kotlin editor's JVM Run/Debug action does not launch the CLR debugger.

## What works and what to expect

- **Breakpoints and stepping:** Portable PDBs map executable statements to
  Kotlin source lines. Basic breakpoint binding and step-over were tested
  with NetCoreDbg 3.2.0-1092 on Linux and .NET 10.0.12. Same-build inline code
  retains its original source document, but debugger behavior can vary when
  a method spans several documents. Inlining from another assembly does not
  carry the producer's source paths into the consumer's PDB.
- **Locals:** Ordinary Kotlin locals with actual IL slots appear under their
  source names within their lexical scopes, including those in same-build
  inline code. Generated temporaries are not exposed as source locals.
  DotKt does not reconstruct source locals stored in capture cells or
  coroutine state, or locals eliminated by compilation.
- **Debugger features:** DotKt does not provide Kotlin expression evaluation
  (including Kotlin expressions in watches), logical stepping across coroutine
  suspension, or SourceLink. The debugger path below is separate from
  [Hot Reload without a debugger](hot-reload.md). Neither adds an editor command to VS Code.

## Symbols and optimization

`DebugType=none` omits the PDB. `DebugType=portable` emits an external Portable
PDB and works with optimized builds. Embedded PDBs are not supported.

`Optimize` controls the assembly's JIT optimization policy, independently of
`DebugSymbols` and `DebugType`. It defaults to `false` in Debug and `true` in
Release. Optimized code can step differently and some values may be unavailable.
For a Release build with JIT optimizations suppressed, use
`dotnet build -c Release -p:Optimize=false`.

## Opt-in editing under NetCoreDbg (development CLI)

This requires Linux x64, .NET 10 CoreCLR, and the official
[NetCoreDbg 3.2.0-1092 release](https://github.com/Samsung/netcoredbg/releases/tag/3.2.0-1092).
Use an unoptimized, framework-dependent Debug application with Portable PDBs
and SDK-managed compiler arguments. Use either no plugins or
a single plugin with its registered debugger-notification adapter, such as
the one supplied by Compose Runtime. Unregistered startup hooks, additional
plugins and multi-project watch are not supported. The CLI owns a
fresh process; attaching to an existing process is not supported. It enables
debugger Hot Reload and `DOTNET_MODIFIABLE_ASSEMBLIES=debug` at launch. It does
not run the ordinary watch update agent; that agent still refuses updates with
a debugger attached. Do not use another updater in the same debuggee.

Restore the project and request a private launch from the installed SDK:

```sh
dotnet restore App.ktproj
dotnet msbuild App.ktproj -p:Configuration=Debug -p:TargetFramework=net10.0 \
  -getTargetResult:DotKtGetHotReloadLaunch
```

Check `SupportsDebuggerEdits` on the single item in
`TargetResults.DotKtGetHotReloadLaunch.Items`. If it is `false`, the item gives
`DebuggerEditUnsupportedReason` instead of a debugger host. If it is `true`,
use the `DebuggerHost` and `Identity` paths:

```sh
dotnet "<DebuggerHost>" "<Identity>" /path/to/netcoredbg
```

At the initial stop, run `break /absolute/path/Program.kt:12` (choose the
line before the call you want to edit), then `continue`. Save the source file
and run `apply` while stopped. `next`, `step`, `stack` and `locals` are also
available. `delete <breakpoint-id>` removes a breakpoint; `quit` or EOF ends
the session. Prepare a fresh plan directory to restart.

For [Compose](hot-reload.md#compose), stop between frames, outside the
composable you are editing. Try changing an integer literal in a direct call
in its body. Run `apply`, then `continue`: the debugger delivers the update
notification and the host processes the queued refresh on its UI thread.
The existing composition and remembered state stay in place. No extra
click or state change is needed. A successful `apply` confirms the code
update, not a rendered frame. Check for `watch: Compose recomposer registered.`
at startup. The same path can apply supported layout changes and add or
edit generated callbacks when the shared edit plan proves their identity,
direct creation and capture contract.

For example, in a composable taking `onClick` as a parameter, changing
`Hello` to `World` in `RenderButton(count, onClick, "Hello: ${count.intValue}")`
can refresh the label. A generated callback is a separate implementation
from the body that constructs its delegate. Both follow the same edit-plan
checks as [watch without a debugger](hot-reload.md) and the debugger may
additionally refuse an ambiguous breakpoint or symbol move.

`apply` never resumes the application. When a change is refused, the running
generation is unchanged; stops still describe the live PDB, not unsent source
on disk. If the debugger cannot confirm a submitted change in full, the CLI
ends the session and requires a restart rather than retrying. An inspection
timeout also ends the session: an outstanding MI response must not be mistaken
for the next command's response.

The CLI disables NetCoreDbg's Just My Code mode and inspects every reported
stopped thread. It refuses empty, saturated, or unidentified stacks (which
can also prevent updates when background threads are waiting). NetCoreDbg MI
can omit native or unmapped managed frames even with Just My Code disabled;
this profile only checks mapped, reported frames. Use it for a controlled
managed debugging session where the edited method is known to be inactive;
do not use it to establish inactivity through native or unmapped transitions.

The CLI keeps an existing breakpoint ID when its location moves. It uses
the two PDBs and, when IL offsets change, the shared edit plan's retained
source statement. If the current or new location does not have a unique
binding, including when inlined code makes method ranges overlap across
documents, delete the breakpoint before applying the edit and set it again at
the desired location. If NetCoreDbg cannot confirm the corresponding
binding after submission, the CLI ends the session.

| Supported by this CLI | Refused or not supported |
| --- | --- |
| A batch of supported body changes and generated definitions, with a Portable PDB delta keyed to live method tokens | A replaced or retired method on any reported stack, including an older version; ambiguous or incomplete stack information; retirement of methods with visible source locations |
| Line-only movement in unchanged methods alongside a code update, and unambiguous breakpoint moves | An unchanged body that needs more than a line shift, a segmented constructor or secondary inline document that needs line changes, conflicting line mappings, unresolved breakpoint bindings, or line movement without a code update |
| Next invocation uses the updated method and its updated symbols | Generic method updates, exception regions in edited methods, remapping an active frame, or migrating captured values and suspended continuations |
