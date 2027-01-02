# Documentation

Start with the user guides for building applications, or the canonical references for compiler behavior.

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
| [coroutine-abi.md](coroutine-abi.md) | Public `suspend` to `Task` or `Task<T>` ABI |
| [bir2cir-phase-contracts.md](bir2cir-phase-contracts.md) | Admission and normalization of materialized executable graphs |
| [application-manifest.md](application-manifest.md) | Windows application manifest configuration and incremental behavior |

## Binary compatibility

DotKt 0.10.0 stable establishes ABI V1. See the
[library upgrade rules](user/libraries.md#binary-compatibility) for importing
older DLLs and the [release criteria](design-binary-compatibility.md) for
preserving compiled clients and implementations.

## Current design records

These records explain implementation choices behind the current contracts:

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
- [Projected generic constraints](design-projected-generic-constraints.md)
- [design-stdlib-compilation.md](design-stdlib-compilation.md)
- [design-stdlib-binding-input.md](design-stdlib-binding-input.md)
- [design-target-reference-emission.md](design-target-reference-emission.md) — target references, runtime capabilities and emission

## Maintainer guide

- [Building DotKt from source](building-from-source.md)
- [agent-workflow.md](agent-workflow.md) — task, review, validation, merge, cleanup, and release runbook
- [kotlin-frontend-bump-playbook.md](kotlin-frontend-bump-playbook.md)

## Maintenance policy

- Keep current behavior, supported limits and the reasons for design choices in the owning reference.
- When a migration lands, integrate the decisions still needed to understand the implementation and remove the plan.
- Delete completed investigations, audits and work logs. Git preserves their history; do not keep an archive here.
- Track unimplemented plans and bugs in [GitHub Issues](https://github.com/tmyt/dotkt/issues), not in a parallel backlog in the documentation.
