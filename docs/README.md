# Documentation

The documentation tree contains current user guidance, normative contracts, and active design records. Completed plans, point-in-time reviews, and superseded audits live in Git history instead of the working tree.

## Start here

| Document | Audience |
|---|---|
| [user/getting-started.md](user/getting-started.md) | Install the SDK, create a project, build, and run it |
| [user/targeting.md](user/targeting.md) | Choose a target framework or build for several |
| [user/debugging.md](user/debugging.md) | Debug Kotlin with Portable PDBs and a .NET debugger |
| [user/libraries.md](user/libraries.md) | Build, pack and consume a library across .NET targets |
| [user/editor-integration.md](user/editor-integration.md) | Query the compiler classpath from an editor |
| [user/using-dotnet-from-kotlin.md](user/using-dotnet-from-kotlin.md) | Call .NET APIs, events, delegates, and by-reference parameters |
| [user/kotlin-on-clr-differences.md](user/kotlin-on-clr-differences.md) | Understand the most visible differences from Kotlin/JVM |
| [user/supported-features.md](user/supported-features.md) | Scan supported and not-yet-supported features |

## Canonical references

| Document | Role |
|---|---|
| [architecture.md](architecture.md) | Compiler layers, artifact split, and binding invariants |
| [dotkt-semantics.md](dotkt-semantics.md) | Complete Kotlin-to-CLR behavior and deliberate deviations |
| [bir-cir-spec.md](bir-cir-spec.md) | Normative BIR/CIR serialization contract |
| [bir-cir.schema.json](bir-cir.schema.json) | Machine-readable BIR/CIR schema |
| [design-compiler-modes.md](design-compiler-modes.md) | Metadata, runtime, and application build modes |
| [coroutine-abi.md](coroutine-abi.md) | Public `suspend` to `Task<T>` ABI |
| [bir2cir-phase-contracts.md](bir2cir-phase-contracts.md) | Admission and normalization of materialized executable graphs |
| [application-manifest.md](application-manifest.md) | Windows application manifest configuration and incremental behavior |

## Current design records

These documents describe current implementation decisions or approved work that has not yet been superseded:

- [design-charsequence-clr-string.md](design-charsequence-clr-string.md)
- [design-clr-collection-binding.md](design-clr-collection-binding.md)
- [design-clr-event-model.md](design-clr-event-model.md)
- [design-clr-property-model.md](design-clr-property-model.md)
- [design-coroutine-cold-core-task-bridge.md](design-coroutine-cold-core-task-bridge.md)
- [design-dll2klib.md](design-dll2klib.md)
- [design-function-value-representation.md](design-function-value-representation.md)
- [design-kotlin-metadata-attributes.md](design-kotlin-metadata-attributes.md)
- [design-primitive-dual-representation.md](design-primitive-dual-representation.md)
- [design-ktproj-mpp.md](design-ktproj-mpp.md)
- [design-nunit-test-harness.md](design-nunit-test-harness.md)
- [design-stdlib-compilation.md](design-stdlib-compilation.md)
- [design-stdlib-binding-input.md](design-stdlib-binding-input.md)
- [design-target-reference-emission.md](design-target-reference-emission.md) — target references, runtime capabilities and emission

The following design notes describe proposed contracts, not guarantees of
the current schema:

- [Local binding identity](design-bir-local-identity.md)
- [Projected generic constraints](design-projected-generic-constraints.md)

## Maintainer guide

- [Building DotKt from source](building-from-source.md)
- [agent-workflow.md](agent-workflow.md) — task, review, validation, merge, cleanup, and release runbook
- [kotlin-frontend-bump-playbook.md](kotlin-frontend-bump-playbook.md)

## Maintenance policy

- GitHub Issues is the only source of truth for bugs and remaining tasks.
- Update canonical references when behavior or architecture changes.
- Delete completed work plans, reviews, generated snapshots, and superseded designs; Git preserves their history.
- Do not create a new archive directory.
