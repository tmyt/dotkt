# Categorized NUnit compiler tests

The compiler behavior tests are grouped by the contract they exercise:

- `basic/` — Kotlin language and standard-library behavior with no CLR-specific dependency.
- `interop/` — BCL, C# producer, PackageReference, delegate, event, by-ref, and other CLR interop behavior.
- `coroutines/` — suspend lowering, continuations, coroutine context, sequences, and Task/ValueTask bridges.
- `roundtrip/` — emitted Kotlin metadata consumed by another Kotlin or C# project through a real project reference.
- `support/` — shared test-only projects, currently the coroutine driver used by coroutine and interop fixtures.
- [`ir/`](ir/README.md) — emitted IR schema and sanity checks, and synthetic lowering tests.
- [`msbuild/`](msbuild/README.md) — stateful builds and other process-boundary tests.
- [`packaged-sdk/`](packaged-sdk/README.md) — isolated NuGet restore, templates, and packaged SDK scenarios.
- `special/` — valid compiler tests whose required build shape does not fit an NUnit method (for example a
  greater-than-16-parameter delegate assembly-shape check).

Name fixtures for the feature under test. See the [NUnit test architecture](../docs/design-nunit-test-harness.md)
for fixture design, shared compilation graphs, and when to use a process-boundary test.

`run-nunit-tests.sh` builds the selected projects against the locally packed SDK, runs `dotnet test`, and
IL-verifies the DotKt-emitted test and producer assemblies. A build, test, or test discovery failure (including a
zero-test TRX), or an ILVerify finding outside the baseline, fails the gate. The runner defaults to all suites;
CI splits them into `core` and `roundtrip` shards and combines their outputs for the final corpus checks.

The build records its actual BIR/CIR paths, including transitive producers, and publishes
`build/nunit-ir-corpus.list` only after the whole NUnit/ILVerify cohort succeeds. Schema and sanity use that list
plus the reference stdlib, not other obj configurations or developer outputs. Run `make verify-nunit` before
their default corpus gates; pass explicit paths/globs to `tests/ir/run-{schema,sanity}.sh` for a focused check.

```bash
make pack
bash tests/run-nunit-tests.sh
```

`make verify-nunit` packs the current SDK and invokes the NUnit runner in a local run. `make verify-tests` adds
the isolated negative compilation lane, and `make verify-test-corpus` runs schema and sanity over
the freshly emitted NUnit corpus. `nuget.config` uses an isolated cache and the local
`build/nuget-feed`, so a same-version repack cannot be masked by a previously extracted package.

`run-ilverify.sh` keeps real runtime-safe compiler defects in the machine-readable `ILVERIFY_XFAIL` baseline and
intentional ECMA-335 unverifiability in `ILVERIFY_UNVERIFIABLE`. The latter accepts only ILVerify's
`[Unverifiable]` finding kind, so its method keys cannot mask another verification error. Both baselines are keyed to
the narrowest emitted type or fixture method possible, require a reason, and turn a newly clean result into a red
dead-key verdict until it is pruned.
