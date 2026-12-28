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
  suspension, SourceLink, or Edit and Continue.

## Symbols and optimization

`DebugType=none` omits the PDB. `DebugType=portable` emits an external Portable
PDB and works with optimized builds. Embedded PDBs are not supported.

`Optimize` controls the assembly's JIT optimization policy, independently of
`DebugSymbols` and `DebugType`. It defaults to `false` in Debug and `true` in
Release. Optimized code can step differently and some values may be unavailable.
For a Release build with JIT optimizations suppressed, use
`dotnet build -c Release -p:Optimize=false`.
