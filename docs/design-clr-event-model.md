# CLR event model for Kotlin — consume / implement / raise (MVVM, `INotifyPropertyChanged`)

DotKt supports consuming, implementing, raising, and class-delegating CLR events. The declaration path provides
the accessor slots required by CLR interfaces; the value path lets ordinary Kotlin code retain a subscription
source without depending on a compiler-recognized adapter name. For example, the MVVM declaration/raise path is:

```kotlin
open class ViewModelBase : INotifyPropertyChanged {
    override val PropertyChanged by clrEvent()                 // IMPLEMENT — synthesize add_/remove_/raise_
}
class ViewModelProperty<T>(private val vm: ViewModelBase, initial: T) {
    private var value = initial
    operator fun getValue(r: Any?, p: KProperty<*>): T = value
    operator fun setValue(r: Any?, p: KProperty<*>, nv: T) {
        if (value != nv) { value = nv; vm.PropertyChanged.invoke(vm, PropertyChangedEventArgs(p.name)) }  // RAISE from outside
    }
}
fun <T> ViewModelBase.viewModelProperty(initial: T) = ViewModelProperty(this, initial)
class PersonViewModel : ViewModelBase() { var name by viewModelProperty("John Doe") }
```

See [event subscriptions](dotkt-semantics.md#8d-net-event-subscriptions-and-closeable-tokens),
[layer responsibilities](architecture.md#layer-responsibilities), and
[handle materialization](../toolchain/bir2cir/Binding/Interop/ClrEventSubscriptionBinding.Materialization.cs).

---

## 1. The ECMA-335 event contract (what the runtime actually requires)

- **An event is `add_` + `remove_`; a metadata `.event` row is reflection sugar.** The `Event`
  table row associates accessor methods through `MethodSemantics` (`AddOn 0x0008`, `RemoveOn 0x0010`,
  `Fire 0x0020`, `Other 0x0040`). A row **requires exactly one AddOn and one RemoveOn** and permits
  **zero or one Fire**. But `Event`/`EventMap` metadata **does not affect runtime dispatch** — it
  serves reflection (`Type.GetEvent`) and language tooling only.
  bir2cir identifies the emitted accessor definitions at synthesis; ilemit writes the associations
  from those selected MethodDef slots, not from accessor names.
- **Interface satisfaction is by the `add_E`/`remove_E` methods, not by `.event`.** A type that
  implements an interface declaring `event Action E` loads iff it supplies **virtual method
  implementations for the interface's `add_E`/`remove_E` slots** (name/signature match to a public
  virtual, or an explicit `MethodImpl`). The `.event` directive on the implementing type is
  **optional** for loading. DotKt emits both the accessors for dispatch and the event row
  for reflection and language tooling.
- **`raise_`/`.fire` is never required by the runtime.** Event invocation is ordinary code invoking
  the stored delegate. We synthesize a `raise_` accessor **by choice** (§6) to expose raise-from-
  outside cleanly and to give the `.event` a `.fire` association.
- **A field-like event lowers to a backing `MulticastDelegate` field + CAS accessors.** The C#
  field-like event (`public event D E;`) is a private `D E` field plus `add_/remove_` accessors that
  do a lock-free `Interlocked.CompareExchange` loop over `Delegate.Combine`/`Delegate.Remove`. This
  is the canonical, thread-safe shape we reproduce. Accessor IL skeleton (add; remove swaps
  `Combine`→`Remove`):

  ```il
  .method public hidebysig specialname newslot virtual final
          instance void add_E(class D 'value') cil managed {
    .locals init ([0] class D cur, [1] class D cmp, [2] class D upd)
      ldarg.0  ldfld class D C::E  stloc.0
    retry:
      ldloc.0  stloc.1
      ldloc.1  ldarg.1  call class System.Delegate System.Delegate::Combine(class System.Delegate, class System.Delegate)
      castclass D  stloc.2
      ldarg.0  ldflda class D C::E
      ldloc.2  ldloc.1
      call !!0 System.Threading.Interlocked::CompareExchange<class D>(!!0&, !!0, !!0)  stloc.0
      ldloc.0  ldloc.1  bne.un.s retry
      ret
  }
  ```

  The example shows a final instance implementation of an interface slot. For other declarations,
  bir2cir sets virtual, new-slot and final flags from the selected slot and Kotlin modality (§4.2).
  The fire accessor is also marked `specialname` but does not implement an add/remove slot.

---

## 2. Consumer values and declaration operations

`ClrEvent<H>` is a real stdlib class. H is the entire handler shape, including all arguments and the return.
For a foreign event, H is its nominal delegate type; ordinary SAM conversion supplies that delegate. Kotlin
events may also declare a Kotlin function handler shape. No layer selects an application payload or discards a sender.

| Operation | Kotlin surface | Representation |
|-----------|----------------|----------------|
| Read | `val event = source.Changed` | one retained handle with add/remove callbacks capturing the source once |
| Consume | `event.subscribe(handler)` | ordinary stdlib call, add the exact handler and return its close token |
| Implement | `override val E by clrEvent()` or `val E: ClrEvent<D> by clrEvent()` | synthesized backing delegate and add/remove/raise accessors |
| Raise | `source.E(args)` or `source.E.invoke(args)` | declaration-bound call of the synthesized raise accessor |

Handles are ordinary parameters, results, fields, locals and captures, including across DLLs. Reading a handle
does not subscribe. Separate subscriptions through a handle retain independent tokens. Raising is still a
declaration operation; a retained foreign handle does not gain a raise capability.

The runtime constructor takes the two ordinary `(H) -> Unit` callbacks. It is compiler-facing
(`@PublishedApi internal`), not a supported custom-event construction API. `subscribe` and
`EventSubscription.close` are ordinary Kotlin implementation bodies. Close atomically claims removal before
calling the remove callback, so concurrent or reentrant calls remove once, even if removal throws. It does not
wait for an already in-flight native callback or serialize a foreign event's own add/remove implementation.

A user library can implement a cold Flow adapter by retaining this handle, calling `subscribe` inside
`callbackFlow`, and closing the token in `awaitClose`. The handler factory chooses E from H, not the compiler.
The stdlib acquires no kotlinx.coroutines dependency and no special `asFlow` path.

## 3. Event declaration identity is not a handle-valued property

dll2klib marks projected event properties with compiler-owned `ClrEventDeclaration`. kotc follows that role
through overrides and delegation, and recognizes a local `by clrEvent()` initializer as an event declaration.
The return type alone is not a declaration role: `class Box<H>(var event: ClrEvent<H>)` must retain its ordinary
field, getter and setter rather than synthesize another native event.

When one Kotlin declaration emits both a property getter and a CLR Event row, the getter carrier
links to the published add accessor identity. dll2klib reads the Event row attached to that MethodDef
through MethodSemantics. Renaming either the physical property or the event does not change this link.
The getter implements an independent ordinary Kotlin property obligation and yields a handle to the
same event. Inheritance and delegation preserve both obligations; an event with no such obligation
does not acquire a CLR Property getter.

An interface event projection remains overridable without imposing a frontend abstract-property obligation.
A CLR base can satisfy an interface event with a private explicit implementation while exposing a same-named
public event with another handler type; an abstract Kotlin property would incorrectly require a replacement.
A Kotlin class inheriting that implementation elides the event fake override. A direct implementation
uses `override val E by clrEvent()` or `by clrEvent(policy)`. kotc rejects an ordinary handle-valued
property used as the implementation; bir2cir checks physical interface slot satisfaction.

The retained handle is not subclassed. Custom storage and dispatch use the separate `ClrEventPolicy<H>`
contract described in §5. Retaining a consumed event does not change its declaration's storage policy.

---

## 4. Event lowering (BIR/CIR node shapes)

Event-member reads use BIR `clrEventGet` with the constructed declaring type and exactly one binding:
the Kotlin event declaration ID or the projected CLR accessor selection. The source name is descriptive,
not a lookup key. The result stamp carries the complete `ClrEvent<H>` type, distinct from the event owner's
type. Local subscriptions become calls to the selected MethodDefs; native event operations that remain in
CIR carry a resolved `memberRef`.

Restricted reads also carry the Kotlin `memberVisibility:"private"|"protected"|"internal"` fact into their
callbacks, including inline/default carriers. Accessor shells retain the property's source visibility
and `PublishedApi` annotation. bir2cir applies normal PublishedApi promotion while preserving the
source visibility carrier for KLIB reimport. Generated callbacks use ordinary exact member calls and
the existing lexical-access bridge machinery when direct CLR access is illegal; neither the native
event nor its backing storage is widened. Public events retain their direct accessor path.

### 4.1 CONSUME — retained handles

kotc projects event declaration identity, the source expression and H, with no access-mode restriction on the
read. Ordinary `subscribe` calls use normal Kotlin call emission, including ordinary declaration identity and
generic signatures.

bir2cir's `ClrEventSubscriptionBinding` materializes each read: evaluate the source into one local, construct
two ordinary closures capturing that local, then construct the stdlib handle. Static callbacks have no source
capture. The callbacks pass their exact H to the event's add/remove accessors. Generic source constraints and
complete handler applications are carried into each callback's CLR generic frame. Native static/instance and
virtual/interface/explicit-interface dispatch are resolved from the actual event metadata. A local declaration
binds to the add/remove MethodDefs of the selected event. For a delegated declaration, those accessors themselves
forward the operation (§4.4); materializing a handle does not replace its selected owner with the delegate's owner.

The normal closure, declaration-frame, function representation and slot-alignment machinery handles these newly
materialized bodies. ilemit receives ordinary runtime handle construction and fully bound accessor calls, never
`clrEventGet`. Handler SAM conversion happens at the normal `subscribe(H)` call boundary; the installed object
is also the token's stored handler, so remove never reconstructs a delegate.

Executable payloads such as published inline bodies and default arguments retain the producer's event ID and
constructed owner. A consumer resolves each operation to the producer's published accessor MethodDef, even
when a same-name declaration exists in the consumer. For a star-projected receiver, the physical dispatch
slot is the carrier's implementation of that selected accessor; it is not a call on a constructed type with
`object` substituted for the unknown type argument.

### 4.2 IMPLEMENT — `override val E by clrEvent()` (field-like event)

The member obligation (§3) plus the `clrEvent()` marker (§5) triggers synthesis of a field-like event.
Layer split mirrors the consume path (kotc declares + wires overrides; bir2cir supplies the CLR
relation; ilemit emits pure CLR codegen):

- **kotc** (`BirEmitter*`): on the implementing type, emit
  1. a backing recipe in the type's `clrEvents` array, carrying the Kotlin handler type (function or
     nominal delegate), static fact and source `modality`. bir2cir resolves the concrete delegate. A local class override
     references its backing recipe by the event declaration ID and constructed declaring supertype;
  2. three accessor method declarations `add_<E>`/`remove_<E>`/`raise_<E>`, each with a body marker
     carrying the accessor kind and its owning `eventDeclarationId`. Each projected CLR override
     edge carries the constructed declaration owner and the selected
     add/remove method keys from the reference KLIB. The frontend marks the selected class edge
     directly, without copying an owner type into a second selection. bir2cir reads the matching
     MethodSemantics and emits the concrete slots; the display name in the edge does not choose an EventDef.
- **bir2cir** (`ClrEventImplBinding`): this is
  the Kotlin↔CLR relation. Resolve the selected native event metadata to its concrete delegate `D`
  and accessor slots, or resolve the delegate from the Kotlin handler for a new event.
  Create a backing field `<E>$delegate : D`,
  and rewrite each accessor's tagged body into a CIR directive `clrEventAccessorImpl` carrying the selected local
  backing FieldDef slot, the resolved delegate type and static flag. Bind the interface `MethodImpl` separately.
  The CIR event record identifies the selected add/remove/raise MethodDefs and delegate type so
  ilemit emits the `.event` metadata.
- **ilemit** (`Emitter.ClrInterop.cs`, `EmitClrEventAccessorImpl`): pure CLR codegen — emit the CAS
  loop of §1 (`Delegate.Combine`/`Remove` + `Interlocked.CompareExchange<D>`) for add/remove, the
  `field?.Invoke(args)` for raise, emit bir2cir's resolved slot flags and `MethodImpl` entries,
  and emit the `.event D <E> { .addon; .removeon; .fire }` row from the CIR event record.
  The accessor directive supplies the exact storage and method operands.

New open declarations introduce virtual slots; class overrides reuse the base slots rather than
introducing new ones. Final overrides seal those slots. Interface implementations introduce their own
slots, sealed only when the source property is final. A synthesized raise follows the same source
modality, but only overrides a referenced event's raise slot when its MethodSemantics actually declares
an accessible virtual non-final class slot. Final new add/remove accessors remain virtual-final so a later
subclass can satisfy an interface with that inherited event. Local class overrides use the base declaration's
delegate ABI and function-signature discriminator, substituted through the constructed owner, rather than
allocating a delegate again from a covariant or inferred handler type. Foreign add/remove/raise slots are
selected from the bound event's MethodSemantics and carried as exact MethodImpl operands, not inferred
from accessor naming conventions.

Companion-block declarations carry the frontend's receiverless static fact on the backing recipe and
accessor shells. Their accessors are static and non-virtual, with static delegate or policy storage.
For a generic Kotlin owner, bir2cir relocates the event relation together with its accessor declarations
to the same non-generic static carrier, before materializing consumer callbacks. ilemit follows the
explicit static CIR directive: `ldsfld`/`ldsflda` and parameter offsets without a `this` argument.

### 4.3 RAISE — `vm.E.invoke(sender, args)`

- **kotc**: `invoke` resolved on `kotlin.clr.ClrEvent<T>` (`operator fun invoke`) whose
  receiver is a `clrEventGet` → a dedicated dialect node `clrEventRaise{type,event,static,super,recv,args}`
  (parallel to `clrEventGet`; emitted in `BirEmitterCalls.kt`). This declaration-bound raise does not
  construct a consumer handle. Because raise is `operator fun invoke`, **`vm.E.invoke(s, a)` and `vm.E(s, a)` desugar
  to the identical call** (Kotlin's invoke convention) → both produce `clrEventRaise`; the author
  writes whichever form (`.invoke` = explicit/C#-`Invoke`-parallel, `E(…)` = idiomatic sugar),
  ABI-identical. The owner is the frontend-selected event declaration instantiated through the receiver,
  not an inheriting receiver's class. The node carries the direct arguments or the packed vararg
  expression. Receiver and argument evaluation follows Kotlin order. For a spread, bir2cir checks
  the packed length against the selected accessor before dispatch.
- **bir2cir** (`ClrEventImplBinding`): bind `clrEventRaise` to
  an ordinary static or instance call of its actual raise accessor. A local event record identifies its compiler-authored
  MethodDef; a referenced Kotlin event supplies its exact EventInfo raise method and constructed owner.
  The reference call carries the already-selected scalar `memberRef`, not a generated-name lookup in ilemit.
  `super` remains non-virtual, including through lifted callbacks. Restricted accessor calls retain their
  visibility facts for the ordinary lexical-access lowering; neither the event nor its storage is widened.
  **Guard:** raise is legal only for a **Kotlin-implemented** event, whether local or from a DLL.
  A consumed foreign .NET event remains non-raisable; a similarly named method or a native `.fire`
  association alone does not authorize it.
- **ilemit**: emit the resolved ordinary call (§4.2 emitted its body as `field?.Invoke(args)` — the
  null-conditional makes **raise with zero subscribers a safe no-op**, matching a C# field-like event;
  the backing delegate is null until the first subscription, so `vm.E(s, a)` on an unsubscribed event does
  nothing). Raising returns Kotlin `Unit`, even if the registered delegate returns a value.

### 4.4 DELEGATION — `class A : B by c`

A third IMPLEMENT flavor: forwarding, not field-like. For a delegated CLR interface event, kotc
synthesizes `add_<E>`/`remove_<E>` declaration shells plus a `clrEventForwarders` fact containing the
frontend-resolved delegated receiver expression and overridden event slot. bir2cir resolves that slot's
concrete delegate type, binds the forwarding add/remove operations on the selected delegated receiver,
and supplies the event metadata for emission. No backing event field and no `raise_` are synthesized (the event
is raised by `c`). At the use site, `a.E.subscribe(h)` calls the selected event's add accessor, and closing
the token calls its remove accessor (§4.1). A read through the concrete class binds to its accessor MethodDefs;
an interface-typed read uses the selected interface slot. Both reach the forwarding body on `A`, which passes
the **same concrete delegate instance** to `c`. The declaration and use may live in different Kotlin source files.

---

## 5. The `clrEvent()` intrinsic contract

`clrEvent()` is the author-written marker meaning "**synthesize the field-like event impl here**". It
is declared by the CLR stdlib beside `byref`/`stackBuffer` and recognized by kotc as a top-level intrinsic:

```kotlin
package kotlin.clr
fun clrEvent(): ClrEvent<Nothing>        // covariant handle; the returned value is never real
```

**Shape — a recognized property delegate, not a real one.** `override val E by clrEvent()` must
typecheck under Kotlin's delegate convention, so `ClrEvent<T>` carries an
`operator fun getValue(r: Any?, p: KProperty<*>): ClrEvent<T>` (§3). The event declaration does not call it:
kotc **recognizes** that the property's delegate initializer is a call to `kotlin.clr.clrEvent` and,
instead of emitting a delegated property + `getValue`, **synthesizes the event impl** of §4.2. This is
a pure kotc intrinsic (like `byref`) — the `clrEvent()` call and the `ClrEvent<T>` delegate are
consumed, never emitted. This declaration marker is separate from materializing an event read.

**Declaration forms:**

| Case | Base supplies `add_/remove_`? | Author writes `by clrEvent()`? | kotc action |
|------|-------------------------------|-------------------------------|-------------|
| `class ViewModelBase : INotifyPropertyChanged` (override an interface slot) | no (interface only) | **yes** (or `by clrEvent(policy)`) | **SYNTHESIZE** a native event (§4.2), using the selected interface slot |
| `val clicked: ClrEvent<D> by clrEvent()` (declare a NEW event, no `override`) | n/a — brand-new member | **yes** | **SYNTHESIZE** field-like (§4.2), handler type `D` from the **explicit `ClrEvent<D>`** annotation |
| `class MyApp : Avalonia.Application` | **yes** (base class implements it) | no (nothing to write — concrete fake-override) | **ELIDE** (event declaration role) |
| `class A : B by c` | no — delegate `c` supplies at runtime | no (`by c`) | **SYNTHESIZE forwarder** (§4.4) |

**`val`-only — `var E by clrEvent()` is a hard error.** An event is a read-only handle (you
subscribe/unsubscribe/raise, never reassign). `ClrEvent<T>` provides only `operator fun getValue`, no
`setValue`, so `var E by clrEvent()` already fails Kotlin's delegate convention ("missing `setValue`");
kotc additionally emits a **specific diagnostic** ("an event must be declared `val`, not `var`") when
it recognizes `var … by clrEvent()`, so the message points at the real constraint instead of the
generic delegate error.

**Handler type and slot identity are distinct.** kotc carries the handler type of the frontend's
selected property and records the overridden event separately. Without an override, declare the
field-like handler explicitly (for example `val clicked: ClrEvent<Action> by clrEvent()`).
bir2cir resolves a nominal delegate or synthesizes the physical delegate for a Kotlin function type.

The direct `by clrEvent()` initializer is the field-like synthesis signal. Projected event metadata and
overridden declarations distinguish other event members from ordinary handle storage; a handle's type alone
does not grant declaration or synthesis behavior.

### Custom storage and dispatch

`by clrEvent(policy)` explicitly declares the same native event with a user-defined
`ClrEventPolicy<H>`. The retained `ClrEvent<H>` handle remains final and unchanged:

```kotlin
abstract class ClrEventPolicy<out H> protected constructor() {
    protected abstract fun add(handler: @UnsafeVariance H)
    protected abstract fun remove(handler: @UnsafeVariance H)
    abstract operator fun invoke(vararg args: Any?)
}

val Changed: ClrEvent<MyHandler> by clrEvent(myPolicy)
```

The policy receives the complete registered handler. It owns storage, filtering and dispatch;
the compiler does not implement weak references or infer a payload type. Its protected hooks are
connected by stdlib-internal bridges to native `add_Changed`/`remove_Changed`; `raise_Changed`
packs the native delegate's arguments into the policy's argument array. A policy exception propagates
normally. Consumer subscription remains exclusively `subscribe`/`EventSubscription.close`.
Hooks are protected in the Kotlin API and on the policy's class declaration. Compiler-generated
existential views are internal ABI, not additional supported subscription APIs or a security boundary
against C# callers deliberately inspecting representation carriers or using reflection.
The policy's argument-array contract requires boxable native argument types. Managed references,
unmanaged pointers/function pointers and byref-like values cannot enter that array; a custom-policy
declaration with such an argument is a compilation error, not a copied-reference approximation or
undefined behavior. This restriction does not change the existing field-like event path.
Both field-like and custom-policy events may use receiverless `companion { ... }` members:
the accessors and storage are static, and a generic owner uses the single non-generic carrier
described in §4.2. Ordinary objects and companion objects instead have instance accessors.
Top-level native event declarations are likewise diagnosed rather than silently emitted as ordinary
delegated properties. An ordinary `val handle by policy` remains supported at top level.

kotc retains the real Kotlin delegate field and its original initializer, including source order and
single evaluation. `clrEventBacking.policyField` explicitly identifies that declaration. bir2cir
resolves the native delegate and creates ordinary calls to the policy using the field's actual
generic frame. It emits the same `.event` row and interface slots as a field-like event, but no
native multicast backing field. ilemit sees ordinary calls plus native event metadata, not policies.

Delegating directly to a policy (`val handle by myPolicy`), without `clrEvent`, creates an ordinary
handle-valued property. Neither a policy type nor a matching `getValue`/`invoke` API makes a property
an event. Subscription tokens intentionally retain their exact handler strongly until the token
itself is no longer reachable. A policy using weak references does not make a retained token weak.

---

## 6. Raising from outside the declaring type

**The declaring-type-only rule is C#'s, not the CLR's.** C# permits raising an event only from within
the declaring type (`E?.Invoke(...)` is legal only inside `C`) — but that is a *C# language*
convention, a consequence of C# lowering a field-like event to a **private** backing delegate field
plus a name-as-field shorthand scoped to the declaring class. **The CLR imposes no such restriction:**
ECMA-335 has a first-class `Fire` MethodSemantics slot (§1, `0x0020`) for the raise accessor, and
accessor *accessibility* is emitter-controlled — a public raise method is entirely spec-legal (VB.NET's
`RaiseEvent` uses exactly such a Fire method). So DotKt exposing raise is **not a broken CLR rule**; it
is choosing an accessibility C# declines to expose. The user's MVVM pattern raises
`vm.PropertyChanged.invoke(vm, args)` from **outside** — inside `ViewModelProperty.setValue`, a
*different* type. DotKt **relaxes the C# convention** for event declarations. Concretely (§4.2/§4.3), the synthesized
`raise_<E>` accessor retains the event's visibility (the `.event`'s `.fire`), and declaration-bound
`vm.E.invoke(...)` lowers to it. A public event therefore exposes a public raiser; private, protected,
and internal events keep their corresponding access restrictions. The operation is not available on an
arbitrary saved handle. Thus a public `vm.PropertyChanged.invoke(...)` from another type is legal
and simply calls `vm.raise_PropertyChanged(...)`.

This is the general-purpose .NET pattern of a visibility-controlled raiser
such as `protected virtual void OnPropertyChanged(...)`, expressed as part of
the event declaration. It enables the `ViewModelProperty` delegate to raise a
base class's event without an additional wrapper method.

> Interop note: the `raise_<E>` accessor is linked to the `.event` as its `.fire` (§1), so a **C#**
> consumer sees it hidden behind the event abstraction (like `add_/remove_`, C# won't let you call
> `raise_E` by name). DotKt lowers declaration-bound `source.E.invoke(...)` directly to the accessor,
> including for a referenced Kotlin declaration, subject to its visibility.

---

## 7. Subscription conformance

[ClrEventTests.kt](../tests/interop/consumer/fixtures/ClrEventTests.kt) exercises the
example above through the `INotifyPropertyChanged` slot. A change to the delegated
property raises one notification with the property name. Assigning the same value
does not raise another notification. Closing the subscription detaches that handler.
The CLR type must load and the generated accessors must satisfy the interface slots.
[NativeStaticEventDeclarationTests.kt](../tests/interop/consumer/fixtures/NativeStaticEventDeclarationTests.kt)
covers both factory overloads across a DLL boundary, including one store for a generic owner.

---

## 8. Invariants this respects

- **kotc reads no CLR metadata.** kotc carries the Kotlin handler type and the selected declaration.
  For projected CLR slots, the selected accessor keys come from the reference KLIB; bir2cir reads the
  referenced declaration to determine the concrete delegate and MethodImpls. The
  BIR event operations describe Kotlin source semantics and the selected reference-KLIB operand; kotc
  does not bind a physical CLR accessor.
- **bir2cir owns the Kotlin↔CLR relation.** All delegate-type resolution, accessor-slot naming, CAS
  vs. forward body choice, and the raise binding live in bir2cir — the one layer that reads ref.dll.
- **ilemit knows no Kotlin.** It emits the CAS loop / `.event` / `MethodImpl` from a resolved CIR
  accessor directive and event association. Runtime ClrEvent construction is ordinary class construction;
  the declaration marker `clrEvent()` and event-read dialect node never reach it.
- **Consumer representation is lossless.** H remains the exact complete handler; no payload projection, coroutine
  dependency or adapter-name recognition belongs in the compiler or the stdlib handle.
