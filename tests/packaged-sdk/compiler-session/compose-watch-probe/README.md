# Offscreen Compose watch probe

Run with a NuGet configuration that contains a compatible DotKtX Compose
runtime and its dependencies. Pass the runtime version and, if different from
the repository SDK default, the matching DotKt toolchain version. Use a fresh
output directory outside the probe project:

```sh
bash run.sh <Compose-runtime-version> <NuGet.Config> <output-directory> [DotKt-toolchain-version]
```

This is an explicit development probe, not part of the generic packaged SDK
gate. It has no hard-coded Compose version, local package feed, or machine path.
It uses real .NET startup and metadata handlers, Compose recomposers, and an
offscreen applier. It also prepares a separate watch plan and verifies that
the selected adapter, its private response file and the compiler's arguments
agree. The fixture changes non-snapshot values to simulate updated
render bodies; it does not generate a .NET edit or open a window. Each
recomposer has a distinct queue, drained on the offscreen owner thread.

- Early registration refreshes two recomposers and a nested composition
  while preserving state, render nodes and effect keys. The fixture calls the
  live click handler and checks disposal, dispatcher rejection, and coalescing.
- Late registration checks that observing an existing composition does not
  replace its state or nodes. Already skipped child scopes can remain stale.
- Starting without the optional hook must not observe or refresh Compose.
  The host neither references nor ships the adapter. The probe exercises
  this path before loading the packaged hook.

## Live offscreen acceptance

`run-live.sh` is a separate, opt-in Linux test of actual Kotlin saves through
the SDK's `DotKtGetHotReloadLaunch` target. It launches the packaged watch CLI
and update agent from that result and loads the prebuilt adapter from the
selected Compose Runtime package. It requires local Unix socket IPC, an offline NuGet configuration
for dependencies, and the SDK and toolchain freshly packed from the same
checkout and installed in a local seed cache. From this directory:

```sh
bash run-live.sh /path/to/offline/NuGet.Config /path/to/seed-cache /path/to/new-output <Compose-runtime-version>
```

The last path must not exist or be inside the seed cache. The test copies
only the DotKt packages for the checkout's SDK pin, not the entire global
NuGet cache. Use a Compose Runtime package with a `buildTransitive` adapter
registration. The test keeps its sources,
build outputs, and `watch.log` in that path. No window is opened and the
lower-level `run.sh` probe is unchanged.

Set `DOTKT_COMPOSE_CACHE_PROBE=1` to run the generated-cache fixture with
the SDK's grouped edit profile. It applies actual deltas to an existing
compiler-generated singleton, checks that old cache instances stay intact,
and verifies that removing and re-adding the callback allocates fresh storage.
This mode tests the cache directly without starting the watch CLI.

For the [debugger-owned path](../../../../docs/user/debugging.md#opt-in-editing-under-netcoredbg-development-cli),
set `DOTKT_COMPOSE_NETCOREDBG` to the absolute path to the supported
NetCoreDbg executable for the same command. This selects a separate
fixture and runs only the packaged debugger host, with no watch agent.
It stops between frames, clicks once, and rejects a compilation error
without scheduling work. It then edits an inactive renderer, appends a
stateful button, and edits the new callback in the next generation.
Each accepted update queues one refresh. The existing button keeps its
node and remembered state; the new button renders with the updated handler.
The MI trace is in `debugger-mi.log` in the output directory.

The app reports the rendered values and real state identities of two
offscreen buttons and lets the test invoke their current handlers. The CLI
must apply a terminal variable-to-lambda click replacement, then replace
that same final button with one that uses a new local remembered counter.
There must still be two buttons: the new one responds to its own click,
and undo brings back the original right state and value. The CLI recreates the affected panel
when a replacement would shift later groups, and reports its source line.
The probe inserts a same-type slot before occupied slots and changes the
effect key in a second save before dispatch. The first frame must start
only the final effect. Changing its key again and undoing the insertion
must dispose each old effect once. An outside sibling and a second host
keep their own remembered objects by reference.

A subsequent save changes a click handler and a literal in its composable
content while appending a conditional row. Both handlers remain callable;
undo keeps the retained states. When a syntax edit has no proven child
correspondence, the panel is recreated. Its new control must use the new
state and handler, including after undo. A final edit changes a conditional
group's position and must recreate its enclosing panel instead of moving
old state into new slots.

## Opt-in ordinary layout acceptance

Run `DOTKT_COMPOSE_LAYOUT_PROBE=1 bash run-live.sh <config> <seed> <output> <Compose-runtime-version>`
with the same paths as the live probe. Edit a normal Grid content lambda,
without a keyed-region registration. The host reads the applied row sizes,
spacing and cell positions after each frame. It checks state and node
identity, captures, conditional effects, consecutive saves before a frame,
and recovery after a source error or unsupported type change. The outside
counter, its node and its value 42 must survive in the same process.

## Opt-in keyed-region acceptance

Run the same fixture with `DOTKT_COMPOSE_KEYED_PROBE=1` to exercise explicit
static sibling layout edits. The script sets `DotKtComposeKeyedRegions=true`
so the Runtime package includes its Kotlin helper and supplies the ordered
edit contract to the SDK.

```sh
DOTKT_COMPOSE_KEYED_PROBE=1 bash run-live.sh /path/to/offline/NuGet.Config /path/to/seed-cache /path/to/new-output <Compose-runtime-version>
```

The probe inserts, reorders and removes registrations between retained
siblings, undoes the changes, checks referential state and node identity,
invokes live handlers, and checks effect lifetimes. A removed child is
fresh when its removal has already been observed and it is reintroduced.
It also rejects key reassignment (including a previously removed key),
duplicate keys, rekeying, a captured registration, unkeyed edits outside
the region, and a different parent. Between two undrained updates it checks
the retired key even though Compose has not observed the removal. The
same-package `Pair` collision must not change the helper's keys.

Set `DOTKT_COMPOSE_KEYED_SYNTAX` separately to `parenthesized`, `named`
(a qualified call), or `indirect` to check the argument forms. The direct
lambda cases reject a duplicate key and still allow an isolated insertion
and undo. The indirect case rejects editing an unproved registration in
another file.
