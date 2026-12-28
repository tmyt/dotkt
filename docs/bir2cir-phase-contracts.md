# bir2cir materialization contracts

bir2cir may receive executable BIR from the source file, deserialize it from a metadata carrier, or synthesize it
after the main per-file lowering has started. A graph is normalized at the boundary that admits it; a later phase
must not repair the containing file by repeating an idempotent whole-tree pass.

## State ownership

Keep declaration changes separate from borrowed facts. A producer that
introduces or replaces a declaration publishes the change to the physical
view before subsequent phases consume it.

- `ReferenceMetadataIndex.Snapshot` owns the target, the scanned declaration
  facts, the decoded reference signatures and the `ReferenceMetadataUniverse`.
  Ingestion uses a temporary metadata context; the universe owns the lazy
  query contexts and their fixed-input type lookups, including nullable and
  root-array lookups. Borrowed reflection handles must not escape that
  universe. A one-shot index owns its snapshot; a
  [hosted session](bir-cir-spec.md#hosting-bir2cir) owns it until disposal.
  Replace the session if references, images, sidecars, the target or options
  change.
- Native and link signature reads share decoded templates by path, MVID and
  token without retaining open PE or reflection handles. When a snapshot
  is shared, each module's reader copies mutable signature trees on first
  use. The snapshot also retains successful reads of stdlib definition keys
  and reference/runtime token maps; a failed read can be retried.
  `ReferenceExecutablePayloads` supplies independent copies of imported
  bodies by declaration identity, not mutable templates.
- Each lowering creates a module-local `ReferenceMetadataIndex` for local
  declaration precedence, carrier bindings, source-dependent queries,
  selected members and constructed types. Physical member and await caches
  end with that call, on success or failure. New state is module-local by
  default: only fixed-input facts that cannot retain source graphs or expose
  shared mutable results belong in a snapshot. Hosting does not change
  the global lowering lock or its non-reentrancy rule.
- Referenced operand binding consumes the selected declaration identity (or
  native key) and requires a complete current call descriptor. Only Kotlin
  declaration-identity binding checks that its slot count matches the MethodDef.
  Representation lowering may replace types without changing their count.
  The first binding pass follows plain descriptor completion and nullable
  witness finalization. A named cold call completes the witness vector before
  appending its continuation slot; a delegate carries the target's parameter
  slots, not its invocation operands. Later binding passes admit calls authored
  during physical lowering, using the descriptors supplied by their producers.
  None of these descriptors can choose another overload: linkage and physical
  argument/result conversion use the selected declaration's signature.
- `SuspendModuleContext` owns coroutine lowering state through the cold
  and lambda phases. The restricted-suspension decision belongs to the
  suspend literal's receiver declaration and its supertypes, not to a
  captured receiver or a helper generated for an inline argument.

## Capability entries

| Producer / transition | Newly invalid capability | Admission path before publication |
|---|---|---|
| Source BIR | Kotlin `Any` slot names are not CLR slot names | `ObjectSlotRename` at module entry, before source helper recognition |
| `InlineSplice`, `DefaultArgSplice` / `KotlinBody` | The deserialized raw payload has not entered representation lowering | `MaterializedBirPayload.Normalize` before inspection, substitution, or re-hoisting |
| `ClrEventSubscriptionBinding` | New fixed receiver/handler slots and a new closure ingredient graph | exact non-overlapping typed roots through `FunctionValueRepresentation`, `NullableTvErasureCallRealign.ApplyMaterialized`, `ClosureSynthesis.ApplyMaterialized`, then target-slot alignment; explicitly admit appended physical types into the continuing declaration vector |
| `LogicalText` | Original values in ordinary object slots, nominal contracts for dispatch | Consumes the selected operation, evaluates operands once and branches to nominal or native implementation |
| interface/collection/comparable and suspend synthesizers | New receiver-relative call result and possible `Nothing` value position | `MaterializedExecutable.Normalize` before appending the executable graph |
| `InheritedMemberOwnerBinding` | Rebinding may make a constructed declaring-owner frame available | `ConstructedMemberReturnSubstitution.ApplyCall` on the same visited call |
| Initial typed `DelegateTargetSlotAlignment` | Existing target declaration slots moved to the delegate's erased shape | typed `ApplyAfterDelegateSlotAlignment` re-enters source-use flow only when a slot moved, retaining the same per-file declaration view |
| Late materialized `DelegateTargetSlotAlignment` | A newly materialized target's declaration slots moved | typed per-owner `ApplyAfterDelegateSlotAlignment`, only for newly appended owners and only when a slot moved |
| `MemberCallSubstitution` referenced-owner attribution | A referenced declaration becomes resolvable for nullable-Tv use realignment | `ApplyAfterReferencedOwnerBinding`; this is a distinct owner-capability transition |

The initial `ConstructedMemberReturnSubstitution` remains module-wide because suspend lowering must receive every
already-materialized call with its receiver-relative result closed. Later bridge construction and inherited-owner
binding discharge that capability locally, so there is no second module repair walk. Module-wide declaration and
supertype indexes remain module-wide analyses; this rule concerns normalization of newly created executable nodes,
not facts that inherently require the complete emission unit.

`FBoundStarProjectionErasure` constructs forwarding bodies immediately before that initial constructed-result
admission point, so those calls deliberately join the one module entry. Its forwarding call and bridge declaration
carry the same result type and introduce no differently typed value position; in particular a `Nothing` result is
already the method's own terminating contract rather than a value that can enter a merge, local, or foreign return
slot. It therefore has no separate `NothingValueTermination` construction obligation.

## Producer rule

A phase that clones or constructs executable nodes must do one of the following before a consumer relies on them:

1. return the exact materialized roots to the caller and name the capability entry they require; or
2. invoke the relevant construction-boundary contract before appending the node.

Do not add a second file/module invocation of a normalizer merely because it is idempotent. If a transformation
changes an existing declaration capability rather than creating nodes, expose that transition as a separately named
entry, gate it on an actual change, and document why a scoped work item is not sufficient.
