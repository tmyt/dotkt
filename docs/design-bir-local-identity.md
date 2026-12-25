# BIR local identity and migration (#2752)

**Decision, not a claim that the schema has migrated.** A use identifies a
declaration, even when the declaration has no name. A capture describes how
that binding crosses a body boundary. A CLR slot describes where it ended up.
These are three different questions. The method declaration ID answers none
of them.

## Contract

Use one opaque local key per **binding occurrence** in an executable graph.
On the wire this can be a dense ordinal relative to the enclosing self-contained
body (including nested bodies). Importing that graph allocates a fresh key space
in the current build. No module-global string, globally unique counter, source
position, or persisted build ID is needed. Traversal order may assign ordinals;
it never resolves a use. Use distinct types for local keys, callable selections,
call-plan bindings and control-flow targets.

- Bind parameters (including a materialized receiver), variables and synthetic
  temporaries, loop variables, catch parameters and lambda parameters. Keep the
  original parameter name for named arguments and metadata, and source names
  and scopes for debugging. A dedicated `this` operand stays dedicated.
- A read, assignment, local address or direct local byref operand carries just
  its selected key for binding. Keep independent expression facts such as a
  refined type; these do not identify the declaration. A use need not carry
  both a key and an outer depth. Call-plan references still use their own
  binding; the bound address expression, not the binding's spelling, identifies
  its source.
- A capture initializer is evaluated in the **enclosing** environment. In a
  lexically nested body a free use still selects the original declaration. At
  a boundary that introduces storage, bind the inner parameter or field to
  that initializer explicitly. The inner body then uses the inner binding or
  selected field. Keep the distinction between a value snapshot, a shared
  mutable cell and a borrowed location. Changes through an alias affect the
  original location, not every binding with a similar type. A managed pointer
  must not be retained in an escaping closure or across suspension.
- A standalone executable payload uses relative references to its own binders
  and explicit formal inputs (including receiver, captures and earlier
  parameters of a default). Instantiate those inputs from the selected call's
  evaluation plan. Do not export the compiling process's keys to public
  metadata, a side table or a new attribute. Persist the relationships in
  executable BIR only. Ordinary non-inline DLL callers need no local IDs.

Lexical traversal is sufficient for visibility, ordering, scope exit, free-use
analysis, and propagating type or view facts within a region. It is not a
second resolver. Initializers see the preceding environment; loop inputs are
outside the iteration binding, catch variables belong to their handler,
closure arguments precede its formals, and a transparent composite continues
in its containing region. Constructor prologue bindings reach delegation and
the body. An immutable environment can retain outer keys even when shadowed.
Keep debug ranges independent of semantic ownership.

## Transformations

| Change | Required action |
|---|---|
| Inspect, annotate, or replace one occurrence without keeping a second instance | Retain the binder and its uses. A detached analysis copy need not allocate new identities. |
| Instantiate an inline body, omitted argument, lambda or genuinely duplicated region | Allocate one fresh key per owned binder for **this instance**, then rewrite all owned uses with that map. Include nested references to copied parents. Bind formals to already evaluated arguments, preserving aliases and order. Leave free keys outside the copy alone. |
| Relocate a single body, hoist a local function, outline or resume | Preserve internal bindings for a move; turn every crossing edge into an explicit input, shared location, field or result. A different physical frame needs its own slots. A fresh helper formal is not the original variable. |
| Create an implementation temporary, spill or bridge | Allocate the binder at construction and pass its handle to every use. A state field is selected by declaration, not by a transformed local name. |
| Compare equivalent generated copies | Compare bound uses modulo a consistent binder renaming. Free inputs, selected declarations and capture relationships remain exact. Never unify instances just because their bodies compare equal. |

A loop's iterations do not clone the source graph. If alternatives share the
same source declaration, emit it once and reference it from both, or instantiate
independent graphs consistently. Do not assign fresh **callable** IDs merely
to hide duplicate emission. Local functions keep their own call/reference
identity; if the function itself is cloned, relink recursion and references as
a group, independently of the captured locations.

Before duplicating or dropping an inline literal, keep any local callable
selected from outside that literal in the closest retained executable region.
Move the selected declaration and its needed local callable dependencies, not
any initializer or call. An executable payload and its carried lifts form one
graph for this decision.

## Inventory and cutover order

This is an order for changing the boundaries, not an invitation to ship a
reader that tries both formats. Start with construction and copy primitives
and keep the producer/consumer wire switch atomic. While preparing a migration,
a lexical pass can still reason about the current graph using its existing
regions; do not infer missing links for an already detached or imported body.

1. **Establish the binding vocabulary.** In kotc's `BirEmitter.kt`,
   `localSlotName` currently keys on IR declaration identity but emits strings;
   ordinary parameters can retain source spellings. Bind at projection of the
   IR symbol and declaration **instance**, not by caching only the symbol when
   the same expression is emitted twice. Switch `BirEmitterStatements`,
   `Expressions`, `ControlFlow`, `Calls`, `Inline` and `Lifts` together with
   the generated declaration/use schema and both codecs. Replace
   `captureLocalName` substitutions with explicit operands. Use existing call
   plans for default inputs, not a second order of evaluation.
2. **Provide one instantiation operation in bir2cir.** Route inline hygiene,
   argument substitution, materialization, prepared defaults, nested lambda
   and local function copies through the owned/free rule above. Cover
   `ExecutableBirCodec` and `MaterializedBirPayload` together with producers
   of executable payloads. Separate cloning for inspection from instantiation
   for execution. Migrate `DeclarationSelectionCustody.Equivalent` to bound-key
   comparison; remove its string normalization. Delete prefix-based inline
   provenance checks; pass facts from the creating operation.
3. **Switch storage and analysis as a unit per body.** Use the same keys in
   `SourceGraphRewrite.VisitChildren` and `LocalWrites`, `BirGraphStaticType`,
   collection and foreign-star view tracking, generic representation passes,
   and the factories that generate helpers and bridges. Preserve lexical
   visitors and address-flow edges: the fact that two keys differ does not
   prove their storage disjoint. `LocalFunctionLowering` (locations, frames,
   hoisting), closure conversion and byref rewrites consume the selected
   capture, including writes through a call-plan address. Drop name-indexed
   fact maps, implicit capture reads and re-resolution by outer flags.
4. **Carry the same bindings through control flow.** Key
   `SuspendOperandPlan`, `SuspendLiveness`, lambda conversion, spills and
   resume rewrites by declaration. Model handler entry and per-iteration
   bindings, including locals read only in a deferred capture. Keep
   `SourceScopeBinding` for debug ranges, not for reconstructing uses.
5. **Finish at the physical boundary.** bir2cir assigns an unambiguous
   per-method operand (argument ordinal or local slot key) before typed CIR
   projection. This includes loop and catch declarations, addresses and direct
   byref loads/stores. ilemit's `Emitter.Bodies`, `Statements` and
   `Expressions` consume that operand; remove local/argument lookup by name
   and keep PDB display names separate. Do not turn BIR keys into CLR local
   indices: slot allocation may change when temporaries are introduced.

Land preparatory producer-local refactors independently only if they still
emit the one current contract. At cutover update generated models, fixtures
and live consumers together, removing the superseded name fields wherever
they are not display data. Audit all creators of local reads/writes, direct
byref operands, implicit capture initializers and binders, not only visitors
of `BirLocal`. No legacy decoding branch or tests for manually broken input.

## Migration controls and 0.9.43 triage

Use [#2635](https://github.com/tmyt/dotkt/issues/2635) as a positive control,
not as evidence that every lowering still has that bug. #2751 already scopes
the collection analysis. The single-file counter must produce `count 0`;
a library's `log` must not be the caller's `own` (`n1`, `a`). Two copies of
the same inline lambda must select different closed views (`text string-view`,
`number 42`); two instantiations of a default must not share the star-view
fact (`7`, `a`). In each case the binder belongs to the copy, not the template.
A captured write invalidates the selected outer location, including through
a borrowed parameter; a write to a shadow or an unrelated body does not.
Keep the existing `SourceGraphRewrite.LocalWritesSelfTest` and
`CollectionHelperBinding.SourceContextSelfTest` behavioral cases when
switching their construction syntax. Test real imports with separate source
roots so the consuming project cannot compile the library sources itself.

| Reports | First distinction to check before grouping fixes |
|---|---|
| #2747 | Duplicate **local function** declaration in loop alternatives. Inspect emission and hoisting, not just variable references. |
| #2737, #2738 | An outer parameter in an adapted reference versus a handler variable used by a suspend lambda. Trace each capture edge up to its first missing input. These are different frame transitions. |
| #2726 | Follow the shared mutable cell, reads and writes. A bad cast may be a storage representation error even if every use selects the correct local. |
| #2668, #2734, #2735, #2736, #2742 | Keep type-parameter owners and actual call operands separate from local keys. Check class versus method frames and captured expressions across splicing and DLL boundaries. |
| #2740, #2741, #2743, #2744 | Check suspension in an initializer, lifted object ownership, loop control targets, and compound-access selection respectively. A temporary in a failing example is not evidence of a binding collision. |

For each fix inspect the declaration/use pair in the producer and the first
rewrite that changes it. Check an adjacent non-failing case and actual output
(or selected target and side-effect counts). A successful build alone cannot
detect a lost write or a call through the wrong view. Migrate only the
boundary implicated by evidence; do not make all of these reports depend on
a pipeline-wide schema switch.
