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
  this path before building the separate hook.
