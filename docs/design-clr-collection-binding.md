# CLR collection binding

Status: implemented design record. This document records the collection identities and iterator boundary that remain part of the current architecture.

## Public type mapping

| Kotlin type | CLR operational interface |
|---|---|
| `Iterable<T>` | `IEnumerable<T>` |
| `Collection<T>` | `IReadOnlyCollection<T>` |
| `MutableCollection<T>` | `ICollection<T>` |
| `List<T>` | `IReadOnlyList<T>` |
| `MutableList<T>` | `IList<T>` |
| `Set<T>` | `IReadOnlyCollection<T>` plus Kotlin Set identity |
| `MutableSet<T>` | `ICollection<T>` plus Kotlin MutableSet identity |
| `Map<K,V>` | `IDictionary<K,V>` plus Kotlin read-only map behavior |
| `MutableMap<K,V>` | `IDictionary<K,V>` |

These are exact declaration, implementation and native interop interfaces. Ordinary Kotlin collection-interface
values use `object`, retaining their Kotlin source types in metadata, so unchecked casts do not demand a different
invariant CLR construction. This includes invariant mutable interfaces as well as declaration-variant aliases.
Kotlin `ArrayList` ordinary value slots also retain an opaque reference: the same closed Kotlin list type can
carry different native list constructions. Allocations and signatures belonging to CLR declarations remain
exact. At a Kotlin call the selected class method uses the exact closed receiver when it matches, or the
selected method definition on the actual receiver otherwise; an unrelated interface slot is not substituted.
Factories return ordinary BCL implementations;
widening passes the same reference without requiring CLR variance between value-element instantiations.
The mapping is declared by stdlib `@ClrTypeAlias` and `@ClrIntrinsic` metadata and applied by bir2cir; kotc does not hard-code it.

Emitted Kotlin Set implementations carry the nominal Kotlin Set classifier; foreign Sets are recognized through
their actual `IReadOnlySet<T>` / `ISet<T>` interfaces. A shared Collection storage interface alone does not identify
a Set, and an unrelated List implemented by the same object does not supply that Set's Count or enumeration.

### Static operation views

For projected Count, List reads and single-element List mutations, bir2cir selects an
operation contract with the source helper, native slot, required query and
Kotlin result slot. The helper's declaration ID carries that operation through
inline and default bodies. Late specialization uses the build's mapping from
those selected IDs to contracts, not a call's current spelling. The preference
and family remain actual operands. Binding replaces the ID with the physical
operand; no additional DLL marker is used.

The storage type does not select the operation. For an inherited call, distinguish the selected public
declaration from the static receiver view. A Kotlin interface extending an aliased interface need not
declare a method or own a native view. In that case bir2cir uses the selected edge's declaration and
constructed interface together, before projecting the receiver to a carrier. The selected declaration
can itself redeclare an operation whose CLR mapping comes from a parent. Do not search the carrier for
a method of the same name. A receiver with its own alias keeps its static view; a call selecting an
authored override keeps that body. Neither decision permits bypassing virtual dispatch.

Opaque values retain the raw reference, not a dynamically remembered originating view. Each operation selects
from its static Kotlin view: a matching implemented closed preference wins, otherwise exactly one eligible actual
family is required. A star supplies no closed preference. Merely transporting an ambiguous value does not open
its family; null passes through unchanged.

For a top-level stdlib extension declared on `Collection<*>` (including a property getter),
the call binds the operation view **before** widening to the extension receiver. The selected
Kotlin declaration and the caller's instantiated Collection view are explicit BIR facts.
`bir2cir` passes the same closed Count preference as for direct access, or null for a
star-origin call, in a trailing hidden argument. Only operations on that extension receiver
binding can use the argument. Callable references bind the view at reference creation;
inline bodies carry it through type substitution. Ordinary user parameters declared
`Collection<*>` remain star views. Neither the object nor a subsequent cast records a preference.

Direct Set Count, queries and iteration select the same actual Set family and its Collection/Enumerable parents,
excluding unrelated List and raw enumeration. The preferred element can match a read-only or mutable Set root;
mutable-only Sets remain readable, and Kotlin-authored default-member overrides remain authoritative. Widening
to Collection or Iterable deliberately drops the originating Set family: the operation uses that wider static
view and can therefore be ambiguous even when the Set operation was unique. The same object entering the same
static parameter has the same behavior regardless of its earlier casts or generic storage. No collection adapter,
per-object provenance registry or identity normalization participates in this policy.

Ordinary invariant mutable operations test for their exact eligible native view and call the selected CLR member
directly when it exists. The same runtime selector verifies eligibility, including dictionary-storage exclusions;
its immutable type/view decisions use weak keys, not collection-instance history. A missing exact view keeps the
existing erased path. Value-returning Kotlin mutation slots take precedence over native old-value emulation.

On a closed read-only List, bir2cir can call the exact `IReadOnlyList<T>` getter and its
`IReadOnlyCollection<T>` Count directly. A successful variant cast alone is not proof of an exact
implemented view. The index is evaluated once before testing that preference. Authored Kotlin
`isEmpty` and getter protocols retain control; in particular, the expression result is the
selected Kotlin result, not necessarily the CLR getter's element type. Getter and indexed-insert
bridges compare their own selected native slot to their own forwarder using a common rule;
reimplementing one slot does not change the other. For a concrete nongeneric
class, a direct closed interface and its resolved MethodImpl can prove the target
without constructing delegates when the CLR receiver has exactly that type. The
original receiver-sensitive check remains for derived receivers and unproved
mappings. The getter still caches its verdict per instance.

Collection and Set counts use the same exact-view proof. When a Kotlin Set
implements the Collection ABI, a separate CLR Set on the same receiver does
not prove that it owns the Kotlin operation. Check authored `isEmpty` before
reading Count. A failed proof does not resolve an ambiguous fallback.

For membership and index queries the selected view supplies a *physical*
element type, not a cast of the needle. Authored Kotlin operations have
priority. List search compares logical values in iteration order, even on
an object that also implements a Set. A foreign Set instead owns its comparer:
call its read-only Contains or the mutable Set's own Collection parent.
A Collection can use that comparer only on the matching element closure.
An empty `containsAll` needs no native membership lookup. Unknown views
retain the existing runtime selection, including ambiguity on actual use.

For erased reads and iteration, the runtime remembers the selected view and CLR members
per runtime type, static view and family, with weak keys as well. Mutating cursors retain
their own position and mutation target, never in this cache. An ambiguous selection is not
remembered: it fails again on each read. COM objects and
`IDynamicInterfaceCastable` types are selected anew each time, because their interfaces can depend on the instance.
So are collectible types: a remembered selection references the runtime type, and a longer-lived static view would
keep both alive.

Authored Kotlin `MutableCollection.add` results use a dedicated Boolean-returning capability, including inherited
and projected calls. It does not share the bulk-mutation capability: an unrelated override must not acquire a new
implementation obligation. Only native void `Add` needs before/after Count emulation.
The projected Collection and Set forms use their original view preference,
including when the native object implements multiple Collection closures.

`MutableCollection.remove` accepts a Kotlin query, not an arbitrary CLR
argument conversion. The selected `ICollection<T>.Remove` already returns
the Boolean result, including for CLR reimplementations. A query checks the
closed Collection parent of the selected List or Set, including nullability
of the physical value type. An incompatible value misses before any write;
neither reflection's primitive widening nor its null-to-default conversion
is a valid match. A compatible call returns the selected implementation's
Boolean and propagates its exceptions. When a Kotlin override takes a non-null
reference, its CLR interface entry rejects a null query before entering the
ordinary method. This applies also to overrides of an inherited implementation.
Use the selected Kotlin parameter and its bound, not the physical erased
parameter: an inherited nullable implementation must receive null. A forwarding
body that checks the query domain cannot serve a slot without that check.
The method's own non-null precondition and CLR interface dispatch are unchanged.
An explicitly supplied invariant `ICollection<T>` is already the operation's
contract, even for a dictionary's pair surface. This does not turn storage
interfaces into Kotlin collection classifiers or candidates for a List or Set.

For `addAll`, `removeAll` and `retainAll`, dispatch the Kotlin bulk slot first.
Otherwise use one closed receiver view for the entire operation. List filtering
reads by index and removes by index: native value equality and even enumeration
order can differ. A Collection can use positions only through an IList with
that very same Collection parent. For other views the selected Collection
slot owns the write. Snapshot the inputs before writing so that an operand can alias the
receiver. Empty additions and removals require no native receiver selection.

Projected native mutable List append uses the same selected `IList<T>` family as indexed insertion. Its native `Add` and
before/after `Count` come from that List's own `ICollection<T>` parent, not from unrelated collection faces on the
receiver. An exact source preference wins when implemented; otherwise genuine ambiguity remains an error. A raw
`IList` is used only when no eligible generic List exists and the raw face is not map storage.

List Count, indexed reads, queries and iteration likewise share the selected List family and its actual parents.
The explicit `listIterator` and `subList` operations retain their requested backing view in the newly created
iterator or live slice; this is operation state, not originating-view metadata on the transported collection.

## Why Kotlin `Iterator<T>` is not simply `IEnumerator<T>`

Kotlin and CLR expose different protocols:

| Kotlin | CLR |
|---|---|
| `hasNext(): Boolean` | `MoveNext(): Boolean` advances the cursor |
| `next(): T` | `Current` reads the current element |
| no disposal contract | `IDisposable.Dispose()` |

Binding the identities directly would make `hasNext()` consume an element or require hidden buffering in every caller. DotKt therefore uses explicit adapters at the protocol boundary.

### Authored Kotlin cursors behind erased collection slots

An erased `iterator()` or `listIterator()` result still denotes the original Kotlin cursor.
The stdlib adapter holds it through the selected Kotlin iterator interface. Movement,
position and mutation call that interface's existing carrier slots. Reads use the logical
value slot when present, since a native typed result need not be able to represent the
Kotlin payload. No cursor is reopened or searched for methods by name. These adapters
present the requested element view; they do not implement the CLR enumeration protocol.

### CLR enumeration consumed as Kotlin

Kotlin iterators buffer advancement, not the value: repeated `hasNext()` calls do not advance again,
and only `next()` reads `Current`. Kotlin iteration has no implicit disposal contract. Operations
that own a CLR cursor (for example collection equality) keep their own disposal responsibility.

For a projected read-only view with an exact implemented construction, bir2cir passes the
physical element of that view to the stdlib. Its invariant aliases call the selected
`IEnumerable<T>.GetEnumerator` and `IEnumerator<T>.Current` directly. The raw `IEnumerator`
only owns movement here. A compiler-owned cursor's logical value slot still takes priority:
its element need not be representable by the CLR getter. A widened `List<Any>` backed by
`List<Int>`, for instance, cannot assume an `IEnumerator<object>`. That path keeps the selected
actual closure and reads its generic Current, which may disagree with the raw one.

An explicit native `IEnumerable<T>.iterator()` is different: the selected factory
already delivered a typed cursor. Use that cursor once, without a second receiver
selection or a logical-value substitution. Open projections without a concrete
CLR cursor application still require the covariant adapter.

### Kotlin iterable exposed as CLR

`dotkt$EnumeratorOverKotlinIterator<T>` wraps a Kotlin iterator as an `IEnumerator<T>`. Generated `GetEnumerator()` bridges let Kotlin `Iterable<T>` and `Sequence<T>` implementations satisfy CLR enumeration consumers. The compiler records that Kotlin obligation before lowering: the same CLR `IEnumerable<T>` face also represents a native enumerable, whose unrelated `iterator()` method must not replace its selected native slot.

A Kotlin implementation of `ClrEnumerable<T>` (including delegation or an interface default) already supplies a native cursor. A compatible cursor is returned unchanged. When Kotlin covariance widens a value-type element, e.g. `ClrEnumerable<Int>` to `ClrEnumerable<Any>`, the CLR slot needs an `IEnumerator<object>` view of the original cursor. The view forwards movement, reset and disposal; only the typed `Current` read converts the element. When a single generic implementation supplies enumeration and the raw slot is otherwise unimplemented, raw CLR enumeration forwards to that slot. A same-named Kotlin helper does not select the iterator protocol.

bir2cir authors both halves as ordinary CIR — the adapter's TypeDef, fields, constructor, method bodies, and the `GetEnumerator()`/`dotkt$NonGenericGetEnumerator()` pair on each qualifying class, each carrying the exact MethodImpl descriptor of the slot it fills. The adapter cannot be written in Kotlin, because `IEnumerator<T>` and the non-generic `IEnumerator` declare two `Current` slots that differ only in return type; it is emitted once per module, since its CLR identity never appears in a signature.

When several Kotlin protocols share a CLR classifier, the hierarchy in `KotlinDotKtAbi` preserves the
declared interface applications in the owner's Kotlin generic frame. Re-import uses that
owner's bindings, including when it must expose the accessible parents of a hidden
interface. Declaring `ClrEnumerable<T>` does not also declare `Iterable<T>`; explicitly
declaring both retains both. The BCL spelling `System.Collections.Generic.IEnumerable<T>`
likewise remains the BCL interface. Ordinary C# assemblies keep their existing projection.

Inherited interfaces read from reference metadata resolve through the same alias declarations as local interfaces;
CLR arity in a referenced owner's spelling must not hide its native enumeration obligation.

## Member behavior

`buildList`, `buildSet` and `buildMap` run their action on a mutable builder. On success,
the result is a distinct read-only Kotlin collection over the same storage: completion does not
copy elements or rehash keys. A mutation started through a retained builder, iterator, entry or
sublist after publication cannot change the result. As in upstream Kotlin, the builder receiver
is valid only during the action: if work is delegated to another thread, its use of the builder
must finish before the action returns. Publication does not join workers or synchronize in-flight
mutations. When the action throws, no result is published. A CLR storage
interface that includes mutation methods reports `IsReadOnly` and rejects writes; its presence
alone is not a Kotlin mutable classifier. Ordinary mutable collections and native bulk operations
retain their existing behavior.

When Kotlin selects a class's virtual `get`, including inside the inherited `AbstractList` iterator,
the call uses that declaration's Kotlin return type. An explicitly selected CLR indexer has its own
return type and can reject a value that Kotlin's erased getter can return.

Members with direct BCL equivalents are substituted from stdlib metadata, for example `size` to `Count` and indexed access to the CLR indexer. Members without a one-to-one BCL operation retain real Kotlin bodies that use bound primitive members. This keeps stdlib policy in the stdlib rather than adding symbol recognition to the compiler.

A selected Kotlin `iterator()` keeps its virtual slot, including inherited, abstract, and `ClrName`-renamed methods.
For imported CLR iteration, dll2klib selects the factory and cursor members and the call carries that protocol
to bir2cir. Stdlib aliases retain their own declared adapter operations, including mutable dispatch through
`KotlinMutableIteratorSlots`. A receiver's hierarchy or an `iterator` spelling alone never replaces a selected call.

Native `ICollection<T>.Contains` on a Kotlin read-only collection uses the same declaration-owned membership
slot as Kotlin callers, including a native dictionary's checked Keys/Values views. Default membership bodies perform
their own search rather than reentering that dispatcher;
foreign collection calls retain their static operation view.

Kotlin `MutableList.set` and `removeAt` dispatch through their value-returning Kotlin slots without an extra getter.
Each operation has its own capability so unrelated list defaults do not acquire new implementation obligations.
Only foreign native lists emulate the result with a read followed by the void CLR mutation; native `IList` signatures stay unchanged.

Authored `Map` and `MutableMap` implementations carry independent read and mutation capabilities selected by
Kotlin override identity. Map dispatchers preserve their original getters, views, and overrides, including through
erased or inherited references. One canonical stdlib carrier, also declared in its reference twin,
fulfills all native `IDictionary<K,V>`,
`ICollection<KeyValuePair<K,V>>`, and generic/non-generic enumeration slots. It translates missing-key and mutation
return conventions, rejects mutation of read-only maps, and exposes checked live native key/value views without
replacing the Kotlin views. Native enumeration constructs real CLR pairs from Kotlin entries; the two entry types
are not interchangeable.

For native dictionaries, the Kotlin key/value types are a preference, not an invariant cast. Dispatch
directly when the receiver implements that exact closed `IDictionary<K,V>`. Otherwise select the actual
contract by the known bounds and variance (or the sole contract for an erased view). Use that contract's
key/value slots, parent collection and enumerator together. A non-generic `IDictionary` is eligible only
when there is no generic contract; it cannot resolve ambiguity or override a selected generic store.
After function adaptation, test each operand against the selected physical
slot using the actual instance, as for collection elements. A runtime type
alone cannot describe instance-dependent CLR interfaces. This check does
not participate in dictionary selection or decide how a map treats null keys.
A dictionary subclass needs no registration to accept a Kotlin function object as a delegate.

Existential `MutableList` Count, indexed reads, and the default `isEmpty` use the eligible `IList<T>` family
and its actual `ICollection<T>` parent. An unrelated readonly List is not a candidate for these mutable-view
operations, even when it uses the same element type. Ordinary `List` operations retain their readonly preference.
Raw `IList` remains a fallback only when no eligible generic mutable List exists; it must not hide genuine
generic ambiguity or a getter exception. Map-owned List storage is excluded, and source-authored exact
interface witnesses and Kotlin emptiness overrides remain authoritative.

Projected indexed insertion, replacement and removal carry the source-selected exact List preference through
the complete native operation, including the getter used to emulate a mutation's result. An absent preference
still requires one eligible actual List; the inserted value does not select a view.
The count and all inserts of an indexed bulk operation share that selection. Adapt
function operands to the chosen slot and check each native write against the closed
element type before invoking it. Reflection must not supply a default value for
null or widen numbers. This is a per-write check, not an atomic bulk transaction.
A live slice and its ancestors reflect each successful insert, even if the next fails.

For-loops over opaque collection values consume the authored iterator operation and its static family selection.
For mutable iteration, the Kotlin iterator override wins. Otherwise carry the
selected mutable List, Set or Collection through both reading and removal.
The exact BCL List has a single indexed sequence; subclasses and foreign
lists do not have that guarantee. Do not use a raw IList to break a tie.
Snapshot cursors retain the selected Collection parent for deleting an
element or rebuilding around equal occurrences; they do not search again.
MutableIterable alone promises enumeration, not a writable Collection.
Its element preference can still identify a matching mutable parent (including
an explicitly supplied dictionary pair collection). Without that evidence,
select the enumerable first and allow removal only through a matching parent.
For an indexed mutable cursor backed by a native list, compare the live count
with the expected count on movement and edits. Only a successful edit through
that cursor adjusts its expectation. This detects growth and shrinkage, not
balanced external edits between checks: CLR lists expose no structural version.
Kotlin views of the exact BCL List use indexed movement to keep replacements
live; subclasses retain their own enumeration. When a Kotlin view receives
a BCL List enumerator, it translates invalidation to
`ConcurrentModificationException`; an explicitly selected CLR enumeration
and failures from arbitrary user enumerators retain their own exceptions.
Exact BCL enumerable sources can use the CLR enumeration protocol directly. Kotlin iterator consumers receive
the protocol adapter because they expect `hasNext()` and `next()`; this adapter does not replace the collection value.

### What still depends on the instance

The generic definition in these tests is a CLR type token, not a display
name. Even a same-named interface in another assembly is not a BCL view.

| Decision | Evidence still required at runtime | Representative controls |
|---|---|---|
| Exact call or opened view | Actual interface constructions, including independent faces on dictionary storage. Exactness needs one bit per operation family, not the member caches used when opening a view. | CollectionCountViewTests, ProjectedViewCacheTests |
| Erased access | A closed parent of the selected interface. Only the fixed BCL slot on that contract is invoked reflectively; a user method is never discovered on the receiver. | MutableListFamilyTests, ProjectedListMutationWitnessTests |
| Virtual implementation | An authored Kotlin capability, or the interface mapping of the specific slot a subclass can reimplement. | ListGetDispatchChecks, InheritedIteratorProtocolTests |
| Native mutation or key lookup | A compatible actual argument after adaptation, including instance-dependent interfaces; a CLR comparer or Kotlin override owns the result. | ProjectedSetArgumentTests, ProjectedViewCacheTests |
| Structural equality / hashing | The operation may see only Any. Check each operand's eligible structural family and trusted backing type; a collection interface is not permission to bypass an override. | CollectionEqualityTests |
| Description | A supplied view, or the actual object and its description policy, including recursive references. It cannot borrow the equality operand's view. | ValueDescriptionRuntime |

## Layer ownership

- The stdlib declares collection identities, bound members, and real fallback bodies.
- bir2cir applies type/member substitutions and chooses the appropriate iteration protocol.
- ilemit emits the resolved CIR, adapter type included; it synthesizes no member and recognizes no Kotlin collection symbol.
- dll2klib maps CLR collection signatures back to their Kotlin-facing types for source consumption.

These responsibilities follow [architecture.md](architecture.md). User-visible equality, mutability, and representation rules are documented in [dotkt-semantics.md](dotkt-semantics.md).

## Required properties

Collection changes must preserve:

- lazy, single-pass enumeration without skipped or duplicated elements;
- stable repeated `hasNext()` calls;
- disposal of CLR enumerators;
- structural Kotlin equality and stringification where specified;
- read-only versus mutable interface distinction;
- generic value-type support without boxing-driven signature changes;
- implementation by user Kotlin classes and consumption by ordinary .NET APIs.

Regression coverage lives in the collection fixtures under `tests/basic/` and the interop fixtures under `tests/interop/`.
