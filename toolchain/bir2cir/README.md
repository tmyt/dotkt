# bir2cir source map

[`Program.cs`](Program.cs) orchestrates lowering. The directory layout groups code by responsibility,
not execution order; see the [phase contracts](../../docs/bir2cir-phase-contracts.md) for ordering
and ownership.

| Directory | Responsibility |
| --- | --- |
| Pipeline | Declaration custody, inventories and explicit producer/consumer coordination |
| IR | Owning BIR/model/codec/frozen type infrastructure and physical CIR projection |
| IR/Generated | Generated BIR models, codecs, and CIR projection code; regenerate with [`scripts/generate-ir-model.py`](../../scripts/generate-ir-model.py) |
| Metadata | Reference catalogs/readers, roundtrip declaration facts, attributes and payload carriers |
| Binding/Clr | Selected CLR members, local/external physical calls and static-owner bindings |
| Binding/Identity | Declaration/slot signatures, names and exact identity consumers |
| Binding/Interop | Native/interface/event/reference-boundary binding families |
| Binding/Properties | Backing fields, properties, accessors, and lateinit |
| Lowering/Generics | Generics, nullability, carriers, frames, and witnesses |
| Lowering/Values | Representation and scalar/value lowering |
| Lowering/Collections | Arrays, collections, iterators, maps, and ranges |
| Lowering/Coroutines | Suspend calls, continuations, and state machines |
| Lowering/Closures | Closures, inlining, default arguments, and delegates |
| Lowering/ControlFlow | Exceptions, transfers, termination, and preconditions |
| Lowering/Declarations | Declaration visibility, placement, enums, and member finishing |

Self-tests are compiled into bir2cir; look in the owning family's or category's `Tests/` directory or
for a `SelfTest` method alongside the implementation. The shared CIR model, signature types, and codecs
from `bir-common` and `cir-common` compile into [`DotKt.Ir`](../ir/DotKt.Ir.csproj). Each tool's project
links the additional sources it uses from those directories and `ref-common`.
