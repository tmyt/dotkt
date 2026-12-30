# SDK compilation sessions

This is an internal build-host API. The normal SDK build does not start a worker.
The reusable session compiles the entire Kotlin module on each request by default.
Hosts with closed inputs can opt into replay of an identical successful output.
There is no incremental FIR cache or machine-wide daemon. See [the worker protocol](kotc-worker.md).

## Preparing a session

Restore the project, select one SDK or MPP inner build, then run
`dotnet msbuild App.ktproj -t:DotKtWriteCompilationPlan -p:TargetFramework=net10.0 -p:DotKtCompilationPlanPath=/absolute/private/directory/app.json`.
Use a fresh, host-owned private directory per plan. Keep the JSON and its
companions together until disposal. They contain local paths, compiler arguments
and JVM environment settings and must not be logged or distributed.

The target can build project dependencies. It runs the SDK's own reference
projection, generator, friend, plugin and resource preparation, including producers
hooked before `KotlinCompile` and `CoreCompile`. It rechecks the resolved PE inputs
with the projector even if their timestamps are unchanged. It does not compile
the app or write a completion stamp. Projects that require
`TargetsTriggeredByCompilation` must use an ordinary build; a plan cannot
represent a post-compilation step on the emitted assembly.

Portable `DotKtKotcOptions` are supported, such as `-module-name MyModule` or
`-Xallow-kotlin-package`. Use ordinary literal words or simple double quotes for
spaces. A plan cannot export shell expansions, external argument files, or options
that override SDK-owned sources, references, plugins, or output paths. Use the
corresponding SDK items and properties when available. The ordinary build still
supports the legacy shell command-line extension point.

For an IDE or a custom host, evaluate `DotKtCompilerServicePath` in the
restored project (`dotnet msbuild App.ktproj -getProperty:DotKtCompilerServicePath`).
Reference that assembly and its adjacent dependencies from the matching toolchain.
The SDK packages a single service in `tools/hosting`; the watch and debugger
launchers are clients, not prerequisites for using the service.
The service reads the plan without loading MSBuild task instances. It uses
the SDK-selected JVM to run Kotlin and the SDK-selected references to build
for the target framework. These runtimes need not be the same as the host.

## Ownership and invalidation

- Open a `DotKt.Build.CompilerSession` for a stable plan. It owns private
  snapshots of CLR references, so building another copy of a referenced
  project does not overwrite or lock the active compiler's inputs. Dispose
  the session asynchronously to release these snapshots and the JVM.
- Each save gets a host-supplied revision number. Call `Capture(number)`
  on the saved source set, then `CompileAsync(revision, cancellation)`.
  The session serializes requests. Only `Success` has artifacts. Dispose these
  independently after consuming the DLL, PDB, reference assembly, optional
  CIR and edit origins. Their output paths never belong to the ordinary build.
- The host owns save ordering, source-set discovery and project evaluation.
  Discard superseded results, including any result overtaken after return.
  A source error is recoverable. Cancellation throws and can retire the JVM;
  the next request starts a fresh worker. A compiler failure is not retried
  transparently. When the plan has SDK-managed compiler arguments, a healthy
  JVM is reused by default, including plans with declared compiler plugins.
  Pass `reuseCompilerPlugins: false` to isolate requests that use plugins.
- Re-evaluate on project/configuration, glob membership, added or deleted
  source files, generator inputs, references, plugin, environment or tool
  changes. Add inputs known only to a custom target via
  `DotKtCompilationPlanInput`. One-shot builds remain the option for extensions
  whose dependencies cannot be enumerated. The host must coordinate graph
  changes with evaluation: a list of existing files cannot predict future
  imports or new glob matches.
- In addition, the SDK fingerprints resolved dependencies by content. An
  obsolete plan cannot be reopened. A `PlanChanged` result invalidates the
  entire session, including its reference index. Re-run the SDK target and
  open a new session; replace the host process if the loaded toolchain changes.
  A plan does not authorize reusing a previous output on a compilation failure.

## Identical-input replay and shadow invalidation

```csharp
await using var session = new CompilerSession(planPath, new CompilerSessionOptions
{
    ReuseIdenticalOutputs = true,
    TraceInvalidation = true,
});
var compiled = await session.CompileAsync(session.Capture(revision), cancellation);
using var outputs = compiled.Artifacts;
```

Turn on `ReuseIdenticalOutputs` only when the host knows the complete
compilation inputs and coordinates graph/source-set changes with plan
re-evaluation. Declare every external preparation dependency as a plan input;
if a dependency is opaque, keep replay off. The SDK admits only deterministic
plans with a tracked JVM/compiler, no compiler plugins, no custom JVM options
and no custom compiler options other than known scalar switches. Reusing a
worker with plugins does not allow reusing compilation results.
Raw frontend argument overrides outside the SDK-generated set also force a
fresh worker and disallow structural edits, even if the host would otherwise
reuse a declared plugin worker. The watch command leaves this in-session result reuse off.

The session may retain **one** verified success in a private directory. It
rechecks exact source bytes, resolved source links and fixed plan files before
and after preparing a new, independently writable output lease for the current
revision. A replay sets `CompilationResult.ReusedIdenticalInputs`. It preserves
the diagnostics and edit image (the image describes the same PE) and copies
the DLL, reference DLL, PDB and optional CIR outputs. Caller edits or disposal
of any lease cannot affect another result. Disposing the session releases its
private copy, not any outstanding lease. A changed request runs the full
pipeline and drops the old replay candidate; failed, superseded or cancelled
requests never replace it. The host must still validate the plan and revision
when it consumes a result.

`TraceInvalidation` is independent of replay. The result reports changed source
files relative to the previous verified success, conservative module-wide
dirty files, and a reason. The lowerer reports local inline bodies it actually
selected for an authored function or constructor with a known declaration origin.
The backend joins those request-local
declaration identities to source documents and the trace observes transitive
dependents in the old and new witnessed edges. This records some cross-file
recomputation invisible in a per-file BIR diff. It does **not** claim to cover
unselected lookup candidates, omitted defaults, untracked plugin dependencies,
or module-wide synthesis and representation. It also omits consumers without
an exact authored origin, including field, closure, and suspend-lambda bodies.
Unknowns keep the full module
dirty. The trace is never used to skip analysis or lowering.

## Live module edits

An `EditSession` belongs to one running implementation assembly from one
compilation plan. Initialize it with that assembly and the same compilation's
`EditImage`. Submit complete, successful builds with `Prepare`. The host
serializes preparation, transmission and acknowledgement. `NoChange` and
`RestartRequired` send nothing. A `PendingUpdate` is one atomic proposal,
not proof that the runtime applied it. Call `Complete(update, true)` only on
positive acknowledgement, or `Complete(update, false)` for a known discard.
Reconcile an unknown result with the runtime before submitting more work.

An edit must identify the same source and physical implementation in both
images. Literal substitutions require unique loads, including inside inline
expansions. A leaf body can also change its expressions, branches, calls and
locals if its surrounding declarations are unchanged. To reuse an existing
callback implementation, its original captured bindings and storage must
still correspond. Editing one body does not relax the checks on its siblings.

A replacement can read or write a backing field directly when both
generations link the source property to the same storage declaration.
The compiler carries that link into the initial PDB. It permits use of the
live value, not adding a field, changing its layout or replaying its
initializer. A call through an accessor needs its own method link.

The comparison starts at the last acknowledged image, never the last
attempted build. Within each paired document, compiler-certified scopes
supply fixed child positions. When a block grows or shrinks, the matcher
checks whether the original members have a unique ordered correspondence
inside that block. The selected FIR callee, formal argument, local read
and proven lexical bindings distinguish sites. A changed capture list is not
evidence that a callback belongs to another sibling. Literal values do not
disambiguate competing siblings. A syntax path is local to one snapshot.
All nested uses, generated roles and captured fields follow the selected
correspondence. An ambiguous or missing implementation cannot be patched.

When lowering materializes an inline argument as a closure, the input
region identifies its generated type across builds. This permits an
unchanged type to keep its live token even if another edit changes its
generated name. The link does not establish a replacement body or a
capture layout. Multiple materializations cannot share that identity.

For ordinary code this allows inserting or removing statements before a
retained lambda and editing multiple bodies in the same save. A retained
implementation keeps its live token even if its candidate row changes.
New subtrees can introduce lifted methods, closures and shared storage;
removed subtrees retire their definitions. The compiler checks the complete
physical diff and the host's capabilities before sending any part of it.
The grouped and debugger profiles can veto an otherwise valid mapping.

If a callback changes the source bindings or storage it captures, the next
generation receives fresh definitions. Every emitted construction or delegate
binding must reach a proven live creator. A compatible creator can be updated
in place; an incompatible creator is versioned too. Escaped instances keep
their original fields and the affected callback implementations they can still
reach. Compatible callbacks may share an implementation, and callbacks that
capture the same mutable local continue to share its cell. If a later save
changes a child still shared with an escaped creator, it is separated at
that save; the acknowledged session keeps the old reachability in force.

A generated singleton can receive a fresh, initially empty slot and read-only
property when the compiler links the field, getter and callback. No initializer
is replayed, and an unproved creator or capture requires restart before
applying the update. Removing code does not reclaim metadata: undoing a removal
allocates fresh runtime rows. The runtime must support the actual additions.

For a structural edit the compiler first looks for an unambiguous
correspondence of calls, arguments and nested declarations. A single
selected callee can occur at several sites: an equal name, label or
signature is not a way to tell those sites apart. Without a proven
correspondence, the compiler can replace a block inside a managed state
boundary. It discards the tentative matches for that block, including
its nested callbacks and statement locations. The owner must still
correspond and all physical changes must be expressible as a CLR delta.
Without either proof the edit requires a restart.

Under the grouped profile, even an unchanged branch can get a different
state key after an earlier edit. For a tail addition or removal, the compiler
compares the ordered integer constants introduced by plugins as direct call
arguments in the enclosing bodies. An append or removal can change a suffix;
a terminal handler change can introduce or remove an argument run between
retained arguments. The compiler uses these facts only to decide
whether positional state can be retained. They never select a declaration.

In a Compose development session the adapter supplies the Kotlin grouping
API. Before plugin lowering, the compiler brackets eligible composable
bodies with a replace group. The plugin still owns restart and skip logic.
Inline functions, explicit or read-only groups, non-Unit bodies and exits
that could bypass the closing call do not receive such a boundary.

When continuity is unclear, the code edit must still pass every CLR check.
The plan selects the corresponding live and candidate body and the exact
load of its group version. An in-place expansion uses the boundary of its
proven implementation. Without that evidence the edit cannot proceed.
A new version is emitted into that method, retained on later edits and
committed only after successful apply. No process-wide group key is used
for invalidation. The adapter schedules ordinary recomposition on each
registered dispatcher. Only instances executing the changed boundary see
a new version: Compose disposes their old content and creates fresh state,
without transferring slots by position. Saves queued before the next frame
can coalesce: the frame sees the latest version even after an undo.
Notification does not mean that the frame has rendered.

You can replace a direct argument such as
`onClick = existing` with `onClick = { count += 3 }` and undo it. The read
must refer to a value parameter or a non-delegated local, and the new
lambda must have a unique implementation with its original parameter
count. Both forms must select the same declaration and function-typed
parameter, without a generic substitution. Other argument edits must have
independent origins. Existing delegates aren't rewritten into new objects: the updated call constructs
the new handler when it runs again.

The writer relocates references and signatures into the live module, including
new reference rows and catch types. It can update the payload of an unambiguous
existing method or type attribute on a matched declaration. It does not infer a definition from a generated
name or token position. Changes to retained layouts, ambiguous captures or
unsupported edits anywhere in the module require restart. Active frames are
not remapped. Dispose the session when the module is replaced.

## Development-only watch and run

For the application workflow, see [Hot Reload](user/hot-reload.md).
The NuGet toolchain supplies the launcher, edit services, debugger frontend
and update agent. The `dotnet watch` launcher and the IDE entry point share
the same command checks and launch preparation. An IDE can request the launch directly:

```sh
dotnet restore App.ktproj
dotnet msbuild App.ktproj -t:DotKtGetHotReloadLaunch -p:Configuration=Debug \
    -p:TargetFramework=net10.0 -getTargetResult:DotKtGetHotReloadLaunch
```

For the CLI, the SDK declares the .NET SDK's
`RuntimeEnvironmentVariableSupport` project capability. During
`ComputeRunArguments`, only the launch items `DOTNET_WATCH=1` **and**
`DOTNET_MODIFIABLE_ASSEMBLIES=debug` select the development launcher.
These items describe the requested child process, not the environment of
the build. An ordinary run, a restart-only watcher and an SDK that does not
provide the items retain the project's normal launch. The SDK checks the
evaluated command before preparing any files: a wrapper, immutable launch
override, or unsupported compilation profile keeps its normal command and
arguments together and reports the reason. Editors request the evaluated launch
directly without simulating a watcher or parsing console output. The same
rejection fails the IDE query before preparing a launch.
The SDK registers its launch hook after package targets and
`Directory.Build.targets`. With explicit SDK imports, keep the final
`Sdk.targets` import after any targets and other imports. Otherwise the SDK
cannot see the final launch command, so both entry points decline Hot Reload.

The single returned item's identity is an absolute plan path. Use its
`WorkingDirectory`, `Arguments`, `Host` and `UpdateAgent` for a normal
development launch: `dotnet exec "<Host>" --sdk "<Identity>" "<UpdateAgent>"`
followed by the application arguments. An IDE can instead use the plan
with `CompilerSession` and own the edit session. A debugger owns its own
update protocol. Check `SupportsDebuggerEdits` before starting the process.
The plan's debugger eligibility check supplies either the `DebuggerHost` path
or `DebuggerEditUnsupportedReason`. This describes the project's capabilities;
the IDE must still supply a working debugger on a [supported host](user/debugging.md).
Only one updater can advance a module's generation.

The SDK binds debugger notification support to the selected adapter
and its single declared compiler plugin. The debugger host
sets `DOTNET_STARTUP_HOOKS` to that adapter alone, without the watch agent.
NetCoreDbg delivers the standard `MetadataUpdateHandler` notification; the
host must not replay it. The adapter queues work for the existing UI
dispatcher. Code can be applied at a stop, but the UI must resume to draw.
The debugger uses the shared edit plan's selected definitions, retained
source statements and live method tokens for the Portable PDB delta.
Unchanged bodies can get line-only moves without advancing their method
versions. Constructing a delegate in the enclosing method is not itself an
edit to the delegate target. The host checks every reported thread at the
stop, then confirms the delta and any retained breakpoint bindings before
acknowledging the shared generation.

The host decides **when** to request a change (save or an editor's Apply
action), not **which** edits are safe. As with Roslyn's
[`EmitDifference`](https://learn.microsoft.com/en-us/dotnet/api/microsoft.codeanalysis.compilation.emitdifference?view=roslyn-dotnet-4.2.0),
changes are relative to a baseline. DotKt's `EditSession` owns the Kotlin
edit policy and the last acknowledged generation. The update agent or
debugger applies the delta. The Compose adapter schedules a refresh after
application; the UI host owns registration, dispatch and disposal of its
recomposer. A failed refresh cannot roll back code that already ran.

Each evaluation stages a fresh launch under the target's intermediate
directory. SDK runs remove their automatic launch on exit; `dotnet clean`
removes leftover launches for the target. IDEs that request the launch
directly own its lifetime. Specify an absolute `DotKtCompilationPlanPath` in an empty
private directory to own its lifetime instead. The underlying
`DotKtWatchPrepare` runs the same SDK preparation as `DotKtWriteCompilationPlan`
and stages the runtime configuration, dependencies and copy-to-output files in
`run/` next to the plan. Preparation may build project references and refresh
the normal generated sources and reference caches under `obj`. It does not
compile or overwrite the normal application DLL, PDB or launch files.
Invoke the target on the application project, not a solution, and omit global
output-path overrides. SDK launches preserve the caller's working
directory; the standalone plan runner defaults to `run/`. Additional
arguments are forwarded to the child. Only the child gets the development
environment and startup hook. After it exits (or after Ctrl-C stops the watch
host), the private directory can be removed.
On Unix, use a short temporary directory such as `TMPDIR=/tmp` if the
runtime reports that its local update socket path is too long.

### Generation zero

For an unoptimized .NET 10 Debug application with portable symbols, the
ordinary inner build produces the implementation DLL and its matching
Portable PDB. MSBuild checks the same frontend and backend inputs and
completion stamps for launch as for build. Declare plugin-read files in
`@(CustomAdditionalCompileInputs)` in the project or a target running
before `KotlinCompile`. The SDK records both the declared inputs and the
ones present when compiling, so removing and restoring a file also
invalidates the build. There is no second watch output cache.

The launch plan identifies a current implementation in `InitialAssembly`.
The CLI and debugger capture the saved files with `includeSourceChecksums:
true` and call `CompilerSession.OpenInitialGeneration`. The session takes a
private copy, checks the PE CodeView identity against the PDB and compares
source bytes with the PDB Document checksums. A buildless plan, a changed
revision or a separately instrumented project graph still needs an initial
compilation. A mismatched DLL/PDB pair is an error.

After the update agent connects or the debugger confirms the loaded module,
the host calls `CompilerSession.StartPreparingReferences`. This schedules
the session's normal pinning and lowering reference snapshot once, without
starting a JVM, loading plugins or compiling unchanged sources. A save starts
the frontend immediately and joins that work only when lowering needs it.
Preparation does not accept an edit: the same plan, revision and publication
checks still apply. A failed preparation leaves initialization to the request
path; session shutdown cancels and drains outstanding work.

As in [Roslyn's initial baseline](https://github.com/dotnet/roslyn/blob/main/src/Features/Core/Portable/EditAndContinue/DebuggingSession.cs),
the module identity comes from the PE and the original definition rows
anchor [edit maps in Portable PDB](https://github.com/dotnet/roslyn/blob/main/src/Compilers/Core/Portable/PEWriter/MetadataWriter.PortablePdb.cs).
Unlike Roslyn, the host has no old Kotlin Compilation or resident source
model. DotKt-specific CustomDebugInformation therefore also records the
authored Kotlin edit model and its cross-definition links. The compiler
emits these records before assigning the deterministic PE/PDB identity.
The session owns edit policy and generation history; neither is debug data.

The SDK selects save triggers in `WatchSources` separately from the full
module in `Sources`. A `KotlinCompile` item with `Watch="false"` is still
compiled and checked for freshness before applying an update. The CLI
coalesces filesystem notifications, comparing watched contents on wakeup and
periodically to catch missed events. Set `DOTNET_USE_POLLING_FILE_WATCHER=1`
for filesystems without reliable notifications. The host never discovers
newly added files or reruns MSBuild
in the background. Fixed plan inputs are rechecked on builds and before an
update can be sent; changing the project graph, generator inputs, references,
runtime assets, or inputs not listed in the plan requires explicitly stopping
the host and preparing a fresh plan. A failed compilation or unsupported edit
leaves the running program and its last confirmed code intact. There is no
automatic restart, process attach, debugger frame remapping, or guarantee of UI
refresh. The host reports applied code separately from notification delivery.

With SDK-managed compiler arguments, watch reuses a healthy JVM across saves,
including with declared compiler plugins. Set
`<DotKtHotReloadIsolateCompilerPlugins>true</DotKtHotReloadIsolateCompilerPlugins>`
in the project if a plugin needs its own JVM per compilation. The SDK records
that decision in the plan for watch, debugger and service hosts. For a direct
watch invocation, `--no-reuse-compiler-plugins` **before** the plan can also
request isolation. The existing `--reuse-compiler-plugins` selects the default
behavior; it cannot override project isolation.
Opaque compiler arguments always require a fresh JVM. This setting controls
worker lifetime, not incremental compilation or ordinary builds.

### Optional two-project watch

Add `-p:DotKtWatchProjectReferences=true` when obtaining the launch to watch
one direct, copy-local Kotlin library alongside a .NET 10 Debug executable.
Use a leaf library without further project references. This mode excludes
friends, compiler plugins and the Compose adapter. The default watch still
treats referenced assemblies as fixed inputs.

On a library edit the host compiles the library first, projects the new
reference image in a private directory and rebuilds the entire consumer
against the new reference/runtime pair. This includes inline sites in
unchanged source when the expansion changes only constant loads in a
retained ordinary non-generic method. Constructors and lambdas that would
need new expansions require a restart. A changed default argument
requires restart; the host does not apply just the supported half of an edit.

The agent binds the two launched module instances once and validates all
deltas before applying any, library first. Each module advances only on a
change. A confirmed batch notifies once. Set `DOTKT_WATCH_VERBOSE=1`
to see both module generations in the watch log. This
is not atomic: running code can observe the interval between updates. If
the runtime fails partway through, the agent records the confirmed prefix,
marks the failed operation unknown and stops updating. Restart the app;
there is no rollback or automatic retry.

### Library-provided Hot Reload adapters

A library can register a development startup hook in `buildTransitive` with a
target that runs `BeforeTargets="DotKtCollectHotReloadAdapters"`. Both the SDK
run path and `DotKtGetHotReloadLaunch` collect registrations after resolving
references and plugins. An explicit `DotKtWatchAdapterTargets` imports a
provider instead; automatic providers should opt out when that property is set.
No registration is needed for ordinary Kotlin. Conflicting or incomplete
registrations disable automatic Hot Reload and fail an explicit launch request.
Kotlin symbols are resolved at first compilation, where the frontend reports
a missing or ambiguous declaration. A plugin without an adapter can still
use supported method-body updates, but cannot request a UI refresh.

The provider adds one `DotKtHotReloadAdapter` item pointing to its prebuilt
hook. Framework-specific decisions belong in the provider, not in the SDK:

- `CompilerPlugin` is the absolute path of an actual resolved plugin.
  `DebuggerNotifications=true` requires that exact plugin to be the only
  one for debugger edits. A hook alone grants neither debugger support
  nor permission to instrument bodies.
- For grouped edits, supply `ScopeAnnotation`, optional semicolon-separated
  `ExcludeAnnotations`, the top-level property `GroupReceiver`, its
  `GroupOwner` type and unambiguous member names `BeginGroup` and `EndGroup`.
  The frontend binds those declarations and inserts paired `(Int) -> Unit`
  and `() -> Unit` calls only in eligible bodies. The plugin still owns
  its transformation, and the library owns the meaning of these boundaries.
- Ordered edits also require `OrderedEditSource` (an absolute path in the
  compilation), `RegionFunction` and `ItemFunction` with one plugin and
  SDK-managed compiler arguments.
- Customize only `@(DotKtHotReloadPluginOption)`, the Debug profile copy of
  plugin options. These options apply to ordinary unoptimized .NET 10 Debug
  app builds even if symbols are disabled; the startup hook runs only on a
  development launch. Only a provider declaring its resolved `CompilerPlugin`
  can customize these options. List additional compiler inputs in
  `@(CustomAdditionalCompileInputs)` and launch files in `@(DotKtCompilationPlanInput)`.
  The plan pins the selected hook, plugins, response and ordered source.
  Set `UnsupportedReason` to decline a launch with a diagnostic.

### Optional development Compose refresh

The Compose Runtime package supplies its own hook, registration, and keyed
helper. Its hook is built against that Runtime, not compiled in the consuming
project. No independent runtime version is selected. Only a host implementing
the attachment contract below can request recomposition.

The adapter selects the same plugin options for the Debug build and every save.
It disables `OptimizeNonSkippingGroups` to keep generated lambda caches in
separate groups. A new group can still displace a later sibling. When a
handler changes its captures, even an unchanged caller may be remembering
the old delegate. The planner follows selected calls to the nearest linked
state boundary. A new callback with no predecessor does not by itself
invalidate the preceding content.
Trace markers are disabled so that line shifts don't change trace strings in
unrelated methods. Other plugin options are preserved.
Do not attach the hook separately to an ordinary build. The plan
pins the hook and its settings; only the watched app receives it. Editing a
handler can recreate its native control and move focus even when the enclosing
state survives. Undoing a subtree removal creates fresh local state. With
compiler plugins, structural edits require an adapter that establishes these
state boundaries. A generic watch plan cannot opt in merely by loading a hook.

A supporting **host** must opt in once per recomposer, on its dispatcher
before initial composition. The hook publishes this callback through
`AppContext`; the host needs only the framework and its own Compose runtime:

```csharp
var attach = AppContext.GetData("DotKt.Watch.Compose.Attach")
    as Func<Recomposer, Action<Action>, IDisposable>;
var registration = attach?.Invoke(recomposer, enqueue);
// At host shutdown, before disposing the recomposer:
registration?.Dispose();
```

The dispatcher callback must queue work (not run it inline), and throw on
rejection. No callback is present in a normal launch. Merely loading the hook
cannot connect a host that does not implement this contract. Applications do
not instrument individual composables, windows or dialogs. The adapter uses
the single Compose tooling observer slot. Attaching after initial composition
can miss the restart scopes of skipped children.

`Delivered` acknowledges invocation of metadata handlers. There may be no
live roots, or work may already be queued. It does not confirm a new dispatch
or a rendered frame. Queue rejection is a notification failure, not a rollback
of applied code. Other hosts are still notified. The offscreen probe checks
nested roots, state and node identity, effect keys, input and disposal.

`Grid` content can be edited directly; you do not need to register the
children or use the keyed-region option. Try inserting a row and a button
between two existing buttons, moving the new button and removing it.
If the content cannot be matched safely, its remembered values are created
again and old effects are disposed. Keep unrelated state outside that
scope. An ordinary Compose `key` groups content within a composition; it
does not identify a CLR method across builds or restore a destroyed scope.

For a smaller edit, extend the list of row sizes and append
a button at the end of its content block. The new button can capture the
existing counter or use its own new `remember`. Removing that tail and
adding it back creates **fresh** state for the new button, not a snapshot
of its previous count. Even after delivery, a host might not have rendered
the removal yet. Reusing the vacated position therefore requests recreation
of the affected scope. Inserting a `remember` before an existing one can
also recreate that scope. This is not slot migration. Losing the boundary
itself or changing an existing CLR class layout can require a restart.
Correct an unsupported edit or source error to resume from the last applied version.

The target checks the capabilities reported by its running CoreCLR before
applying the delta. An explicit pre-apply refusal with the exact last
generation leaves the session usable. If the agent cannot confirm what was
applied, watch stops; start a new session instead of replaying the update.

#### Edit a static list of keyed siblings

For a group of already declared children, set
`<DotKtComposeKeyedRegions>true</DotKtComposeKeyedRegions>` in the app
project. This includes the package's Kotlin helper in all builds, without
a dependency on the development hook.

```kotlin
import androidx.compose.runtime.Composable
import dotkt.compose.KeyedChild
import dotkt.compose.KeyedEditRegion

private object SummaryChild : KeyedChild {
    @Composable override fun Render() { Summary() }
}

private object DetailsChild : KeyedChild {
    @Composable override fun Render() { Details() }
}

@Composable
fun Panel() {
    Header()
    KeyedEditRegion {
        item("summary", SummaryChild)
        item("details", DetailsChild)
    }
    Footer()
}
```

The profile accepts layout-only saves in a file containing a region. Even a
literal or handler edit outside its registration block requires a restart
if it is in the same file. Put children in separate files if you want to edit
their bodies independently. Keep the region in a small, dedicated composable
if possible: even unchanged surrounding branches or `key` calls can produce
different parent group code when rows are added or removed, which requires a
restart.

A registration uses a simple literal string key and a directly referenced,
already declared top-level `KeyedChild` object. Use each key and object once
per region. The registration can be a trailing, parenthesized or named
lambda. If the compiler cannot verify a registration (for example, an
indirect argument or a delegated registration function), the normal app
can still run, but watch requires a restart on saves: the registration's
inputs may be defined in other files.

| Edit | State and lifetime |
| --- | --- |
| Insert, reorder or remove `item` statements in one existing keyed region | With unchanged parent code, existing keys retain their Compose state, handlers and effects. Inserted children are fresh. |
| Undo a removal | If the UI observed removal, the child was disposed and reappears fresh. If saves coalesced before recomposition, the same key and child can remain alive. A removed key cannot be assigned to a different child in that session. |
| Insert, reorder or remove unkeyed siblings or separate static `key` call sites | Not supported by this region contract. Unkeyed runtime state can follow positions, not logical children. |
| Edit registrations inside a retained nested host | Not verified by the live layout probe. Ordinary recomposition within an unchanged host is a separate operation. |
| Move a region or a child to another parent or nested host | Not supported. The adapter does not transfer nodes or state between parent groups. |
| Change a child capture or effect key along with the layout | Not supported by this layout edit. In ordinary Compose recomposition, a changed effect key disposes and restarts that effect; it does not by itself reset other remembered state. |

Moving or preserving focus and selection is outside this contract.
