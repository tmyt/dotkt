# DotKt semantics — how Kotlin maps to the CLR, and where it deliberately differs from Kotlin/JVM

DotKt compiles Kotlin to a normal .NET assembly. A lot of Kotlin's surface is **JVM-shaped accidental complexity**
(erased generics, `@Metadata`, the Continuation ABI, JVM string conventions). On the CLR, DotKt **reinterprets or
discards** those rather than reproducing them. This page is the canonical list of those behavioral differences and
non-obvious interpretations — the things a Kotlin/JVM developer would otherwise be surprised by. Feature-by-feature
deep dives are linked per section.

Guiding principle: *Kotlin carries JVM accidental complexity; on the CLR, identify it and discard it — don't
reproduce it.* (Memory `clr-not-jvm-discard-jvmisms`.)

**The acceptance test for every behavior choice is: *consistent, documented, convincingly
explainable* — never "matches JVM".** Kotlin/JVM behavior is cited throughout this page only as a
*reader reference* (what a Kotlin/JVM developer would expect), never as a compatibility target.
Resolution order: ① where the Kotlin spec/KDoc contract fixes a behavior, DotKt honors it by default
(*Kotlin contract* — e.g. §5a float total order); ② where Kotlin leaves it unspecified, DotKt takes
the CLR-native form (*deliberate CLR choice*, with the reason stated); ③ where CLR/interop
consistency convincingly outweighs the KDoc letter, DotKt may deviate even from the contract
(*interop-first deviation*, explicitly documented below). A
deviation is acceptable iff it passes all three conditions of the test; hand-forcing a JVM value with
"matches JVM" as the justification passes none of them. Every deviation is recorded here.

> Looking for the friendly tour instead of the canonical reference? Read
> [`docs/user/kotlin-on-clr-differences.md`](user/kotlin-on-clr-differences.md) first.

**Contents**

| § | Deviation |
|---|---|
| [1](#1-kotlin-packages--net-namespaces) | Kotlin packages → .NET namespaces |
| [2](#2-generics-are-reified--nullable-sensitive-uses-carry-a-separate-witness) | Reified generics — CLR storage plus structurally demanded Kotlin type witness |
| [3](#3-inline-happens-at-emit-time-and-is-decoration-unless-a-lambda-literal-is-passed) | `inline` is emit-time, decoration unless a lambda is passed |
| [4](#4-suspend-fun--an-async-taskt-function-hot-not-cold) | `suspend fun` = an async `Task<T>` function; **hot, not cold** |
| [5](#5-primitive-stringification-is-clr-native-not-kotlinjvm-cosmetics) | CLR-native stringification; `String.format` = .NET composite format |
| [5-number](#5-number-number-values-keep-native-clr-boxing-authored-subclasses-use-nominal-slots) | Number values use native CLR boxes and source-aware dispatch |
| [5b](#5b-charsequence-preserves-the-original-object) | `CharSequence` preserves the original object |
| [5c](#5c-map-values-preserve-kotlin-covariance-across-invariant-clr-dictionaries) | Covariant `Map` values and exact CLR dictionary declarations |
| [5d](#5d-appendable-is-an-operation-contract) | `Appendable` is an operation contract |
| [5e](#5e-enum-classes-have-two-clr-shapes) | Enum classes: basic/`@ClrEnum` → real CLR `enum`, rich → singleton class |
| [5f](#5f-value-class-is-a-real-wrapper-class--never-erased) | `value class` = a real class (never erased) |
| [6](#6-consuming-a-dotkt-assembly-as-kotlin--what-rides-metadata-vs-needs-an-attribute) | Round-trip: what rides metadata vs. needs an attribute |
| [7](#7-default-arguments--a-two-tier-rule-native-metadata-else-a-carried-bir-expression) | Default arguments — the two-tier rule |
| [8](#8-reverse--cross-assembly-interop) | Reverse / cross-assembly interop |
| [8b](#8b-dual-representation-import-systemtextstringbuilder-vs-kotlintextstringbuilder--two-typed-views-of-one-clr-type) | Dual view: imported .NET type vs. its stdlib alias |
| [8c](#8c-projected-net-static-members-typemember) | Projected .NET statics: direct `Type.member` |
| [8c-bis](#8c-bis-kotlin-static-declarations-companion---and-companion-fun-cf) | Kotlin static declarations: `companion { }` and `companion fun C.f()` |
| [8d](#8d-net-event-subscriptions-and-closeable-tokens) | .NET events use closeable subscriptions |
| [9](#9-reference-type-nullability--net-nrt-un-annotated-net-types-are-platform-types) | Nullability ⇔ .NET NRT; platform types `T!` |
| [10](#10-round-trip-fidelity) | Round-trip fidelity audit |

---

## 1. Kotlin packages → .NET namespaces

- **JVM:** package = a path; a class's binary name is `pkg/Name`. The package always survives.
- **DotKt:** a Kotlin package is projected to the **.NET namespace** — `package geom; class Vec` emits `.NET geom.Vec`,
  and the file-facade class is `geom.<File>Kt`. Nested types stay **simple-named** (their outer type carries the
  namespace, i.e. `geom.Outer+Inner`). Root-package code is unchanged (no namespace).
- **Why it matters:** without this, two classes with the same simple name in different packages (`alpha.Box` +
  `beta.Box`) would both emit `.NET Box` and **collide** — a hard error. It's also the prerequisite for consuming a
  packaged DotKt library across an assembly boundary (`import geom.Vec`).
- `dll2klib` maps the .NET namespace back to the Kotlin package when producing a reference KLIB, so a
  consumer's `import geom.Vec` resolves with the same qualified identity.

## 2. Generics are reified — nullable-sensitive uses carry a separate witness

- **JVM:** generics are **erased**. `reified` exists only to recover the type argument at the call site, and it
  *requires* `inline` (the type is baked in during inlining). You can't call a reified function non-inlined, and you
  can't pass a non-reified type parameter to a reified one.
- **DotKt:** the CLR has **real reified generics**. `inline fun <reified T> foo()` is emitted as an ordinary generic
  method `foo<T>()`. A reified class literal uses the caller's Kotlin classifier for erased collection declarations;
  otherwise it resolves the CLR generic argument through its runtime classifier metadata. The argument is a physical
  storage type: nullable value arguments such as `Int?` can use `Object`.
  CLR generic arguments also do not distinguish `String` from `String?`, and invariant collection storage does not
  encode Kotlin's nominal read-only/mutable classifier. `bir2cir` therefore derives type-witness demand from operations such as `is T`
  and checked reified casts, and propagates it structurally through exact calls and lifted frames. Only demanded
  method type parameters receive one hidden witness tuple separate from generic storage. It carries
  nullability/nominal flags, the runtime classifier, an optional classifier predicate, and an object slot
  for the reflected Kotlin shape. For example, `typeOf<T>()` can need a full Kotlin type descriptor, whereas
  `T::class` only needs the class token to distinguish erased collection declarations. When neither shape
  nor collection token is supplied, the fourth slot is null.
  The predicate expresses a Kotlin superclass whose native CLR values cannot inherit its runtime class.
  Thus `is Int?` accepts null and boxed integers,
  but not an unrelated value merely because its storage fits `Object`. Opaque foreign generic classifiers carry
  their open CLR definition and use raw base/interface membership, just like a direct classifier check; they do
  not test `Object` or a fabricated `G<Object>` construction. Checked reified `as` and `as?` use
  the same classifier, with throwing and null-producing failure respectively. The existing nullability/nominal
  operation still owns null rejection: checked casts governed by the witness, including direct casts to Kotlin
  collection classifiers, throw `NullPointerException` for null when the target is non-null, while a non-null value
  with the wrong classifier throws `ClassCastException`. Nullable targets accept null.
  A reified class literal can itself demand a witness; it does not require a full type descriptor. Calls construct a witness from a concrete source
  type and forward it when the argument is another reified parameter. The facts
  are separate compiler-internal ABI: FIR records semantic `reified` indices and `[KotlinDotKtAbi]` carries physical
  witness indices across a DLL boundary; `dll2klib` restores the former and hides the latter. If the
  lexical body moves into a closure, SAM shim, suspend-lambda state machine, or lifted object, that body captures the
  same witness in its generated representation; the explicit lifted type-argument correspondence selects the source
  method/type slot, so a dense synthetic index is never mistaken for an enclosing declaration index.
  kotc records the reified type operand on explicit/safe casts; an unchecked cast to an ordinary source type
  parameter does not acquire a Kotlin classifier check merely because CLR generics retain physical type arguments.
  For an ordinary type-parameter cast, kotc also records the Kotlin-erased upper bound before inline/default
  substitution. bir2cir selects that raw bound rather than the caller's concrete storage witness, including when
  the result is consumed only as `Any?`. Generic bound arguments remain erased. Existing bare-type-parameter
  null admission is unchanged; concrete/reified casts and real CLR consumers retain their own checks.
  bir2cir resolves the runtime classifier guard, nominal guard and Boolean null-match expression; ilemit emits those
  resolved operations without reconstructing Kotlin collection semantics from a CLR interface.
- Kotlin's source rule remains authoritative: passing a **non-reified** method type parameter to a reified one
  (`fun <U> bar() = foo<U>()`) is rejected with `TYPE_PARAMETER_AS_REIFIED`, including through DLL→KLIB consumption.
- **A Kotlin star projection is never represented as `G<object>`.** CLR generics are reified and invariant, so
  `G<String>` is not a `G<object>` and that substitution changes both runtime tests and dispatch. For a generic
  declaration emitted by DotKt, `bir2cir` adds a compiler-generated non-generic existential interface implemented by
  every `G<T...>` closure. For an exported declaration the interface is emitted eagerly as declaration ABI, preserves object identity, supports
  arbitrary arity and mixed masks such as `Pair<*, String>`, and is hidden when the DLL is re-imported. Trusted
  `KotlinClassifierIdentity` names the selected owner by a type operand and `KotlinDotKtAbi` preserves its projected view; the carrier's allocated CLR
  name has no meaning and is chosen collision-free. A named function-local class can also need this interface:
  for example, the result of `if (flag) Local(1) else Local("text")` still refers to the original object.
  Its interface stays in the class's lexical access scope and retains its Kotlin reflection identity, but
  does not advertise the local class as a declaration that another module can name.
- **Unchecked generic casts test the raw Kotlin classifier, including concrete type arguments.**
  `value as G<Any>` and `value as? G<Any>` do not test a closed CLR `G<object>` construction. Their runtime
  checks use the declaration's existential interface and preserve object identity. A statically proven
  constructed upcast retains its exact CLR edge instead, including an ordinary non-generic subclass of `G<X>`.
- **Ordinary Kotlin generic reference values use the same erased view, including invariant declarations.**
  Parameters, returns, fields, properties, locals, closure results, constructor value parameters, and ordinary
  source collection elements carrying `G<X>` use the declaration-owned non-generic carrier, retaining their exact Kotlin types in
  metadata. Storing an unchecked `G<X>` view does not add a closed CLR construction check or copy the object;
  typed member operations still perform their required conversions. Source overload identity remains distinct
  when physical slots coincide. Imported CLR signatures and native override slots remain exact; a Kotlin binding
  alias still follows its binding-owned representation rather than acquiring an arbitrary native signature.
  Native generic owner/method instantiation witnesses retain a closed
  invariant source-generic head, with nested arguments following their recorded declaration frame. Declaration-site
  variance, opaque collection aliases, and explicit projections retain their existing carrier/object representations.
  Imported native declaration signatures remain fully exact; native delegates adapt the necessary carrier-to-exact
  value boundary, not managed references. A compiler-generated `Task<R>` bridge instead wraps the Kotlin result's
  ordinary value representation: it is not an imported native declaration requesting an exact `R` construction.
  Kotlin array and vararg elements may use the same erased view. An unchecked `G<Int> as G<String>` can be
  stored, read back, and passed through a vararg without replacing the original object. This does not make
  an erased array a native `G<string>[]`: an imported CLR signature requiring that vector checks the actual
  backing array and its current elements. A compatible array crosses unchanged, with no copy or write-back.
  A rejected export leaves all Kotlin aliases usable: replacing the incompatible element can make a later
  export succeed. Once CLR code can retain the vector, subsequent Kotlin writes must fit its actual component
  type. Passing `byref(a[i])` gives CLR the real address of that element: it must hold a representable
  value, and later writes to that slot must remain representable. This does not publish the other
  elements. A Kotlin-defined `ClrRef<T>` parameter is also a real CLR managed reference. When taking an
  array element's address, its element representation is independent of any class or interface bound used
  to call the generic method. An unchecked array cast does not change the allocation's component or grant
  a writable reference of a different type. Passing a jagged vector also publishes its rows. If any array operand fails its check,
  none of that call's new locations are published. A CLR-created vector enforces its component rule
  from the start. An output-only `out` argument replacing an array variable does not publish its previous vector.
  The same publication rule applies when the stdlib dispatches to a native equality, dictionary, or set
  implementation. An inherited Kotlin body and the identity-only default `Object.Equals` do not expose elements.
  Captured generic calls retain their declaration-owned construction witnesses independently of carrier parameters;
  erasing a value slot must not replace the selected method's captured type frame with its upper bound.
  For example, when a method takes both `Key<T>` and a Kotlin `MutableList<T>`, the key's
  actual type argument determines `T`; the list keeps its original storage even if its CLR backing
  element type differs. If a nullable key is absent, the list can still supply the missing type argument.
  When a native call takes a literal `null` for a captured scalar `T`, the actual closed CLR parameter
  must accept null (a reference type or `Nullable<U>`). Otherwise the call throws `ClassCastException`
  before entering the native method; null does not become the default value of a non-nullable struct.
- When a Kotlin virtual method needs separate CLR type parameters to represent a class bound and an
  interface bound, both Kotlin and C# dispatch through **one** virtual method. Ordinary C# calls still use
  the source-named entry with both original constraints; this non-overridable entry forwards to the virtual
  implementation. A C# subclass overrides the projected implementation, not the forwarding entry.
  When the declaration combines a class bound with multiple independent interface bounds,
  the projected entry can carry a separate CLR type argument for native generic uses.
  Constructing a native `Product<A>` for two closed Kotlin types does not produce the same
  CLR type merely because they share a Kotlin storage interface. For a method with
  `B : V`, where `V` belongs to the receiver, this also preserves the distinction
  between `B` and its upper bound: if `B` is a struct implementing `V`, constructing
  `Product<B>` uses the struct, not the interface or a boxed substitute. A C# override
  uses the full generic parameter list of the projected entry, including parameters
  that establish reference and subtype constraints; they are not Kotlin type parameters.
  Kotlin callers and subclasses keep the original source signature. Imported C# virtual slots are unchanged.
  When two Kotlin interfaces specialize the same source method with different CLR constraint frames,
  calls through either interface dispatch to the same override with the caller's actual method argument.
  For a dependent bound such as `A : K`, the specialized owner's `K` proves the bound; it does not
  replace `A` in a constructed return value.
- A CLR base class or an implemented CLR interface needs **one actual CLR type** for each of its
  generic parameters. If that parameter requires both a class and an interface, a star-projected
  Kotlin argument is accepted when a common CLR type satisfies both. Otherwise constructing the
  Kotlin class is a compile-time error. An interface-only requirement can use the Kotlin value's
  interface representation instead. A star on one argument does not erase an unrelated argument.
- **A native managed-reference location retains its exact pointee contract.** Passing a local or captured local to
  an imported CLR `ref G<String>` parameter gives that declaration one exact location for the whole body, shared
  by repeated aliases. Explicit `@ClrField` storage and live CLR ref-return delegates likewise retain their native
  types. An incompatible unchecked value written into such a location throws `ClassCastException` and leaves the
  location unchanged; there is no temporary copy, copy-back, or reference-lifetime mode switch. A supported Kotlin
  `ClrRef<G<*>>` parameter instead points to the explicitly projected carrier slot: it can replace a `G<Int>` value
  with `G<String>` while retaining identity, without inventing an invariant `G<object>` pointee. Source managed-reference
  pointees also preserve declaration-variant carriers and opaque collection aliases; declaring a source `ClrRef` does
  not request a fully bound foreign CLR descriptor.
  A projected owner must prove the bounds actually required by its managed-reference contract on the same CLR type
  that supplies the location. Independent bounds can still use separate witnesses; a construction without a single
  type for the required bounds is rejected at compile time.
- **Declaration-site variance uses that same nominal existential value representation.**
  CLR classes are invariant, and CLR interface variance does not relate value-type instantiations. Kotlin permits
  both conversions, so every ordinary parameter, return,
  field, property, local, and nested value position carrying `G<X>` uses the declaration's non-generic existential
  interface. External CLR declarations retain their CLR contract. Construction and inheritance remain exact closed
  CLR types: a `new G<String>`, a base or implemented-interface TypeSpec, lexical
  `this`, an inner class's hidden enclosing-instance slot, and compiler-generated storage for that receiver retain
  `G<T>`. kotc identifies the lexical-receiver role structurally in transient BIR; bir2cir consumes it while choosing
  the CLR representation and removes it before CIR. No generated or user source name is treated as an ABI oracle.
- **An inner class capturing a generic enclosing frame uses that same existential interface in ordinary value slots.**
  An unchecked cast to `Owner<T>.Item` checks the raw inner classifier, not the enclosing `T`; its result must be
  accepted by a parameter of that source type, including across DLLs and in suspend methods. Parameters, returns,
  fields, and nested value positions share the representation so forwarding or storing that value does not introduce
  an enclosing-frame check. Construction, inheritance, lexical receivers, and the hidden enclosing-instance slot
  retain their exact CLR class head; nested type arguments still use their ordinary physical value representation.
  Imported CLR declaration signatures do not change.
- A CLR class constraint cannot be satisfied by an existential interface. For example, when
  constructing `Queue<Frame<*>>` with `A : Item`, a shared CLR base such as `Item` can represent
  the queue's element type if it satisfies the declared constraints for every frame. The same proof
  applies to a method such as `keep<A : Item>(value: A): A`: its CLR type argument may be the shared
  base, while its storage argument retains the Kotlin value and its identity. This does not
  widen native constructor arguments: a CLR `List<Frame<Long>>` still requires its exact element type.
- **Generic declarations retain exact dependent Kotlin relations in metadata and representable CLR proofs.**
  For `G<in T>.f<R : T>` and constructed bounds such as `R : I<T>`, the receiver's exact CLR construction need not
  express the source view's subtype relation, particularly when Kotlin variance crosses a value-type argument.
  The source MethodDef and existential slot retain representable constraints; exact Kotlin bounds remain in
  DLL-to-KLIB metadata. The carrier forwards directly with the actual method arguments, preserving virtual dispatch,
  managed-reference aliasing and ordinary exception propagation without a per-call delegate allocation.
  Calls to members of an erased bound use its nominal existential interface or, for a foreign CLR generic, the
  existing exact reflection-dispatch ABI. The latter retains its usual trimming/AOT metadata requirements.
  A compiler-owned constructed bound depending on another source parameter uses the declaration's nominal
  classifier constraint, consistently on class, method, capture-frame and existential-slot declarations. This
  retains the proof shared by exact instances and erased value carriers without demanding one closed CLR
  construction. It also permits generic functions to construct a class with the same dependent bounds, including
  when the actual argument is a variant class or captured inner class. Value storage keeps its existing contract;
  forwarding must not reintroduce an erased closed CLR obligation.
  Source-class construction witnesses also retain the exact native ancestors implied by their bounds.
  A method carries those additional proofs when its selected exact construction/call requires them, not merely
  because an erased Kotlin value has a native ancestor. Its separate storage companions remain erased. Required
  proof rows and existing representation frames preserve this distinction across DLLs without inspecting bodies.
  Invariant foreign CLR constructions retain their exact constraints: their declaration does not permit satisfying
  `I<T>` through a different construction `I<U>`. Self F-bounds also remain exact.
  Independent consequences such as `R : Tag` from `R : T, T : Tag` remain physical;
  value flow between distinct generic slots uses explicit CIR conversions. Override selection uses Kotlin bounds,
  while its CLR slot wiring uses physical bounds, including when the base declaration comes from another DLL.
  Generated capture frames inherit those physical bounds through their explicit construction type arguments,
  including concrete bounds substituted on an override and captures nested inside other generated frames.
  Generated static callable adapters follow the same explicit capture correspondence: their physical bounds
  cannot demand a proof absent from the captured frame. This preserves the separate erased-storage contract
  of private body-dispatch methods without strengthening unrelated owner frames.
  Suspend members use the same physical constraints on their Task and cold-entry slots. Their state machines
  concatenate the enclosing owner's and the method's generic frames, preserving both across suspension and capture.
  The Task projection retains the Kotlin constraint and source-member metadata used by separately compiled consumers.
- **Owner-dependent managed-reference parameters use exact operational contracts, not object transport.**
  A generic member's or inner-constructor factory's `ClrRef<T>` parameter remains a real CLR managed reference.
  Its dedicated invariant interface retains only owner parameters needed by the resolved physical pointee.
  Source bounds contribute their consequences
  expressible in that frame, not extra invariant owner arguments. If projection removes every owner dependency, the
  ordinary erased interface can forward the reference directly. Checks occur after argument evaluation and before
  dispatch, preserving aliases, exceptional writes and virtual dispatch without boxing pointers, reflection argument
  arrays or copy-back storage. The managed-reference fact in `KotlinDotKtAbi` preserves the exact edge across DLLs;
  the interface is not a Kotlin supertype or an alternative user-facing reference type.
  Constructors can be reached through legal declaration-site variance: widening `G<String>` to `G<Any>` does not
  widen the actual constructor's `ref string` location to `ref object`. A mismatching factory contract therefore
  throws `ClassCastException`, even without an unchecked cast; it does not convert or copy the managed reference.
- **An arbitrary imported CLR `G<*>` uses an `object` value slot plus exact reflection dispatch.** A foreign assembly
  cannot retroactively implement DotKt's existential interface. `is`/`as`, methods, properties, and fields therefore
  call the pure-Kotlin `DotKt.Runtime.CompilerServices` star runtime. `bir2cir` resolves overloads and supplies the
  exact open declaring type and member identity. A metadata token is used when the compile/runtime module image is
  the same; an exact name/arity/parameter-type-shape declaration key bridges a ref.dll whose implementation twin
  assigns different tokens or forwards framework types from a facade. A non-unique declaration key is rejected;
  runtime argument values never participate in overload selection. The runtime creates no wrapper
  and preserves reference identity. A star local initialized from one exact closed CLR interface retains that
  closed-view fact for dispatch; this matters when one CLR object implements both `G<X>` and `G<Y>`. If no such
  static fact remains and the runtime object exposes multiple closures of the same generic definition, dispatch is
  rejected as ambiguous instead of selecting whichever interface reflection happens to enumerate first. A foreign
  star member with `ref`/`out` parameters, a `ref` return, or a byref-like parameter/result is rejected at compile
  time: the reflection `object[]` ABI cannot preserve managed-reference aliasing or box a byref-like value. Generic
  CLR value types are cloned before a mutating reflection call and written back to the receiver slot, preserving
  value-copy semantics despite physical boxing; a byref-like generic `G<*>` is likewise rejected because no boxable
  existential representation exists. This path has reflection cost by design. A NativeAOT or trimmed build emits
  `DOTKTSTAR001`, because the
  referenced generic type/member metadata must be preserved; known BCL families with a faithful non-generic surface
  continue to use that surface directly.
- **Captured generic calls under NativeAOT.** A typed producer such as the construction
  behind `mutableListOf(1, 2, 3)` supplies code for its actual CLR element type. A
  by-value call through `MutableList<*>` with one independent, unconstrained capture
  can then invoke the selected helper with that type, keeping its other type arguments
  and the caller's generic context. The receiver determines the capture, not the
  available code or the contents of the list. Producers supply a type parameter directly
  or a closed, accessible type, never an open construction that would recursively
  enlarge the frame. Calls without a matching typed producer
  (for example, a foreign value received only as `object`), multiple independent captures,
  nullable companion slots and dependent constraints still use the reflective entry.
  Keeping that entry does not guarantee NativeAOT code for every instantiation.
- **The same semantic-boundary rule applies to projected `@ClrTypeAlias` types.** A projection must not be lowered
  mechanically as an invariant construction of its CLR alias. For example, `MutableList<out T>` is carried as Kotlin
  declaration metadata over an opaque CLR slot, and member access binds to the exact closed interface implemented by
  the runtime object. Declaration-variant aliases with a reified generic physical head also use opaque ordinary value slots: matching CLR variance flags
  do not admit Kotlin's value-element conversions. Exact native declarations and construction witnesses remain
  reified. This includes `Comparable<*>` and `Comparable<Any?>`: an ordinary Kotlin comparable value can be a foreign
  generic-only `IComparable<T>` and need not implement non-generic `IComparable`. Ordinary and nested Kotlin value
  slots therefore use `object`, preserving the original reference and nullability; C# observes that opaque slot in
  Kotlin-produced APIs. Explicit native `System.IComparable` declarations, native generic interfaces, overrides and
  managed-reference locations retain their exact CLR signatures. Kotlin comparable classifiers accept either the
  non-generic or any generic comparison face, without choosing one closure merely to test or cast a value.
  A Kotlin class that declares a `Comparable<T>.compareTo` override also implements non-generic `System.IComparable`
  through an explicit (private) interface implementation forwarding to that override, so C# sees
  `((IComparable)x).CompareTo(o)` rather than a public `CompareTo(object)` member. An ordinary Kotlin member that
  happens to be spelled `CompareTo(Any)` is unrelated to that slot.
  Erased stdlib comparisons (`compareValues`) preserve non-generic CLR
  `IComparable` dispatch when available. A foreign value implementing only generic `IComparable<T>` uses the
  unique interface whose argument type accepts the right-hand value. With no such interface, or more than one
  applicable interface, comparison throws `ClassCastException`; reflection enumeration order never selects a slot.
  Interface invocation preserves explicit/inherited implementations and propagates the original comparison exception.
  The generic-only path uses reflection on each comparison and requires the comparison-interface/member metadata
  to be retained when trimming or NativeAOT is used. Native types may implement their generic and non-generic
  comparison slots differently, so direct typed `compareTo` and erased `compareValues` can return different results.
  Before either native comparison face, Float/Double pairs use Kotlin's total order and String pairs use the
  same ordinal UTF-16 order as Kotlin's `String.compareTo`. Explicit CLR `CompareTo` calls retain CLR semantics.
  For other values, typed `compareTo` preserves the selected Kotlin override, including
  inherited and contravariantly applicable Kotlin comparisons. An additional CLR view
  on a subtype does not replace that Kotlin slot. An explicit object view, an object-keyed
  Kotlin comparison, and values without an applicable Kotlin slot use the closed CLR slot when available.
  The compiler passes the selected argument type to a single typed stdlib entry, including for callable
  references and inlined calls. Only the erased fallback uses the unique applicable-interface rule above.
  `naturalOrder<T>()` and `reverseOrder<T>()` retain the comparison selected for `T` even when their
  comparators are stored, reversed, or passed across assemblies. Comparator object identity is not guaranteed.
  For a null argument, only reference or nullable value-type generic parameters are
  applicable; reflection must not silently substitute a default non-nullable value. `compareValues` still handles
  null ordering before invoking this dispatch. Selector results, stored comparable values and DLL calls share the
  ordinary opaque value ABI rather than reintroducing a non-generic interface cast.
  A caller-supplied Kotlin alias argument
  in `System.Collections.Generic.List<List<String>>` uses the ordinary `object` element ABI; an explicitly native
  `System.Collections.Generic.List<System.Collections.Generic.IReadOnlyList<String>>` keeps that exact native argument.
  Kotlin-owned map copy constructors perform an entry-wise copy of a projected source through the map contract,
  without casting it to an invariant `IDictionary<K,V>`.
- **Corollary — a star-projected collection classifier must erase its element arguments.** On the JVM `x is Map<*,*>` and a subsequent
  `x as Map<*,*>` erase to a raw `Map`, so a `Dictionary<int,int>` passes trivially. On the CLR the star projection
  erases to `Map<Any?,Any?>` = the generic `IDictionary<object,object>`, which a `Dictionary<int,int>` does **not**
  implement (no value-type covariance) — a naive `castclass`/`isinst` to it fails. So DotKt lowers a star-projected
  `is` and compiler-generated smart cast to the non-generic `System.Collections.IDictionary`/`ICollection`/
  `IEnumerable` where that face is faithful. Ordinary Kotlin rendering uses the same description
  operation for typed and erased receivers. This is the same
  invariance that requires §5c's separation of opaque `Map` values from exact dictionary constructions. #60.
  `Map<*,*>` and `MutableMap<*,*>` recognize authored map capabilities, a real generic `IDictionary<,>` face,
  or the existing non-generic `IDictionary` face (including `Hashtable`),
  without requiring generic dictionaries to inherit non-generic dictionaries. Authored read-only maps do not gain Kotlin mutability
  from their native dictionary facade. Map queries use the same semantic dispatchers as typed calls.
  `Collection<*>`, `MutableCollection<*>`, `List<*>`, `MutableList<*>`,
  `Set<*>`, and `MutableSet<*>` use a shared composite `is`/`as?`/`as` classifier because one raw BCL face is insufficient: emitted
  Kotlin implementations carry compiler-owned nominal identity interfaces, while BCL-backed values are recognized
  through the generic `IReadOnlyCollection<>`/`ICollection<>`, `IReadOnlySet<>`/`ISet<>`, and
  `IReadOnlyList<>`/`IList<>` faces they actually implement; a raw `IList` is also a foreign list face.
  Collection and MutableCollection also retain the foreign raw `ICollection` alternative. Kotlin implementations need not
  implement raw collection interfaces. Reified witnesses retain each narrower Collection/List/Set family and
  mutability condition even when the physical target is erased: enumeration alone cannot grant Collection
  identity, and an unrelated value cannot gain Set identity from an erased object test.
  The common eligibility guard excludes unrelated dictionary and array storage while retaining independent
  List/Set contracts. The checked value is not wrapped, so reference identity is preserved. Classifier existence does
  not require choosing one element closure; member access still needs its exact declaring view. Pinned by
  `CollectionsTests.starProjectedSetIdentity`, `MixedCollectionClassifierTests`, `NominalListClassifierTests`,
  `NominalListIdentityTests`, `ReifiedCollectionClassifierTests`, `ReifiedCollectionFacesTests`,
  and `ReifiedCollectionIdentityTests`.
  Projected `isEmpty()` first honors the Kotlin-owned override slot. Its foreign default uses the actual
  collection Count, including raw `ICollection.Count`, without requiring a generic collection face or enumerating
  the receiver. Existential Collection `size` and this projected `isEmpty` default share the selected Count view.
  Foreign Set membership invokes `Contains` on the selected native Set contract, retaining its equality comparer
  for closed, star-projected and widened calls, including `containsAll`. Incompatible candidate types return false;
  null is not converted to a default non-nullable value. Kotlin-authored membership overrides remain authoritative.
  Generic query iteration through read-only collection views and its local aliases keep erased values until an actual typed consumer needs
  extraction. Inherited `containsAll` and set equality can therefore query unrelated or null values without first
  narrowing them to the receiver's element type. Generic query overrides accept their declared erased upper bound,
  not their closed CLR instantiation; concrete overrides retain their type-safe query guard.
  The original common implementation and virtual overrides still run;
  a concrete typed consumer retains its required cast. Pinned by `ErasedCollectionQueryTests` and its DLL consumer.
  Collection views of a Set use an eligible Set membership slot for their selected element closure when available;
  mutable operations retain their mutable family rather than selecting an unrelated read-only view.
  Independent List/Set contracts select their actual closed Collection parent interfaces, so dictionary entry
  storage is not a competing view. Multiple independent eligible closures remain ambiguous; reflection order
  never establishes independence. Compiler-derived map-only storage definitions also exclude List interfaces
  supplied by that storage; the runtime receives physical type tokens rather than reconstructing Kotlin metadata.
  Unrelated standalone Collection contracts remain eligible, even when a List or Set is present. Reflection order
  never selects a winner. A source-authored concrete generic view keeps its exact binding.
  Distinct element closures remain ambiguous even when split between read-only and mutable CLR definitions;
  read-only preference applies only when both represent the same element closure. MutableCollection Count selects
  its eligible mutable Collection contract, not an unrelated read-only one. Existential List Count and indexed access
  prefer an eligible generic List view over raw IList storage.
  The inherited Kotlin `AbstractList.equals` and `AbstractMutableList.equals` use the
  receiver's virtual size and iterator, even if a subclass implements another CLR list
  interface. A Kotlin skeletal peer likewise keeps its own iterator. For a foreign
  list, equality reads Count and the generic enumerator's Current from the selected
  list contract; a raw-only IList uses its non-generic contract.
  Existential MutableList Count, indexed reads, and default emptiness instead select its eligible mutable
  `IList<T>` contract and that interface's `ICollection<T>` parent. Readonly List faces do not participate,
  even for the same element type. Raw `IList` is used only when no eligible generic mutable List view exists;
  it cannot hide mutable-view ambiguity or a native getter exception. Kotlin emptiness overrides still win.
  Mutable-list fill and shuffle therefore obtain their loop bounds from the mutable receiver's size.
  The upstream read-only List.lastIndex shortcut can select a different native Count even for the same element type;
  this narrow bound adaptation keeps reads and writes on the selected mutable view.
  An existing generic Count view retains precedence; raw Count
  is used only when no eligible generic Collection face exists, not to mask an ambiguous view or a failing getter. Pinned by `RawCollectionIsEmptyTests`,
  `ProjectedIsEmptyOverrideTests`, `CollectionCountViewTests`, `MutableListFamilyTests`, and `ProjectedEmptinessTests`.
  Concrete `Any`/`Any?` element arguments are not stars: they supply a closed static operation preference.
  Ordinary variant-alias values remain opaque references after the classifier guard; they do not assert that
  the receiver physically implements a CLR interface closed over `object`. Genuine native CLR casts and
  declaration TypeSpecs retain their exact typed checks.
- **Iterable identity is distinct from its CLR enumeration face.** Kotlin implementations carry nominal
  `Iterable`/`MutableIterable` identities: implementing `Collection` plus `MutableIterable` does not imply
  `MutableCollection`. The classifier guard is independent of the physical type test, including reified star
  projections whose CLR type argument is `object`; it preserves nullability and evaluates the operand once.
  Referenced Kotlin bases retain their inherited identities. Genuine foreign CLR supertypes contribute their
  collection capabilities under the same classifier rules used for foreign values, so adding a Kotlin Iterable
  interface does not hide capabilities inherited from a CLR base. Operational interfaces synthesized for Kotlin
  implementations are not reinterpreted as additional Kotlin mutability.
  Strings, arrays, and dictionary storage do not acquire Kotlin `Iterable` identity merely by exposing CLR
  enumeration. A class that explicitly implements Kotlin `Iterable` retains that declaration-owned identity,
  including when it also inherits a foreign dictionary implementation.
  Independently implemented CLR List/Set contracts also retain their iteration capabilities when combined
  with dictionary storage; dictionary exclusion does not erase those separate contracts.
  The same storage eligibility guard applies to Collection/List classifiers and their mutable variants:
  an array's CLR IList or a dictionary's CLR ICollection does not confer the corresponding Kotlin identity.
  Declaration-owned Kotlin identities take precedence over this foreign-storage guard.
  Collection's composite physical test consumes that eligibility decision rather than applying a second
  blanket dictionary exclusion: an independently implemented List or Set remains a Collection even when
  the object also implements a dictionary contract.
  A trusted class alias whose Kotlin declaration is map-only also identifies its CLR class's List/Set
  interfaces as storage. bir2cir derives this set from declaration metadata rather than CLR class names
  or dictionary entry element types. Foreign subclasses retain additional closed List/Set contracts,
  but merely inheriting the storage interfaces does not grant a classifier. The same distinction applies
  when synthesizing nominal identities for Kotlin subclasses; an added read-only List does not grant
  MutableList membership through a map's inherited mutable storage.
- **`x is T` preserves a nullable reified instantiation.** `m<String?>` and `m<String>` are the same CLR generic
  instantiation, so the hidden witness supplies the otherwise-missing distinction on the null path. It is forwarded
  dynamically through calls such as `inline fun <reified U> f(x: Any?) = m<U>(x)`, including lifted object, closure,
  SAM, and suspend-lambda bodies. The hidden argument is added only after Kotlin semantic factories/intrinsics have
  consumed the source-visible argument vector. Non-null values still use the ordinary CLR `isinst` against the
  underlying runtime type.
- **An unchecked generic return need not narrow before its value is used.** For a final method
  returning `Any? as T` with a non-reified, unbounded type parameter, bir2cir uses an `object`
  result and retains the source `T` in Kotlin metadata. A directly initialized generic local
  likewise keeps that erased value until a typed consumer requires a conversion. This applies
  to both class- and method-scoped value-storage companions: a storage companion is not a
  nullable companion and must not overwrite the explicit deferred result. A null or wrong-type
  value that is never consumed must not acquire an early `unbox.any` or `castclass` merely
  because the CLR retains physical generic arguments. Concrete typed consumers still narrow
  explicitly, and those CLR conversions can fail. Reified Kotlin checks remain governed by
  their separate type witnesses; ilemit only emits the conversions already resolved in CIR.
- Deep dive: §3 (inline).

## 2b. `tailrec` IS tail-call optimized — deep tail recursion runs in constant stack (matches Kotlin/JVM)

- **JVM:** `tailrec fun` is rewritten by the Kotlin frontend into a **loop**, so a self-tail-recursive function
  runs in **constant stack** — `tailrec fun sumTo(n, acc) = if (n==0) acc else sumTo(n-1, acc+n)` handles
  `sumTo(1_000_000, 0)` fine.
- **DotKt (2026-07-06):** kotc emits the **same tail-call optimization**. A self-tail-call in a `tailrec` fn is
  rewritten to a **back-jump to the method entry**: evaluate the call's args into temporaries (so a later arg
  reading an earlier param — `sumTo(n-1, acc+n)` — is not corrupted), reassign the parameters, then `goto` the
  loop head. The frontend's own tail-position analysis (`collectTailRecursionCalls`) drives it — our pipeline
  runs Fir2Ir straight into the backend, skipping the JVM lowerings, so kotc reapplies this one. Deep tail
  recursion that used to overflow the CLR stack now runs in constant stack: `sumTo(1_000_000, 0)` returns
  `500000500000`. Covered for the self / multi-branch-`when` / extension-receiver (`__self` reassigned) / member
  (dispatch `this` unchanged) forms.
- Coverage: `tests/basic/fixtures/NumericAndTupleTests.kt`. (The `tailrec` **modifier** itself is still compile-time
  only and does not round-trip as a declaration fact — §566 — but the behavior now matches.)

## 2c. `super.X()` from an override is a NON-virtual `call` to the base slot (matches Kotlin/JVM, #14)

- **Kotlin/JVM:** a `super.method()`/`super.prop` call is statically bound (`invokespecial`) to the **super-class
  slot** — it never re-dispatches to the calling class's override. `override fun greet() = "d+" + super.greet()`
  reaches the base body exactly once.
- **DotKt (2026-07-14):** kotc now reads `IrCall.superQualifierSymbol` and emits a super-qualified instance call as a
  **non-virtual `call`** (the shared `isVirtualInstanceCall` helper forces `virtual:false` for every super call —
  method, member-extension, property get/set, index, and .NET-interop sites). This is the `base.M()` shape C# emits.
  Before the fix kotc emitted `super.greet()` identically to `this.greet()` (`callvirt`), so the call re-dispatched by
  the receiver's runtime type back to the override → **infinite recursion / stack overflow**. A normal virtual call
  through a base-typed variable (`(b: Base).greet()`) is unchanged — still `callvirt` to the override. Covers
  `super.<prop>`, N-level `super` chains, `super` to a user base's `toString()`, and `super<IFace>.foo()` to a Kotlin
  interface default (DIM). Coverage: `tests/basic/fixtures/RuntimeTypesVisibilityAndCrossFileTests.kt` and
  `tests/interop/consumer/fixtures/ClrObjectModelTests.kt`.

## 3. `inline` happens at EMIT time, and is decoration unless a lambda literal is passed

This is the single most surprising deviation, so it gets the most detail.

- **JVM:** inline functions are inlined during a frontend/IR lowering; the body is also serialized into `@Metadata`
  so other modules can re-inline at *their* call sites.
- **DotKt pipeline (`dll2klib`, then `kotc` / `bir2cir` / `ilemit`).** The
  frontend is `…Fir2Ir then ClrBackendPhase` — **there is NO JVM `FunctionInlining` lowering.** The IR that reaches the
  backend still has un-inlined `inline` calls. **Inlining (and the `[KotlinInline]` splice) is a `bir2cir` (BIR→CIR)
  responsibility.** kotc projects the call and caller-lambda body without introducing CLR vocabulary:
  ```
  Kotlin IR call → kotc callInline BIR → bir2cir raw-BIR splice → CIR → ilemit
  ```
- Consequences:
  - **`inline` is decoration UNLESS the call passes a lambda LITERAL.** A lambda-less `inline fun`
    (`inline fun twice(x: Int) = x + x`) is emitted as an ordinary method and called normally — the JIT inlines it.
    Kotlin `reified` remains a source declaration fact; nullable-sensitive operations separately control the witness
    ABI described in §2.
  - Same-module inline with a lambda (incl. **non-local return** and **crossinline**) works — the IR body is present
    and spliced (`il-inline`, `il-inline2`, `il-xinline`).
  - **Cross-module:** an external KLIB declaration has `body == null`, so it's never the IR-splice case. Lambda-less / no-non-local-
    return inline degrades to a plain (or generic) call — correct. The ONE case that can't degrade is a **non-local
    `return` through a lambda** (it must return from the *caller's* frame, which only inlining achieves).
- Cross-module non-local-return IS supported (2026-06-24), and — because inlining is over (near-)BIR — it's
  **much lighter than JVM's `@Metadata`** (no IR deserializer): `[KotlinInline]` carries the function's closed raw-BIR
  payload, the consumer's `bir2cir` reads it from the `--ref`'d assembly, re-hoists any carried generated delegate
  targets, and splices it before codegen (a `return` in the spliced lambda body becomes the caller's `ret`). Full
  mechanism + scope in
  `docs/design-kotlin-metadata-attributes.md`.
- **An inline call's ARGUMENTS are ordinary call values.** Splicing changes where the callee's body runs, not when the
  call's values are evaluated: the receiver, then each supplied argument, each exactly once, at the call — and every
  default the callee fills after all of them, whatever slot it sits in. So the spliced call carries the same
  **evaluation plan** as any other call (§7, `docs/bir-cir-spec.md` §2.7): the values it supplies are bindings, and
  every read of one in the spliced body is a pure READ of that binding. That the body may then read a value twice, or
  inside a loop, or never, changes nothing — `f(next()) { … }` calls `next()` once even for a body that reads the
  parameter in a loop, and evaluates it even for a body that ignores it. The only thing that is NOT a value is a
  spliced lambda: a literal carrier, and a by-name forward of the enclosing inline fn's own lambda parameter, are the
  body that gets spliced, not something evaluated.
- Pitfall (verified, do NOT do this): marking a body-less external function `inline` *without* carrying the body lets
  the frontend accept a non-local return but leaves nothing to splice → `InvalidProgramException` at runtime (worse
  than the clean compile error). `inline` restoration and the carried body are a package deal.
- **`repeat(n) { … }` honors a non-local `return`** (#75). For a literal-lambda `repeat`, kotc records the lambda body
  in a `callInline` BIR node; bir2cir splices the selected Kotlin implementation together with that body. `n` is
  evaluated once, the index runs `0..n-1`, a non-local `return` inside `repeat { … return … }` returns from the enclosing function, and a
  `return@repeat` acts as `continue`. A callable-reference action such as `repeat(n, ::fn)` invokes the selected
  Kotlin stdlib declaration through the normal call path.
  - Protected-region exits, including `return@repeat`, are resolved by bir2cir after splicing. An exit runs
    exactly the finally cleanups it crosses; a loop wholly inside a try/catch/finally stays in that region.
    Cleanup may replace the pending transfer or exception with its own loop exit, including across a suspension.

## 4. `suspend fun` = an async `Task<T>` function; hot, not cold

**A `suspend` function IS, on the CLR, an async function returning `Task<T>`, and a suspend CALL is an `await`.**
This is a user-stated foundational deviation, not an implementation detail.

- **JVM:** a `suspend fun f(): T` compiles to `Object f(…, Continuation)` — the Continuation is an explicit parameter,
  CPS the public ABI.
- **DotKt:** the **public CLR ABI is `Task<T> f(…)`** — the Continuation never appears in the signature (it's the
  internal lowered form, with a `Task` sink). A C# caller `await`s it natively. A Kotlin caller in another module sees a
  `suspend fun` again (from FIR and any lowered entry/result recorded in `[KotlinDotKtAbi]`) and
  calls its continuation-based cold entry directly, avoiding an intermediate Task allocation.
- **The bridge's Task runtime is the core assembly's.** `Task`, `Task<T>`, `TaskCompletionSource<T>` and the root
  continuation's `OperationCanceledException`/`CancellationToken` are compiler-authored picks: bir2cir selects each
  from the configured core assembly and carries it scoped to that assembly. A same-named type defined by another
  reference is never a candidate. The `suspend fun main` drain awaits that same core `Task<T>`, and every pass that
  recognizes a selected suspend declaration's `Task`/`Task<T>` return does so by the core definition its scoped return
  denotes, never by its name.
- **The exported Task bridge starts execution immediately**, like a C# `async` method. Kotlin-to-Kotlin suspend
  calls use the continuation entry and retain ordinary Kotlin call/suspension semantics. Builder start behavior is
  library-defined: a cold Flow or Sequence remains cold, while coroutine builders select their own start policy.
  The separate `dotktx.coroutines` CLR port supplies `Job`, `CoroutineScope`, `launch`, `async`, Flow, and channels;
  those APIs are not bundled in the compiler-provided stdlib. See
  [external kotlinx libraries](user/supported-features.md#external-kotlinx-libraries).
- Gotcha: a member `suspend fun` returning a **user type** drove out a Reflection.Emit limitation
  (`AsyncTaskMethodBuilder<UserT>` is a TypeBuilder instantiation) — fixed by re-anchoring those members via
  `TypeBuilder.GetMethod`.
- **Invoking a stored suspend function VALUE of arity N uses a cold `create(args)` slot the JVM lacks.** A
  value of type `suspend (A,B,…) -> R` is a cold `SuspendLambda` state machine (a `BaseContinuationImpl`),
  not a `FunctionN`. Invoking it (`f(a,b,…)`) drives the SM to its first suspension via the stdlib helpers.
  Arities 0/1 use the fixed `create(completion)` / `create(value, completion)` slots (JVM parity); arity ≥ 2
  uses a DotKt-specific general slot `BaseContinuationImpl.create(args: Array<Any?>, completion)` — the N
  invoke args are boxed into an `Array<Any?>` and unpacked into the SM's param fields. The JVM has no such
  slot (there an arity-2+ suspend lambda is driven through the generated `FunctionN.invoke(a,b,…,completion)`
  bridge, which DotKt does not synthesize); the array-create is the CLR cold-core generalization. Purely an
  internal ABI difference — the language semantics of `f(a,b,…)` are unchanged.
- Deep dives: `docs/coroutine-abi.md` (the ABI contract) and
  `docs/design-coroutine-cold-core-task-bridge.md` (the internal implementation).

## 4a. `Task.await()` resume precedence — interceptor > captured SynchronizationContext > inline (#3/#7)

When a `Task<T>.await()` (the `kotlin.clr.await` marker) genuinely SUSPENDS, the resume thread/context is chosen
by this precedence, mirroring Kotlin/JVM's "the interceptor owns dispatch, SyncContext capture is only the default
policy":

1. **`ContinuationInterceptor` present** in the coroutine context → the resume routes through
   `ContinuationInterceptor.interceptContinuation` (the interceptor-wrapped continuation's `resumeWith` decides the
   resume). This is Kotlin's dispatcher mechanism (e.g. a UI dispatcher) and it takes PRECEDENCE. The cold-core
   `ContinuationImpl.intercepted()` performs the lookup+wrap (cached, JVM parity); bir2cir routes the await-point
   `OnCompleted` callback through `this.intercepted().resumeWith(...)`.
2. **No interceptor, capture requested** (`await()`, or `await(captureContext = <true>)`) → the awaiter captures
   `SynchronizationContext.Current` and `Post`s the resume onto it (mirrors .NET
   `ConfigureAwaitOptions.ContinueOnCapturedContext`).
3. **No interceptor, capture declined** (`await(captureContext = <false>)`) → the `ConfigureAwait(false)` awaiter,
   resume runs inline on the completing thread (no SyncContext capture).

The argument may be ANY Boolean expression, not only a literal (#64): `await(captureContext = policy.capture)` is
lowered as `awaitable.ConfigureAwait(<the expression>).GetAwaiter()`, evaluated once and after the awaitable
receiver. The value picks no type — `ConfigureAwait(true)` and `ConfigureAwait(false)` return the same configured
awaiter — so nothing branches at run time. Only an OMITTED argument or a compile-time-constant `true` takes the
direct `GetAwaiter()` path, which is the same behavior without the configured-awaitable hop.
- The coroutine context propagates DOWN the cold-entry call chain: a nested `suspend fun`'s state machine inherits its
  completion's context, so an interceptor installed at the coroutine root is honored at a nested-fun await too.
- Caveat (double-hop, an accepted follow-up): with an interceptor AND the default capturing awaiter, the awaiter's
  `OnCompleted` still runs on the captured SynchronizationContext, which then re-dispatches to the interceptor — so the
  interceptor owns the FINAL resume (precedence holds) but the SyncContext remains on the delivery path (a blocked
  SyncContext pump would starve delivery). Suppressing the SyncContext capture when an interceptor is present (a
  runtime branch, ideally a stdlib `taskinterop` await-registration helper) is the cleaner consolidation, deferred.

## 4a-bis. Cancellation-exception fidelity across the Task bridge is ONE-WAY

Cancellation crosses the suspend↔`Task` boundary as an EXCEPTION, and the two exception vocabularies differ: Kotlin
signals cancellation with `kotlin.coroutines.cancellation.CancellationException` (which extends `IllegalStateException`
on the CLR — `CancellationExceptionClr.kt`), while .NET signals it with `System.OperationCanceledException` (and its
`TaskCanceledException` subtype) plus the type-signaled `Task.IsCanceled` protocol. These are DISJOINT type hierarchies
(a Kotlin CE is NOT an OCE), so the bridge maps them explicitly, and only the **Kotlin→.NET** direction is mapped:

- **Kotlin→.NET (FIXED, #105).** When a coroutine completes by throwing — either kind of cancellation — the
  module-private root continuation synthesized with the Task bridge completes the bridge `Task` as **CANCELED**
  (`TrySetCanceled` → `IsCanceled == true`), not
  FAULTED. Both a .NET `OperationCanceledException` (its originating `CancellationToken` carried through, #116) AND a
  Kotlin `CancellationException` (no token — .NET's canceled-Task protocol is type-signaled, so the CE object is NOT
  preserved into the .NET exception; carrying it via `TrySetException` would leave `IsCanceled == false` and break every
  .NET structured-concurrency consumer) route to a CANCELED Task. A .NET consumer of a Kotlin `suspend fun` therefore
  observes idiomatic cancellation (`TaskCanceledException` on `await`, `Task.IsCanceled`).
- **.NET→Kotlin.** The REVERSE is NOT bridged: a plain `.await()` of a canceled .NET
  `Task` resumes the Kotlin coroutine with a `TaskCanceledException` (an `OperationCanceledException`), which is NOT a
  `kotlin.coroutines.cancellation.CancellationException` — so a Kotlin `catch (e: CancellationException)` does NOT catch
  it, and Kotlin structured-concurrency (`Job` cancellation, `NonCancellable`, cancellation-aware `finally`) does not
  recognize it as cancellation. `.await()` deliberately does NOT auto-insert an inbound OCE→CE mapping (matching the
  #86 "nothing auto-inserted" principle). Using the separate coroutines library does not change the built-in await
  bridge's exception mapping. Catch `System.OperationCanceledException` explicitly when consuming cancellable .NET
  work, or use a library adapter with an explicit cancellation contract. Remaining work is tracked in GitHub Issues.

## 4a-ter. CLR exception suppression and detailed rendering

Kotlin `String.substring` and indexed operations on Kotlin's BCL-backed
`ArrayList` report invalid indices as `IndexOutOfBoundsException`, including
through `List` and `MutableList` views. This is the type of the thrown object,
so `is` and ordered catches agree. Explicit CLR calls keep their native
exceptions: `catch (e: IndexOutOfBoundsException)` matches the CLR alias
`System.IndexOutOfRangeException`, not `System.ArgumentOutOfRangeException`.
A foreign implementation's own indexer keeps its exceptions; DotKt does not
call its `Count` to predict its behavior.

`Throwable` retains its native CLR exception identity. `addSuppressed` stores ordered,
duplicate-preserving entries by reference identity; self-suppression is ignored.
`suppressedExceptions` returns a detached snapshot, including across DLL calls.
`use` retains the primary body exception when closing also fails.

An ordinary Kotlin description of a throwable with the default CLR
`Exception.ToString` implementation is its CLR type display name, followed by `": "`
and its message if non-null (including an empty message). Cause-only Kotlin
constructors use the cause's Kotlin description. Custom virtual formatters
remain opaque, and explicit CLR `System.Exception.ToString()` is unchanged.

`stackTraceToString()` and both `printStackTrace()` paths use that same
description as the heading, explicitly append each available CLR stack, and describe
the Kotlin logical cause and stored suppression graph, including nested and
cause-side suppression. Each object is expanded and described once by reference
identity. Repeated references have a shared/cycle marker; fixed labels with depth
numbers bound traversal-label overhead. The actual CLR virtual slot determines
whether a description is custom; hidden/new-slot or generic overloads do not count.
This avoids repeatedly rendering every suffix of a native default cause chain.
Custom descriptions remain opaque and may themselves contain native details; the
renderer does not parse or deduplicate their contents or control callbacks made
inside user formatting code.
The text is CLR-oriented, not a promised JVM layout or a machine-readable format.
Snapshots are taken and suppression locks released before user formatting or I/O.

Kotlin `cause` reads honor authored overrides through a declaration-owned slot,
including base-typed and cross-DLL reads. `super.cause` reads the selected base
implementation; ordinary foreign CLR exceptions use native `InnerException`.
Native identity is unchanged. The CLR's nonvirtual `InnerException` property,
native `ToString()` and other CLR consumers still see the constructor's native
cause, not a Kotlin-only override.

Custom short `toString()` overrides do not hide available stacks or logical causes.
An opaque native description can mention a different native cause, but the explicit
graph follows Kotlin `cause` rather than expanding native-only edges. Native virtual
slot metadata is used only to distinguish the default formatter from overrides;
it does not reconstruct Kotlin semantics or parse native text.

## 4c. `.await()` binds to the .NET AWAITABLE PATTERN (GetAwaiter), not to Task (#10)

`await` is NOT Task-specific — it binds to the same **awaitable pattern** the C# compiler uses, so ANY .NET awaitable is
awaitable from Kotlin with zero per-type compiler support. A type `X` is awaitable IFF it has a `GetAwaiter()` — a public
parameterless instance MEMBER, **or** a referenced `[Extension] static GetAwaiter(this X)` — returning an *awaiter* that
has `bool IsCompleted { get; }`, `T GetResult()`, and implements `INotifyCompletion` (its `OnCompleted(Action)` is what the
cold-core resume binds). This is the await analog of the `@ClrIntrinsic`/metadata-projection philosophy: bind by signature/metadata,
embed no dialect.

- **What this covers:** `Task`/`Task<T>` (member `GetAwaiter` → `TaskAwaiter[<T>]`), `ValueTask`/`ValueTask<T>` (member
  → `ValueTaskAwaiter[<T>]`, no `.AsTask()`), a WinRT `IAsyncOperation<T>` (a GENERIC *extension* GetAwaiter, awaitable only
  when the projection/support assembly providing it is referenced — a LIBRARY fact, not a compiler dialect), and any
  custom awaitable. The result type is the awaiter's `GetResult()` return (`void` → `Unit`).
- **Where it lives (layer split):** **dll2klib** pattern-detects each projected .NET awaitable and adds a
  metadata-only `@ClrAwaitBridge suspend fun X.await(): <Result>` declaration to its reference KLIB (only when a
  conforming GetAwaiter exists). It SELECTS the pattern there, once: the GetAwaiter (the awaitable's own declared
  member, or the extension method the bridge stands beside), the awaiter's `IsCompleted` getter, `OnCompleted(Action)`
  and `GetResult()`, and for the capture-control overload `ConfigureAwait(bool)` plus the configured awaitable's chain.
  Each must be the single publicly callable, conforming declaration at its site; when two conform (an IL-only overload pair, two
  configured-awaitable extensions) the member is AMBIGUOUS and that bridge is not published, so the frontend rejects the
  await instead of a later pass choosing one. The bridge's `protocol` argument carries the selection as exact scoped
  MethodDef keys. Which bridge a call uses is ordinary Kotlin resolution, so two referenced assemblies that each declare
  `GetAwaiter(this X)` give two `await` extensions, selected by the source's imports (or reported ambiguous) exactly
  like any other extension pair.
  **bir2cir** (`SuspendColdLowering.EmitAwaitPoint`, via `ReferenceMetadataIndex.BindAwaitProtocol`) binds exactly those
  keyed declarations — it never looks a GetAwaiter up by name or scans the reference set — and lowers the marker to the
  awaiter dance (`GetAwaiter` → spill → `IsCompleted` fast-path → `OnCompleted(resume)` + return SUSPENDED →
  `GetResult`). **ilemit** has no await knowledge. A member GetAwaiter emits `clrInstance`; a generic extension
  GetAwaiter emits `MyExt.GetAwaiter<TResult>(x)` (`clrGenericStatic`), the method type arg unified from the concrete
  receiver (`X<Int>` binds `TResult=Int`). The one compiler-authored await, the `suspend fun main` drain of `Task<T>`,
  selects its members from the configured core assembly.
  For struct awaiters, `OnCompleted` runs on a local copy. The saved awaiter used for `GetResult`
  is independent of registration, which can still be running when the next await begins.
  To share completion state, use a referenced object rather than mutating the struct.
- **We bind `OnCompleted` (INotifyCompletion), not `UnsafeOnCompleted` (ICriticalNotifyCompletion):** the cold core carries
  no ExecutionContext-flowing state-machine box, so `OnCompleted` (which flows EC) is correct; `UnsafeOnCompleted` would drop
  `AsyncLocal` flow across every await. UnsafeOnCompleted is a future optimization gated on SM-level EC capture.
- **`ConfigureAwait`/`captureContext` is a shape, not a Task privilege:** the `await(captureContext = …)` capture
  control (§4a) is offered for ANY awaitable that exposes a `ConfigureAwait(bool)` member whose returned value is
  itself awaitable — dll2klib publishes the one-argument bridge on the member, so a custom awaitable without it has no
  `captureContext` overload to call and the frontend rejects the call. The configured awaitable is an awaitable like
  any other: its type is the DECLARED return type (a declaration that permutes, drops or fixes the awaitable's type
  arguments is lowered as written, not as the receiver's arguments repeated), and it is entered through a member
  `GetAwaiter` (the nearest declaration on it or a base) or an `[Extension] static GetAwaiter` whose receiver is that
  exact type. Because this hop is compiler-authored rather than written at a call site with its own imports, dll2klib
  selects a unique applicable extension from the resolved reference set, including a separate provider assembly.
  Its type parameters must all be determined by the receiver. A
  `ConfigureAwait(bool)` whose result has no applicable chain, or whose chain does not have the same CLR completion
  type as the direct chain after applying the selected generic frames, publishes no `captureContext` overload.
  The ordinary `await()` remains available.
- Coverage: `tests/coroutines/fixtures/TaskAndValueTaskAwaitTests.kt` and, for the capture-control shapes Task does
  not exercise (a permuted configured type, an extension-entered configured awaitable, a byref-like awaitable),
  `tests/interop/consumer/fixtures/CaptureContextAwaitTests.kt`; remaining custom-awaitable gaps are tracked in GitHub Issues.

## 4d. A byref-like (`ref struct`) value may live in a suspend function — but never ACROSS a suspension, and never in a capture

The CLR forbids a byref-like type (a C# `ref struct`: `System.Span<T>`, `System.ReadOnlySpan<T>`, `TypedReference`,
any user `ref struct`) as the type of an instance field of an ordinary type. Two of DotKt's lowerings put Kotlin
values into exactly such fields — a suspend function's state machine, and a capturing lambda's closure class — so
those two places refuse the type. **Kotlin/JVM has no analogue at all** (the JVM has no byref-like types); the
reader reference here is C#, and DotKt mirrors its three diagnostics. There is no `ref struct` in the Kotlin
language, so this can only arise through .NET interop (`import System.Span`, a `ref struct` from a referenced
assembly, or `kotlin.clr.Span` from `stackBuffer { … }.asSpan()`).

The rule, in three parts:

- **Locals: allowed unless they live across a suspension.** bir2cir computes real backward LIVENESS over the
  state-machine body (`toolchain/bir2cir/Lowering/Coroutines/SuspendLiveness.cs`). A local that is dead at every suspension point
  stays an ordinary `MoveNext` local and may be byref-like. Only a local that is still needed after a resume is
  spilled to a state-machine field, and a byref-like one there is a **compile-time error mirroring C# CS4007**
  ("instance of type cannot be preserved across await"). Liveness, not a lexical interval: a value created and
  consumed within each iteration of a loop whose body *also* suspends is accepted, exactly as C# accepts it,
  while the same value carried across the loop's back edge is refused. And "live" is judged against what the state
  machine actually stores, not against source order: in `span.ToArray().size + f()` the `Int` is saved before the
  suspension, so the `Span` itself never crosses the resume and is accepted. What is refused is a byref-like value
  the machine would have to hold *itself* — one read after the resume, such as `g(span, f())`, where `span` is a
  later argument the call consumes once `f` has resumed.
- **The suspend ABI: never.** A `suspend` declaration's PARAMETERS, its RESULT and a suspend lambda's CAPTURES are
  refused **unconditionally** — even when the body never actually suspends. Once the body does suspend, the
  parameters and captures become fields written by the state machine's constructor and the result crosses the cold
  entry's `Any?` slot and the public `Task<R>` bridge, none of which can hold a byref-like value. Making the rule a
  property of the DECLARATION rather than of the body is a deliberate choice: it keeps `suspend fun f(s: Span<Int>)`
  legal-or-not independently of whether someone later adds an `await` inside it, and it is the same shape C# takes
  with CS4012 ("parameters or locals of this type cannot be declared in async methods"), which is likewise
  unconditional. (Neither form was merely theoretical: before the check existed, a byref-like parameter failed at
  run time as `TypeLoadException` when the body suspended — the state machine's parameter field — and as
  `InvalidProgramException` at the generated cold entry when it did not.)
- **Closure captures: never.** A captured variable becomes an instance field of the synthesized closure class,
  with no liveness question to ask, so capturing a byref-like value in ANY lambda — suspend or not — is a
  compile-time error mirroring **C# CS8352**. An `inline` lambda is spliced into the caller's frame and mints no
  closure class, so it captures byref-like values freely.

All three refusals name the declaration, the storage role, the offending type and (for a spill) the suspending
callee the value lives across. Coverage: `tests/compile-fail/` for the refusals,
`tests/coroutines/fixtures/ByRefLikeStorageTests.kt` for the accepted shapes.

## 4b. The default `lazy { }` is thread-safe (a Monitor lock, matching Kotlin/JVM and `System.Lazy`)

`lazy { }` on DotKt is thread-safe by default, exactly as on Kotlin/JVM (and matching .NET's own
`System.Lazy<T>` default of `LazyThreadSafetyMode.ExecutionAndPublication`). The mode → implementation
map (stdlib `libraries/stdlib/clr/kotlin/util/LazyClr.kt`):

- **default `lazy(initializer)`**, **`SYNCHRONIZED`**, and **`lazy(lock, initializer)`**
  → `SynchronizedLazyImpl` — memoization guarded by a `System.Threading.Monitor` lock (the stdlib
  `@ClrIntrinsic` `monitorEnter`/`monitorExit` in `kotlin.concurrent.atomics`; no compiler lowering).
- **`PUBLICATION`** → `SafePublicationLazyImpl`, using the upstream JVM publication policy over CLR
  volatile reads/writes and `Interlocked.CompareExchange` on the value field. Initializers may run
  concurrently, but only one result is published; losing callers return that same result. A published
  null is a completed value, and an initializer exception leaves initialization available for retry.
- **`NONE`** → `UnsafeLazyImpl` (no synchronization), as on JVM.

**Locking discipline — double-checked locking (DCL) with a lock-free fast-path read.**
`SynchronizedLazyImpl` uses the classic DCL shape, exactly like Kotlin/JVM's `SynchronizedLazyImpl`:
the `value` getter first does a **lock-free `@Volatile` read** of the backing field, and takes the
Monitor lock only on the still-uninitialized slow path, where it re-checks the field (the second
"check") before running the initializer exactly once. So a fully-initialized `lazy` costs a single
volatile field load — no lock. The DCL fast path is memory-safe **because the value field is
`@kotlin.concurrent.Volatile`**, which on the CLR is a real volatile field (`modreq(IsVolatile)` +
`volatile.` prefix — §4c), giving the fast-path read acquire semantics and the publishing write
release semantics on weak-memory architectures (ARM). (This was an always-lock stopgap until
`@Volatile` became real — the DCL fast path was memory-unsafe while `@Volatile` was a no-op.) The
initializer runs inside the locked critical section, and the lock is released in a `finally` so a
throwing initializer cannot leak the lock. (The value field is published by a single reference-typed
write of the fully-constructed value — atomic on .NET — so no torn value is ever observed; a
single-threaded gate cannot itself observe the cross-thread visibility, which rests on the `@Volatile`
modreq being the exact C# `volatile` encoding the JIT honors.)

## 4c. `@kotlin.concurrent.Volatile` = a real CLR volatile field (`modreq(IsVolatile)` + `volatile.`)

`@Volatile` on a `var`'s backing field is **not** a no-op on DotKt: it lowers to a genuine CLR volatile
field, using the **exact same encoding the C# `volatile` keyword emits**:

- the field is declared with a **required custom modifier** `modreq([System.Runtime.CompilerServices.IsVolatile)`
  on its type — this is what makes the JIT treat *every* access to the field as volatile (acquire on
  load, release on store), and
- every backing-field load/store additionally carries the **`volatile.` IL prefix** (`ldfld`/`stfld`,
  `ldsfld`/`stsfld`), matching C# codegen belt-and-suspenders.

kotc recognizes `@kotlin.concurrent.Volatile` as a plain Kotlin-language fact (like `suspend` /
`@Synchronized` — it is a normal Kotlin annotation, **not** a `@Clr*` binding) and emits a
`"volatile":true` field flag; ilemit applies the modreq + prefix. Matches Kotlin/JVM semantics: only
**backing-field** operations are volatile — a property getter/setter doing several field operations is
not atomic as a whole. (The single-threaded test gate proves functional correctness of reads/writes;
the cross-thread memory-visibility guarantee rests on the modreq being precisely the C# `volatile`
encoding, which the JIT honors and which a single-threaded run cannot itself observe.)

## 5. Kotlin value descriptions and CLR-native primitive spelling

- Kotlin does **not specify** the string form of `Boolean`/`Double` (only the *source literals* are `true`/`false`);
  `toString()`/`println` rendering is unspecified-behavior. A DotKt program IS a .NET program, so it picks the
  **.NET-native** rendering: `println(true)` → `True` (not the JVM's `true`), `println(4.0)` → `4` (not `4.0`). This
  is a *choice within unspecified behavior*, not a deviation from the Kotlin language — the JVM's `true`/`4.0` are
  themselves just `java.lang.Boolean`/`Double.toString` implementation details, not language essence.
- Kotlin numeric `toString()`, string templates and `StringBuilder.append` use that CLR spelling with
  the invariant culture: `-1.5` and `Infinity` do not change with the process locale. This is not a
  change to native CLR formatting APIs or to user-defined `toString()` overrides.
- Memory `clr-native-primitive-formatting`.
- **`String.format` exists on DotKt as platform API (like the JVM has its own; Native/JS have none), but uses the
  .NET composite format (`"{0} items"`, `"{0:D5}"`, `"{0,-4}"`), not Java printf (`"%d"`)** — the same
  host-convention family as the stringification above. Both shapes are provided (`String.format(fmt, args...)`
  and `"fmt".format(args...)`), bound to `System.String.Format` (stdlib `@ClrIntrinsic`, no compiler lowering).
- **`Any.toString()`'s DEFAULT rendering (no user override) is the bare .NET type name, not the JVM's
  `Type@hexhash` identity form.** `class Box(val n: Int)` (no `toString` override, not a `data class`)
  → `println("[$bx]")` prints `[Box]` (namespace-qualified for a packaged class, e.g. `pkg.Box`),
  where Kotlin/JVM prints `[Box@1b6d3586]` (`getClass().getName() + '@' + Integer.toHexString(hashCode())`).
  In the absence of a collection description or authored override, the description uses the inherited
  CLR slot. Two distinct `Box` instances with no override render identically.
- Kotlin `toString()`, templates, and `print`/`println` share the same description for an ordinary value.
  Null renders as `null`. A Kotlin or CLR authored virtual override wins and is called once per occurrence.
  Default collection and map descriptions recursively render elements, keys, and values. An object already
  on the active expansion path renders as `(this Collection)` or `(this Map)`; shared objects outside that
  path render again. Explicit projected CLR `ToString()` and source `super.toString()` retain their selected calls.

## 5-annotation. `Annotation` admits Kotlin implementations and native CLR attributes

Kotlin annotation instances, ordinary classes implementing `Annotation`, and native CLR attributes satisfy the
same Kotlin classifier, including casts and reified checks. Ordinary `Annotation` value slots use `System.Object`
so all these objects retain their identity without wrappers. Kotlin interface implementations use an explicit
compiler-owned marker; authored annotation classes also remain real `System.Attribute` subclasses.
Kotlin-generated APIs can therefore expose `object` to C# where their source declares `Annotation`; native CLR
`System.Attribute` signatures remain exact. Like the other declaration-owned union classifiers below, this does
not implement full Kotlin reflection: `Annotation::class` names its physical alias, `System.Object`.

In a native CLR annotation application, positional arguments fill only the selected primary
constructor's parameters. Assign a writable field or property by name: if the selected constructor
is parameterless, `@A(Name = "x")` is valid but `@A("x")` is not. Ordinary expressions such as
`A("x")` call a real CLR constructor and do not assign annotation members.
In an annotation application, a selected CLR `System.Type` operand accepts a Kotlin class literal
(`T::class`), including elements of a `System.Type[]` operand. This does not change ordinary
construction, which still takes the CLR `System.Type`. When a custom `MarshalAs` application
specifies both `MarshalType` and `MarshalTypeRef`, the CLR descriptor uses the explicit string
regardless of argument order, while Kotlin imports preserve both authored arguments.

Kotlin declaration annotations with binary or runtime retention remain visible to the Kotlin compiler when
importing a DotKt assembly, independently of the producer's compiler plugins. Representable applications
also appear as CLR custom attributes on the corresponding declaration: a property, its field, its accessors
and its setter parameter are different sites. If the Kotlin declaration has no corresponding CLR row
(for example, the property of a field-only declaration), its annotation remains in Kotlin metadata.
Source-retained applications are not shipped as CLR custom attributes or imported Kotlin annotations.

String arguments serialized into CLR custom-attribute metadata use native SerString (UTF-8).
An unpaired UTF-16 surrogate is observed as U+FFFD, matching a same-target C# attribute application.
This metadata limitation does not apply to ordinary runtime strings, UTF-16 literal field constants,
or scalar/array Char attribute arguments. Compiler inline/default carriers retain explicit literal
code units inside their structured payload instead of embedding an unpaired surrogate in SerString.
Typealias annotations are source metadata, not native CLR custom attributes. Their String values,
including nested arrays and type/parameter annotations, retain every UTF-16 code unit across DLL/KLIB
import. A KLIB containing unpaired string-table units declares its UTF-16 table codec explicitly;
the frontend restores the table before standard Kotlin declaration deserialization.

## 5-number. `Number` values keep native CLR boxing; authored subclasses use nominal slots

Kotlin `Byte`, `Short`, `Int`, `Long`, `Float`, and `Double` are Number subtypes, but their native CLR value types
cannot inherit a Kotlin runtime class. Ordinary `Number`/`Number?` parameters, results, fields, properties, locals,
and nested generic arguments therefore use `System.Object`. Numeric values keep their native CLR boxes without a
wrapper or identity-changing adapter. C# consumers pass ordinary boxes of the six corresponding signed/floating
CLR types to those slots.

`Number` aliases `System.Object`, including the physical base of an authored `class N : Number()`.
Compiler-owned nominal conversion slots preserve its overrides when the value is used as Number, including through
a generic bound or a separately compiled DLL. Kotlin source types and bounds survive in declaration metadata; the physically impossible
CLR Number-class generic constraint does not. Native CLR declaration signatures, construction, and inheritance
remain exact rather than acquiring the ordinary value-slot erasure.

Number membership is not an Object or `IConvertible` test. Direct and reified `is`/`as?`/`as` recognize exactly the
six numeric primitives and Number subclasses (plus null only for a nullable target). Boolean, Char, unsigned
numbers, strings, and unrelated objects do not gain Number identity. Conversion dispatch uses the corresponding
primitive conversion or the authored virtual override; it does not substitute `System.Convert` rounding rules.
The trusted stdlib supplies the alias, classifier, and exact member-adapter/nominal-slot bindings; bir2cir resolves them, and
ilemit receives only resolved CLR operations.
An unchecked non-reified `value as T` with `T : Number` retains the raw Number classifier guard even when its
result is unused or deferred in Object storage. Concrete typed consumers still perform their existing CLR
narrowing; this does not make a boxed Long usable as an Int.
As with other unchecked class-bound casts, that raw bound guard admits null; actual typed consumers retain
their own null handling. Direct and reified non-null Number casts still reject null.

This is not a Kotlin-reflection implementation. Under the native class-token contract (§2, §5g),
`Number::class` names its physical alias, `System.Object`. For non-collection types, a reified `T::class`
looks up the Kotlin declaration associated with
its physical type argument when one exists (§5g). Instantiating it with Number exposes Object, whose CLR membership accepts non-numbers. These CLR reflection tokens are
not the semantic classifier used by Kotlin `is`/`as` operations. Native `KClass.isInstance` uses that physical
CLR type's membership; an ordinary Kotlin implementation retains its own method.

`Array<Number>` uses `object[]`, following the existing nullable/opaque array component-storage contract. Array
stores/reads and generic forwarding preserve the allocation and its identity. Such an erased allocation cannot
distinguish its original Number component from another source component also stored as Object. A more precise
native component must still supply the requested classifier: `string[]` does not pass a direct or reified
`Array<Number>` check merely because it can be assigned to `object[]`. This is a storage representation deviation,
not undefined user-program behavior. A native numeric value array such as `int[]` cannot pass an invariant
`Array<Number>` check or cast either: its component satisfies Number, but its allocation cannot be used as
`object[]`. The existing read-only `Array<out Number>` view can retain that native allocation through `System.Array`.
An open non-reified `Array<T>` retains the existing `System.Array` contract: a `T : Number` component check admits
the six numeric components and nominal implementations, so an `Int32[]` can be checked and used inside that open
generic body. Its native component still enforces stores. This does not give that allocation the invariant
`Array<Number>`/`object[]` representation.
Nested projected arrays retain the same rule: `Array<Array<out Number>>` may allocate `System.Array[]`, whose
erased inner component is accepted without pretending it has the invariant `object[][]` representation.

There is no runtime public CLR `kotlin.Number` class. C# source naming that former compiler-produced base, parameter
type, or generic constraint must change; it is not a native CLR numeric union. C# consumes Kotlin Number value slots
as Object and authored implementations as ordinary classes with compiler-owned conversion interfaces. Those
interfaces are physical capabilities, never reverse-mapped to Kotlin Number declarations or native constraints.
Genuine CLR-owned classes, generic constraints, and `ref`/`out` signatures keep their own exact contracts.
The compiler-private reference stdlib retains the Kotlin Number declaration and its binding attributes solely as
compiler metadata, just as for other aliases; it is not a runtime interop assembly. `Number()` source construction,
custom overrides, and nonvirtual `super.toChar()` retain Kotlin behavior; the default body is a static alias helper.

## 5a. `Double`/`Float` boxed structural equality & `compareTo` follow Kotlin's total order

Kotlin gives `Double`/`Float` a **total order** in the boxed / `compareTo` / structural-`equals` path (distinct from the
primitive `==`/`<` operators, which stay IEEE): `-0.0 != 0.0` structurally, `(-0.0).compareTo(0.0) == -1`, `NaN` is the
largest value with `NaN == NaN` structurally and `NaN.compareTo(NaN) == 0`. On the CLR `kotlin.Double` **IS**
`System.Double` (no distinct Kotlin wrapper), whose `Object.Equals`/`CompareTo` do NOT match that order
(`(-0.0).Equals(0.0)` is `true`, `(-0.0).CompareTo(0.0)` is `0`). DotKt matches Kotlin (final-review C14, 2026-07-06):

- A **boxed** `==` (`kotlin.Any.equals` on a boxed floating value — e.g. `(-0.0 as Any) == (0.0 as Any)`) — AND an
  **explicit `.equals()`** method call on a boxed floating value (`(-0.0).equals(0.0)`) — are resolved by bir2cir and the
  stdlib total-order helper `clrDoubleEquals`/`clrFloatEquals` (`toBits()` bit-compare, NaN-canonicalized):
  `(-0.0 as Any) == (0.0 as Any)` and `(-0.0).equals(0.0)` → **`false`**, `(NaN as Any) == (NaN as Any)` and
  `Double.NaN.equals(Double.NaN)` → **`true`**.
- Direct, generic and erased `Double`/`Float.compareTo` calls use `clrDoubleCompare`/`clrFloatCompare` (Kotlin total-order algorithm):
  `(-0.0).compareTo(0.0)` → **`-1`**, `Double.NaN.compareTo(1.0)` → **`1`**, `Double.NaN.compareTo(Double.NaN)` → **`0`**.

  Kotlin FloatArray/DoubleArray sorting uses this total order as well: negative zero precedes positive zero and NaN
  follows all non-NaN values. Primitive sorting does not promise stability between equal elements. The arrays
  retain their native CLR storage; explicitly invoking `System.Array.Sort` retains the native CLR order.
  The primitive implementation uses upstream Kotlin's recursive quicksort, not the BCL's introsort:
  adversarial inputs can require quadratic comparisons and linear recursion depth.

- Kotlin `==` / `!=` expressions select an applicable imported Boolean
  equality / inequality operator independently, even if a Kotlin subclass overrides `equals`. This is
  static overload resolution on the non-null operand types, not a virtual call or a type test.
  If either operand is null the comparison uses null identity, without invoking the operator.
  Subject-based `when` value conditions use the same equality rule and retain Kotlin's
  source exhaustiveness checks. Comparing a nullable value with a non-null value can
  prove non-nullness (`==` true or `!=` false), but not identity or a narrower class. Explicit `equals`,
  identity and collection lookup retain Kotlin semantics. See
  [CLR operator views](user/using-dotnet-from-kotlin.md) for applicability and comparison ordering.
- Outside that interop extension, Kotlin `==` and `Any.equals` use the same virtual equality rule through concrete, Any, nullable, generic,
  stored, callable-reference and DLL boundaries. Calls to authored/inherited CLR Object-slot overrides run exactly
  once, including self and null arguments; null tests and `!!` do not invoke equals. Merely implementing List/Set/Map
  does not invent an equals override.
  Emitted stdlib collection implementations provide their declared defaults with matching virtual hashCode;
  native class aliases receive List
  ordered, Set unordered or Map key/value equality from their authoritative stdlib binding metadata. An inherited
  native-class default selects that base's family and constructed interface, not unrelated interfaces supplied by a
  derived CLR class. Reimplementation of that exact native interface remains virtual, including Count/enumeration;
  equality does not bypass it to reconstruct private native storage. Map defaults use this map's lookup to compare
  the peer's entries, like common AbstractMap, preserving native/authored lookup semantics rather than scanning all
  entry pairs. Runtime type classification and entry accessors are cached without retaining collectible types.
  A foreign peer with ambiguous collection views does not participate in structural equality. A Kotlin-authored
  List peer with no uniquely selected native view instead supplies its declared Kotlin size and iterator;
  nonambiguous native views and explicit reimplementations remain authoritative. Arrays and plain
  objects retain reference identity, and explicit CLR `Equals` calls/nonvirtual `super.equals` retain their native
  targets. None of these operations remember an originating collection view or wrap/copy the collection.

Kotlin `Any.hashCode()` uses the same runtime collection families through concrete, Any, generic,
callable-reference and DLL paths. Native collection aliases receive structural hashes; actual authored/native
hash overrides and nonvirtual `super.hashCode()` retain their targets. Arrays keep identity hashes, and scalar
and string hashes remain CLR-native. Collection contents are read on each call, not cached by object history.
Consequently, the same native `List<int>` can have a structural hash through Kotlin `hashCode()` while C#
`Object.GetHashCode()` still returns its native identity hash.

`override fun toString()`, `hashCode()`, and `equals(Any?)` bind to the selected CLR `System.Object` slots.
If an override collides with an otherwise movable declaration in the same type after CLR projection,
the base slot takes priority in physical name allocation. The displaced member keeps its Kotlin identity
and any interface slot it implements. A non-colliding declaration keeps its physical name.

Kotlin `HashMap` and `LinkedHashMap` use private non-null hash keys that retain Kotlin equality and hashing,
including the null key. `HashSet`, set factories and explicit native map copies install a native `IEqualityComparer`
using that same relation. This also governs lookup from C# and native copies' `Comparer` property;
for example, `hashSetOf(0.0, -0.0).size` is `2`. Explicit projected CLR constructors retain their native default
or explicitly selected comparer, which may define a different relation from Kotlin equality. Receiving a
Kotlin-created container does not rewrite ordinary CLR object hashing or change its physical container type.

The **primitive** operators stay IEEE (matching Kotlin, and `il-nancmp`-green): `-0.0 == 0.0` → `true`,
`Double.NaN == Double.NaN` → `false`, and direct `<`/`>`/`<=`/`>=` (which desugar to the IEEE compare intrinsics, not
`.compareTo`) are unaffected. Coverage: `tests/basic/fixtures/FloatTests.kt`,
`tests/basic/fixtures/CollectionsTests.kt`, and `tests/basic/fixtures/InterfaceDslAndRuntimeTests.kt`.

## 5a-bis. Referential identity `===` on primitives, boxes and enums

`===` (`EQEQEQ`) retains its identity-comparison intent until bir2cir knows both physical
operand types, then lowers to `binOp ==` → IL `ceq`, rather than the structural
`==`/`.equals()` helpers (§5a). Distinct physical operand types are explicitly converted
to object references before comparison. This includes generic/object, distinct generic
slots, generic/reference, and nullable-value/object pairs. It does not unbox an object
to the other operand's type or call `Equals`; reference-valued instantiations retain
their identity. Homogeneous generic/value comparisons keep the raw comparison below.
For two nullable operands of the same primitive or CLR enum type, both expressions
are evaluated once, in order. Two absent values compare identical, one absent
value compares different, and two present values use `ceq` on their contents,
not on the `Nullable<T>` containers.

Here, homogeneous means that both physical operands retain the same unboxed generic
slot, such as an exact native location. Ordinary Kotlin generic scalar parameters and
results instead transport opaque object values. Thus both
`fun <T> ident(a: T, b: T) = a === b` and
`fun <T> nullableIdent(a: T?, b: T) = a === b` compare references: passing two separately
boxed `1000` values returns `false`, while passing the same saved boxed value twice
returns `true`. The independent generic construction witnesses do not unbox these values.

An open `Array<T>` element read is likewise an erased object value, not a native generic slot.
Reading a native value-component array twice can produce two distinct boxes, so
`fun <T> twice(xs: Array<T>) = xs[0] === xs[0]` can be `false` at `T = Int`.
A saved local alias, an already-boxed array element, and reference-component elements retain reference identity.
A concrete or native typed return or argument still requires extraction; comparisons between equal native generic slots
retain the homogeneous behavior above. Identity never calls structural `Equals` to reconcile these representations.

Because CLR generics are **reified** (§2) and a basic `enum class` is a real CLR
value-type `enum` (`BirEmitterDeclarations.kt`, `BirEmitter.enumDef`), that single `ceq` lowering produces
the following physical distinctions:

- **An unboxed primitive compares by value; an ordinary generic parameter compares boxed references.**
  CLR generic witnesses may still name `System.Int32`, but an ordinary scalar parameter's value slot is
  `object`. `ident(1000, 1000)` therefore returns **`false`**, as on Kotlin/JVM outside its boxing cache.
  This does not change direct primitive comparison or exact native generic-location comparisons.
- **A boxed primitive has no identity cache.** `val a: Any = 1; val b: Any = 1; a === b` → **`false`**
  on DotKt (each widening to `Any` boxes fresh; `ceq` is a genuine reference compare here), where the
  JVM returns **`true`** for values in `-128..127` (`Integer.valueOf` cache). DotKt has no such
  cache — arguably more principled, since Kotlin never *guarantees* boxed-primitive identity, but the
  observed result differs.
- **Kotlin enum entries have reference identity.** A basic enum is still a native CLR
  enum in typed slots, including native parameters, results and managed references.
  When a declared entry becomes a reference, the declaring assembly supplies one box
  per entry, shared across consumers. Thus `val a: Any = Color.RED; a === Color.RED`
  is true, including through nullable, generic and typed array reads. A rich enum
  already has singleton instances. An existing opaque object reference is never
  replaced, even if native code boxed the same enum value independently. Foreign CLR
  enums and unnamed values do not acquire canonical boxes.

## 5a-ter. `Double/Float.roundToInt`/`roundToLong` round half-up via `floor(x + 0.5)` — two pathological ulp deviations from JVM

`roundToInt`/`roundToLong` implement Kotlin's contract "ties are rounded towards positive infinity" as
`floor(x + 0.5)` (`0.5 → 1`, `2.5 → 3`, `-2.5 → -2`, `-0.5 → 0`; NaN throws `IllegalArgumentException`; out of
`Int`/`Long` range saturates to `MIN`/`MAX`). `kotlin.math.round` itself stays ties-to-**even** (`System.Math.Round`),
matching Kotlin. `Float` rounds through `Double` (lossless), so it is EXACT for every float input.

Kotlin/JVM's `Double.roundToInt`/`roundToLong` delegate to `java.lang.Math.round`, whose bit-manipulation avoids two
sub-ulp cases that a `floor(x + 0.5)` formulation hits — the only inputs where the CLR result differs:
- **`0.49999999999999994` (the largest `double` < 0.5)** → CLR `1`, JVM `0` (the `+ 0.5` addition rounds up to `1.0`).
- **odd integral doubles in `[2^52 + 1, 2^53)`** (in `Int`/`Long` range, so not clamped) → CLR is off by one for
  `roundToLong` (`x + 0.5` rounds to `x + 1` under ties-to-even).

Both are pathological (no realistic numeric code rounds these) and are precedented on non-JVM Kotlin backends.
Coverage: `tests/basic/fixtures/MathTests.kt`.

## 5b. CharSequence preserves the original object

Kotlin-owned `CharSequence` slots use CLR `object`, independently of which DLL
defines a custom implementation. Assigning a string, builder or other sequence
does not allocate a view or call `toString()`. Later mutations of a builder
remain visible. The storage type is not a type test: only strings, builders and
nominal implementations satisfy the Kotlin interface.

Concrete string and builder slots keep their native types. Explicit
stringification and native string parameters still take a string at the point
of conversion. See [text representation](design-charsequence-clr-string.md).

## 5b-bis. `Regex.matchEntire`/`matches` are a TRUE anchored full match (matches Kotlin/JVM)

`Regex` is `@ClrTypeAlias` → `System.Text.RegularExpressions.Regex`, but a leftmost `Regex.Match` (a SEARCH accepting
the FIRST result) is NOT a full match: `Regex("a|ab").matchEntire("ab")` finds `a` first, and a naive
"first-match-must-span-the-input" filter then wrongly returns `null`. DotKt instead anchors the ENGINE (#162):
`matchEntire` re-matches the pattern wrapped as `\A(?:<pattern>)\z` — the non-capturing group scopes a top-level
alternation and preserves the user's capture-group NUMBERS — with the instance's OWN compiled `RegexOptions`, so the
engine backtracks to a full-input match when one exists (alternation branch order, lazy quantifiers, `(?i)` options,
and coexisting `^…$` anchors all behave as Kotlin/JVM). `matches` delegates to `matchEntire != null`.

`Regex.replace` and `replaceFirst` use Kotlin replacement strings: `$0` is the whole match,
`$1` and `${name}` refer to groups, and a backslash quotes the next character. Use
`Regex.escapeReplacement` for literal text. The native CLR `Regex.Replace` method
continues to accept .NET replacement strings (for example, `$&` for the whole match).
Both APIs operate on the same CLR Regex and use its engine for matching. Numeric
references use the actual CLR group numbers, which may have gaps. A native
right-to-left regex replaces its rightmost match first. A terminal empty match
is included: replacing `a|$` in `a` with `<$0>` produces `<a><>`.

For an imported right-to-left Regex, Kotlin search keeps the matches and captures chosen by that
CLR instance over the full input, then visits them from left to right. `startIndex` is a lower
bound on their start positions, not the native right-to-left search cursor. For example, `aa`
in `aaa` yields only `1..2`, even though a left-to-right engine would choose `0..1`.
`MatchResult.next()`, splitting and transform callbacks use this input order. This requires
buffering the eligible matches on a right-to-left search; a forward Regex still streams its
matches. String-replacement `replaceFirst` keeps the native rightmost-first rule above.

`match.groups[n]` also uses the CLR group number. Iteration and `groupValues`, however,
visit only declared groups in number order. For group numbers 0, 1, and 10,
`groupValues[2]` is the value of group 10. An optional group that did not match
still occupies its position (`null` in `groups`, `""` in `groupValues`); gaps do not.

## 5b-quater. `Regex.options` decodes the compiled `RegexOptions`; three `RegexOption`s have no CLR bit (deliberate CLR choice)

`Regex.options` reads the instance's compiled `System.Text.RegularExpressions.RegexOptions` `[Flags]` bitmask (the enum
reduces to its `Int32` value) and decodes the four flags that have a Kotlin counterpart: `IgnoreCase`→`IGNORE_CASE`,
`Multiline`→`MULTILINE`, `Singleline`→`DOT_MATCHES_ALL`, `IgnorePatternWhitespace`→`COMMENTS`. The remaining three
Kotlin `RegexOption`s have **no** `System...RegexOptions` bit and therefore never round-trip (deliberate CLR choice —
they are unrepresentable in a compiled .NET `Regex`): `LITERAL` (.NET realizes literal matching via `Regex.Escape`, not
an option), `UNIX_LINES` (no .NET line-terminator mode), and `CANON_EQ` (no .NET canonical-equivalence flag). A default
`Regex` decodes to an empty set. The inverse — the `Regex(pattern, options)` constructor's `Set<RegexOption>` /
`RegexOption` → `RegexOptions` encode — is authored by the stdlib constructor delegation and its explicit
`ClrRegexOptions` value carrier (#515): `IGNORE_CASE`→1, `MULTILINE`→2, `DOT_MATCHES_ALL`→16, `COMMENTS`→32.
bir2cir applies the general `@ClrTypeAlias` constructor-adapter contract and knows neither the Regex declarations nor
their bit table. Symmetrically, the three unrepresentable options
**encode to no bit (dropped)**: e.g. `Regex("a.b", RegexOption.LITERAL)` compiles with `RegexOptions.None`, so `.`
matches as a wildcard rather than a literal (a deliberate CLR choice, consistent with the decode table above — a
program needing literal matching uses `Regex.escape`).

## 5b-ter. Full Kotlin casing and native CLR character primitives

Kotlin `String.uppercase`/`lowercase` and `Char.uppercase`/`lowercase`/`titlecase`
follow the pinned Kotlin 2.5.0 full Unicode algorithms and **Unicode 13.0.0**
data: `"straße".uppercase()` is `"STRASSE"`, `'ß'.titlecase()` is `"Ss"`, and
lowercase handles contextual final sigma. Code-point traversal preserves
supplementary characters and isolated UTF-16 surrogate units according to the
selected upstream algorithm. Deprecated string case wrappers use the same
portable mapping. This deliberately retires the earlier one-to-one deviation
recorded in #144; native .NET String identity does not require native casing
policy. Source/data provenance and the one narrow titlecase fallback adaptation
are checked offline under `tests/stdlib-common-upstream`.

Explicit projected CLR `ToUpperInvariant`/`ToLowerInvariant` calls remain native
operations. `uppercaseChar`/`lowercaseChar` also remain CLR-backed, single-character
operations; `titlecaseChar` supplies the pinned simple titlecase used by full
titlecase. Existing character-wise `ignoreCase` comparison is unchanged and
does not become full-string normalization (`"ß".equals("ss", true)` remains false).

There are intentionally two Unicode data providers: full casing and its context
predicates use the pinned tables, while public `Char.category`, `isLetter`, and
other native classification use the target CLR's Unicode version. Kotlin
`CharCategory.value`/`code` and the explicit BCL-category translation are
unchanged. Neither full casing nor deprecated string case wrappers depend on
`CurrentCulture`, and normal builds require no Unicode download or ICU swap.
These providers can observably disagree: a pinned `Char.uppercase()` or
`titlecaseChar()` need not equal CLR-backed `uppercaseChar()` for characters
outside the pinned data, or for CLR invariant-specific rules. Deprecated string
wrappers use the private pinned lowercase predicate, not public CLR `isLowerCase`;
for example `"ⅰx".capitalize()` is `"Ⅰx"` even though CLR `IsLower('ⅰ')` is false.

## 5c. `Map` values preserve Kotlin covariance across invariant CLR dictionaries

Map implementations may omit `override` on the CLR platform defaults: `getOrDefault`, two-argument
`remove`, `putIfAbsent`, both `replace` overloads, and `merge`. Calls through the map interface
still dispatch to the implementation. CLR's `merge` takes a Kotlin function, not a Java `BiFunction`.
Ordinary members such as one-argument `remove` still require `override`.

Kotlin declares `Map<K, out V>`, while CLR `IDictionary<K,V>` is invariant. A dictionary containing strings
therefore cannot satisfy `IDictionary<K,object>`, and a dictionary containing mutable lists cannot satisfy
`IDictionary<K,IReadOnlyList<V>>`. Neither an unchecked return nor an interface cast makes those constructions
compatible.

bir2cir separates a Kotlin value slot from an exact CLR declaration. A trusted declaration-variant alias uses an
opaque value slot (`object`), with the full Kotlin application
retained in metadata. This applies recursively in fields, method slots and generic containers. The original
reference is retained: widening a Map does not copy or wrap it, so identity and subsequent updates are preserved.
Constructors, physical inheritance edges and selected CLR member declarations retain their exact reified types.
`MutableMap<K,V>` also uses an opaque ordinary value slot: an unchecked Kotlin cast must not require its new
invariant arguments to match the object's CLR dictionary construction.
Classifier tests and casts still check the dictionary classifier; an opaque slot does not mean every object is a Map.

Consequences and remaining implementation limitations:

- **A Kotlin `Map` value slot surfaces to C# as `object`**, with Kotlin metadata restoring `Map<K,V>` for Kotlin
  consumers. Concrete map classes and exact native dictionary declarations remain reified. `emptyMap()` uses the
  upstream Kotlin empty-map implementation; Kotlin map factories do not promise a native dictionary interface.
  Use `toClrDictionary()` or `toClrOrderedDictionary()` when a native API requires a concrete CLR dictionary.
- **`Map.get` is null-on-missing.** Native generic dictionaries use `TryGetValue` on the selected contract;
  `getOrDefault` distinguishes a missing key from a present null. `put`/`remove` return the previous value.
  Authored implementations dispatch to their original methods; native dictionary slots translate these conventions
  separately. `size`, `containsKey`, and `clear` also preserve authored dispatch.
- **Authored maps preserve their original views and overrides.** Kotlin map calls dispatch through compiler-owned
  read/mutation capabilities. Their native dictionary facade translates CLR-specific indexer, mutation, pair and
  enumeration contracts without replacing Kotlin entries or copying the map. Native key/value collection adapters
  remain live over the original views.
- **Native maps prefer the selected `IDictionary<K,V>` contract.** Kotlin queries, mutations, retained views
  and enumeration use that same dictionary, even when the non-generic `IDictionary` has separate storage.
  Only dictionaries without a generic contract (such as `Hashtable`) use the non-generic interface.
  Direct CLR interface calls still target the interface explicitly selected by the caller.
  Function objects use their Kotlin delegate carrier only where that carrier fits the selected slot,
  including on derived dictionaries. An unchecked cast does not synthesize a nominal CLR SAM conversion.
- **Native dictionary dispatch retains partial source type information.** An exact implemented
  construction is preferred; otherwise the known key/value bounds and their variance select a uniquely compatible
  contract. A sole native contract can still serve an erased/widened Kotlin view. A star is unknown, not `object`;
  genuinely ambiguous multiple contracts are rejected rather than selected by reflection order or argument values.
  This preference belongs to the operation's static view, not to an originating view remembered across `Any` storage.
- **BCL-backed `Map.keys`, `values` and `entries` are live, read-only Kotlin views.** Size, membership and
  fresh iterators use the same selected dictionary. Keys and entries are sets; key lookup uses the native
  comparer, including its behavior for unsupported keys. A retained entry reads the current value for its key.
  An iterator follows its native enumerator's mutation rules; the view does not promise concurrent enumeration.
  CLR enumeration forwards `Dispose` when the underlying Kotlin iterator implements `AutoCloseable`.
  Fully consuming the map-view iterator releases the native enumerator. Kotlin's `Iterator` protocol
  has no implicit close operation when a caller abandons an iterator before exhaustion.
  `MutableMap.entries` still snapshots entry membership and its mutable entries write through.
  `MutableMap.keys` is a live identity-bearing Kotlin view:
  remove/clear write through and add is unsupported. `MutableMap.values` is also a live Kotlin collection, including
  when obtained from a native dictionary: removing a value, bulk removal/retention and iterator
  removal update the same backing dictionary; adding is unsupported. Its iterators snapshot keys and read current
  values. These Kotlin views do not replace the native `Values` property when directly calling a projected CLR API.
- **`Map.iterator()` and `MutableMap.iterator()` retain their Kotlin-selected declarations**. The frontend declaration identity selects distinct,
  stable physical MethodDef names after erasure; neither declaration order nor an emitter-local `$dupN` repair
  chooses the call target. Destructuring `for ((k,v) in m)` therefore follows the overload selected by Kotlin for
  the receiver's static type.
- A **user class implementing `Map`/`MutableMap` in pure Kotlin** receives the full native dictionary surface from
  bir2cir. Kotlin-only properties are not treated as nonexistent dictionary members. This also applies to inherited
  implementations and independently compiled Kotlin libraries.
- **Map delegation (`val name by data`) requires a String-KEYED map at runtime.** The stdlib
  `Map<in String, V>.getValue` body pins `getOrImplicitDefault`'s K to `String` (a `(this as Map<String, V>)` CLR
  adaptation in `MapAccessors.kt`): the frontend approximates the contravariant captured K to `Any`, which under
  REIFIED generics dispatched `IDictionary<object,V>.ContainsKey` on a `Dictionary<string,V>` →
  `EntryPointNotFoundException`. Consequence: delegating through a `Map<Any, V>` receiver (legal for `Map<in
  String, V>` and fine under JVM erasure) `castclass`-fails on the CLR, because that value is an
  `IDictionary<object,V>`. Use a `Map<String, …>`-typed map for `by`-delegation.

## 5c-ter. `LinkedHashMap`/`LinkedHashSet` (and `mapOf`/`setOf`) DO preserve insertion order — matching Kotlin/JVM

Kotlin CONTRACTS insertion-order iteration for `LinkedHashMap`/`LinkedHashSet`, and `mapOf`/`mutableMapOf`/`setOf`/
`mutableSetOf` return those `LinkedHash*` types — so they are insertion-ordered too. Naively aliasing them to .NET
`Dictionary<K,V>`/`HashSet<E>` broke this: those preserve insertion order only INCIDENTALLY and lose it after a
removal (no guarantee). DotKt binds them to insertion-ordered containers instead (#169):

- **`HashMap<K,V>` and `LinkedHashMap<K,V>` are Kotlin-owned CLR classes**, not concrete BCL dictionary aliases.
  Both accept null keys and values. Their native hash index uses private non-null keys; public iteration and every
  native dictionary face expose the original Kotlin keys. `LinkedHashMap` preserves insertion order across removals;
  replacing a key preserves its position and original key object, and removing/reinserting appends it.
  Keys, values and entries are live views, including through read-only Kotlin views. Entry mutation and iterator
  removal update the same map. `HashMap` does not contract an iteration order.
  Both implement generic `IDictionary<K,V>`, `IReadOnlyDictionary<K,V>` and non-generic `IDictionary`/`ICollection`.
  Native indexers retain CLR missing-key exceptions, `TryGetValue` and `Add` retain their native contracts, while
  Kotlin lookup and mutation retain Kotlin return conventions. Explicit projected BCL constructors are unchanged.
- **`LinkedHashSet<E>` is a pure-Kotlin `MutableSet`** backed by that `LinkedHashMap` (exactly as Kotlin/JVM backs it
  with a `LinkedHashMap`), since .NET has no ordered GENERIC set. It gets the `CollectionBclSlotSynthesis` `ICollection`
  slots + the reverse `GetEnumerator` bridge, so it flows through `Set`/`MutableSet` slots like any BCL set.
- **Plain `HashMap`/`HashSet` stay UNORDERED** — Kotlin contracts no order for them.

Kotlin iteration over the standard `ArrayList` (including its `List` and `Iterable` views) and
indexed mutable list cursors detect external size changes on movement and throw
`ConcurrentModificationException`. Replacements stay visible, and edits through the cursor
update its expected size. Balanced edits between checks need not be detected. An explicitly
selected CLR enumeration retains its own invalidation rules and exceptions.

Kotlin-owned map entry, key and value iterators are live and fail fast after structural mutation with
`ConcurrentModificationException`; iterator-owned removal remains supported. Native dictionary enumerators and
native key/value enumerators over those Kotlin-owned views translate that failure to CLR `InvalidOperationException`.

`LinkedHashSet` iterators use the backing map's live values view, including through Kotlin `Set` and
`MutableSet` views; structural changes are detected by that map's iterator. Concrete Kotlin `HashSet`
iteration uses the native hash-set cursor: additions invalidate it and surface as Kotlin
`ConcurrentModificationException` (with the native exception as cause), while removal does not invalidate it.
Both support iterator-owned removal. Explicit native enumeration retains native exceptions. The general
native-set fallback through Kotlin collection interfaces remains a snapshot adapter.

The concrete CLR identity change means a Kotlin-created map can no longer be cast to BCL `Dictionary` or
`OrderedDictionary`, and C# consumers of concrete Kotlin map return types see the Kotlin-owned class.
Use `map.toClrDictionary()` or `map.toClrOrderedDictionary()` when a native API requires those concrete classes.
These extensions return the actual projected native type, so `NativeApi.Use(map.toClrDictionary())` needs no cast
or explicit helper type arguments. Nullable-declared key types are accepted when the actual keys are non-null.
Each call makes an independent shallow copy: key/value objects are shared, but additions, removals and replacements
are not. The ordered copy preserves source iteration order. Both use Kotlin key equality/hash by default (including
distinct positive and negative floating zero), reject an encountered null key with `IllegalArgumentException`, never
filter keys, and never return a partial copy. Conversion does not change native dictionaries received from CLR APIs.
The existing §9c-bis nullable-generic limitation remains: `Int?` values use `object` generic storage, not CLR
`Nullable<int>`, so this conversion cannot supply a native `Dictionary<string, int?>` parameter.

## 5c-quater. Mutable iterator and collection-only members dispatch through compiler-owned slot interfaces

Kotlin `ArrayList<E>` selects its native list element from the Kotlin element representation. A constructed
Kotlin type with an erased interface can use that interface, so an unchecked `Reader<Int> as Reader<Any?>`
can be stored without copying or changing the reader. A virtual method with no element witness in its
signature can instead use `object` for this storage. Neither promises a CLR `List<Reader<object>>`.
Use an explicit `System.Collections.Generic.List<E>` when a native API needs that exact type; there is
no implicit list copy. An array with a known component keeps its ordinary CLR type (for example,
`ArrayList<Array<Int>>` is a `List<int[]>`). A projected array such as `Array<*>` uses
`System.Array`, so the same Kotlin list can hold both an `int[]` and a `string[]`.
An ordinary Kotlin `ArrayList<E>` declaration slot carries the original list reference independently of its
native construction. This permits different native list constructions of the same Kotlin type to cross Kotlin
parameters and fields without copying; a Kotlin declaration can therefore expose an `object` slot to CLR tools.
A declaration written against the actual CLR `List<E>` still has its exact native signature.

`MutableCollection<E>` IS `System.Collections.Generic.ICollection<E>` and `MutableList<E>` IS `IList<E>`, and neither
BCL interface has a slot for Kotlin's `removeAll(elements)`, `retainAll(elements)`, `addAll(elements)` or
`MutableList.addAll(index, elements)`. Native void `Add` cannot carry Kotlin's authored Boolean `add` result.
Native `IList` also cannot carry the value-returning Kotlin `set`/`removeAt`
contracts through its void mutation slots. These are virtual Kotlin members a user class may override, and the receiver
may equally be a plain BCL value (`mutableListOf()` is a `List<T>`, `HashSet()` is a `HashSet<T>`) with no Kotlin body
at all. The same boundary affects `MutableIterable.iterator()`: its operational `IEnumerable<E>` face returns a BCL
enumerator and cannot carry Kotlin's remove-capable `MutableIterator<E>`. DotKt reconciles those categories physically:

- `ClrCollectionDefaults` dispatches Kotlin slots before applying native defaults. Interface bulk operations
  carry their selected family and static preference into `viewAddAll`, `viewRemoveAll` and `viewRetainAll`;
  the concrete ArrayList and HashSet aliases supply their own fixed receivers;
- every emitted Kotlin class declaring one of the members gains the compiler-owned
  `DotKt.Runtime.CompilerServices.KotlinMutableIteratorSlots` / `KotlinMutableCollectionSlots` /
  `KotlinMutableListSlots` (or the independent `KotlinMutableCollectionAddSlot` / `KotlinMutableListSetSlot` /
  `KotlinMutableListRemoveAtSlot`)
  interface with an exact MethodImpl per member, so the dispatcher reaches the OVERRIDE by
  ordinary virtual dispatch;
- Boolean `add` and value-returning List mutations use frontend-selected implementations inherited from non-collection bases; their
  declaration and generic frame are preserved rather than requiring the base declaration to override a collection;
- authored Boolean `add` results take precedence over native Add/Count emulation, including exact List fast paths;
- a receiver with no such interface runs a BCL adapter. Mutable-iterator dispatch accepts its receiver through an
  erased physical parameter: Kotlin permits a value-typed `MutableIterable<Int>` to widen to `MutableIterable<Any?>`,
  while CLR generic variance deliberately does not lift value-type instantiations. An alias local for such a widened
  mutable iterable therefore retains the source collection's exact physical type; its Kotlin call owner remains the
  widened type and dispatch enters the erased receiver helper. Closed mutation still resolves the runtime object's
  exact `ICollection<E>` interface through the existing star-projection reflection runtime, never by a source overload
  name.

For mutable iteration, a list uses the selected `IList<E>` for indexed access.
Only the exact BCL `List<E>` and raw-only lists use the non-generic `IList` adapter. This remains valid after
`MutableIterable<Derived>` widens to `MutableIterable<Base>` and removes the exact last-returned occurrence, including
equal duplicate values. Other BCL mutable collections snapshot their enumeration and invoke their exact closed
`ICollection<E>.Remove` slot. When an earlier equal occurrence would make value removal target the wrong element (for
example `LinkedList<E>`), the adapter rebuilds from the snapshot without the exact returned occurrence. A pure-Kotlin
implementer always takes its compiler-owned slot and therefore keeps its own iterator semantics. Star-projected
mutable iterators use the same capability/BCL order; their erased adapter is required for value elements because CLR
generic covariance does not lift `MutableIterator<Int>` to `MutableIterator<Any?>`.

Those interfaces are **compiler vocabulary** and are `internal`, so user Kotlin source cannot name them; dll2klib
also keeps the compiler's reserved `DotKt.Runtime.CompilerServices` namespace out of a projected type's Kotlin
supertype list. Their element-collection parameter — and the mutable iterator slot's return at the carrier boundary —
is deliberately erased to `Any`, which makes the capability test independent of the instantiation the dispatcher was
called at. A constructed capability test could silently miss an override on a widened or erased receiver.

Two consequences worth stating:

- **Kotlin's contract "removes all of this collection's elements that are also contained in the specified collection"
  is taken literally for duplicates.** `mutableListOf(1, 2, 2, 3).removeAll(listOf(2))` leaves `[1, 3]`, not
  `[1, 2, 3]`.
- **The self-aliasing forms are DEFINED**, where the Kotlin KDoc says nothing. Each default snapshots the collection it
  iterates before mutating, so `c.removeAll(c)` empties `c`, `c.retainAll(c)` leaves it unchanged, `c.addAll(c)`
  appends the original contents once, and `l.addAll(i, l)` inserts the original contents at `i` — instead of throwing
  a concurrent-modification error out of an invalidated BCL enumerator. (A Kotlin implementer that OVERRIDES one of
  the members defines its own behavior for these forms, exactly as on any other platform.)

## 5c-bis. Collection interface values preserve erased views, variance and identity

CLR interface variance only relates reference-type arguments: `IReadOnlyList<int>` is not an
`IReadOnlyList<object>`. Kotlin permits `List<Int>` to widen to `List<Any>`, including after an ordinary generic
return or opaque storage. Unchecked casts of invariant Kotlin collection interfaces likewise test the raw Kotlin
classifier, not a closed CLR element construction: `MutableSet<String> as MutableSet<Any?>` preserves the same object.
Ordinary values of Kotlin collection interface aliases and other declaration-variant aliases use `object`, retaining their
full Kotlin source type in metadata. Widening does not introduce a wrapper or copy: `===`, indexed updates, additions,
removals and later size observations retain the original collection. The rule applies recursively in arrays and
generic containers, and to both reference-element and value-element instantiations.
Overloads, including virtual families and constructors, retain the frontend-selected declaration identity when
their physical value parameters coincide. Signature modifiers distinguish those declarations without changing the
value slots; override forwarding bodies carry each exact ancestor signature across same-unit and DLL boundaries.

Generic nesting does not turn a read-only collection into a mutable collection. Native CLR declarations,
constructions and implemented interfaces retain their exact `IReadOnlyList<T>`/`IReadOnlyCollection<T>` faces;
selected member operations bind to the receiver's actual interface. A read-only-only Kotlin or foreign implementation
must not be cast to `IList<T>`/`ICollection<T>` merely because it is stored in another collection.
An authored closed source view is a dispatch preference, not proof of a CLR closure: use that exact implemented
view when present, otherwise the unique actual view. Multiple actual views without a matching preference remain
ambiguous. A member result depending on a variant owner slot likewise stays existential instead of inventing a
native construction such as `IEnumerator<object>` for an actual value-element enumerator.

For opaque variant aliases, the requested operation's static Kotlin view owns that preference. An originating
view is not carried dynamically through ordinary generic identity/storage, `Any`, or widening to `Collection`
or `Iterable`. Thus the same raw object passed directly as `Set<Any?>` or forwarded from `Set<*>` into the same
`Set<Any?>` parameter has the same operation behavior. An unopened direct `Set<*>` operation still rejects
multiple eligible Set element families. This is a deliberate CLR-interop contract change: widening no longer
allocates an adapter that retains the originating family.

A direct Set operation selects only its actual Set family and that family's Collection/Enumerable parents;
unrelated List faces and the object's raw enumerator cannot supply its Count, queries or iteration. An exact
static element preference may select either a read-only or mutable Set family; absent a match, one eligible
actual family is required. Mutable-only foreign Sets remain readable. Kotlin-authored member overrides remain
authoritative. Widened Collection/Iterable operations instead use their own static requested view and may be
ambiguous where the originating Set operation was unique. Null, raw-reference identity and live mutations are
preserved; no operation stores an origin witness on the object.

The current compiler also emits `ICollection<T>`/`IList<T>` storage faces on its own read-only collection
implementations, with unsupported mutators throwing `NotSupportedException`. These are an additional CLR-facing
surface, not evidence of Kotlin mutable-collection membership and not a requirement imposed on foreign read-only
implementations. Kotlin classifier checks retain that distinction.

`Array<List<String>>` therefore uses `object[]`, consistently with a generic `Array<T>` whose
ordinary type argument is the opaque `List<String>` value representation. Allocation, element access and generic calls use that same representation;
they do not copy the array or its elements. Nullable generic representations remain a separate declaration-owned
contract. Map's invariant outer construction is handled by §5c, not by changing the type of its contained lists.

An explicitly imported CLR generic type is different from a Kotlin collection alias.
For example, if `Row` names `System.Collections.Generic.List<Crate<*>>`, passing a
`Row` through a scalar identity function preserves the original object, including
after an unchecked Kotlin cast. Constructing a CLR `List<Row>`, on the other hand,
requires a concrete CLR element type. A generic call that reads or writes through
that invariant list must use the same element type as the list; it does not copy or
retype the list. A value incompatible with the actual CLR storage cannot be written.

## 5c-ter. Physical collection conversions must preserve source semantics

CLR `IList<T>` and `IReadOnlyList<T>` do not inherit from one another. bir2cir must resolve the physical conversion
required by a Kotlin value-flow edge and state it explicitly in CIR; ilemit does not invent a collection ABI.
The compiler cannot assume an arbitrary foreign mutable interface implementation also implements a read-only
sibling, nor can it use a cast between unrelated invariant generic constructions as a covariance implementation.

Kotlin declaration-site variance and use-site projections remain distinct source facts. Exact CLR constructors and
member descriptors must not be weakened merely because their inputs passed through a projected Kotlin value slot.
For example, a projected map copy uses the trusted collection-construction contract to copy entries into the exact
destination; it does not cast the source to a differently constructed `IDictionary<K,V>`.

A runtime test passing despite an ILVerify type mismatch is a compiler defect, not a supported "run-correct" ABI.
The roundtrip Map variance and collection/array identity fixtures validate both execution and emitted IL.

## 5c-quater. Cross-module collection surfacing: DotKt `kotlin.collections.*` restores; genuine C# BCL stays BCL (#27)

When a Kotlin program consumes a **referenced assembly** as Kotlin (a `<ProjectReference>` / `<Reference>` to a
DotKt library, or a façade-free `import` of a .NET type), dll2klib reads each member signature's .NET types and
maps them to Kotlin tokens. The BCL collection interfaces the forward `@ClrTypeAlias` table emits are **reverse-mapped
back** to `kotlin.collections.*` only for Kotlin ABI declarations in an assembly with the BCL
`[AssemblyMetadata("DotKt.Compiler", "metadata-v1")]` marker. The assembly need not contain a file facade.
The readers validate the declaration's own carrier separately; matching a namespace or attribute full name
does not make a CLR declaration Kotlin-authored. Consequences:

- **A DotKt library's `fun f(xs: List<String>)`** has its original Kotlin type in FIR while the
  ordinary value slot is `object`. dll2klib restores `List<String>` from the linked source declaration, so a consumer's
  `listOf(...)` **unifies** with it, and generic inference / element-member resolution (`h.items.size`) work as in
  the same module. For reified collection positions, the reverse targets are the inverse of the forward table:
  `IReadOnlyList→List`, `IList→MutableList`, `IReadOnlyCollection→Collection`, `ICollection→MutableCollection`,
  `IEnumerable→Iterable`, `IDictionary→Map`. Those mappings describe the native shape, not a replacement
  for an exact Kotlin slot type. Where multiple Kotlin classifiers share one CLR shape, the physical
  signature alone cannot distinguish them. Trusted exact slot metadata preserves the Kotlin type,
  including a nested `Set<T>` versus `Collection<T>`.
- **A genuine C# assembly's `IReadOnlyList<T>` / `IList<T>` / `IEnumerable<T>` stays a BCL interface** — it was never a
  Kotlin `List`, and it has a DIFFERENT member surface (`.Count`/`.Add`/`.IndexOf` vs Kotlin `.size`/`.add`), so
  façade-free interop keeps direct BCL member access. This is why the reverse map is DotKt-gated and **not** universal
  like `System.Int32→kotlin.Int` (which is safe universally because the CLR type and member surface are identical).

### Native CLR enumeration

Native `System.Collections.Generic.IEnumerable<T>` values support Kotlin `for` directly, including interface-typed
parameters and API returns. No eager array conversion or extra adapter import is needed:

```kotlin
import System.IO.DirectoryInfo

fun inspect(directory: DirectoryInfo) {
    for (entry in directory.EnumerateFileSystemInfos()) println(entry.Name)
}
```

Enumeration evaluates the source once, obtains one enumerator, and requests elements lazily through
`MoveNext`/`Current`. Native exceptions propagate normally. Native source declarations retain their CLR types
rather than being rewritten to Kotlin `Iterable` or `Sequence`; iteration adds no new runtime classifier rules.
For a structural `iterator()`, DotKt uses the selected `GetEnumerator`, `MoveNext`, and `Current` declarations.
An unrelated explicit `IEnumerable` implementation does not replace them. When the selected factory also
implements the CLR enumeration slot, iteration keeps that slot's virtual dispatch. The cursor must fit in
a managed object, and its elements must be boxable by the Kotlin iterator.
A Kotlin override of the projected raw `iterator()` also supplies the non-generic CLR enumeration slot,
unless the subclass implements `GetEnumerator()` itself. A call to `super.iterator()` needs an accessible,
concrete base implementation: a private explicit `IEnumerable.GetEnumerator()` can be called through the
interface, but not as a base call. When no such base implementation is accessible, compilation fails.
The protocol does not add automatic `Dispose` on completion, exception or early exit.
For resource-owning enumeration, explicitly acquire the native enumerator and dispose it in `finally`;
the inherited non-generic `MoveNext` surface can be accessed as `System.Collections.IEnumerator`.

## 5d. Appendable is an operation contract

An `Appendable` slot can hold a CLR string builder or a Kotlin implementation.
A string is not appendable. Calls use the selected operation and return its
actual result, which need not be the receiver. Native APIs declared to accept
a `System.Text.StringBuilder` still require that concrete type.

## 5e. Enum classes have two CLR shapes

- A **basic** `enum class` (constants only, no ctor params / methods / per-entry bodies) → a **real CLR `enum`** —
  ideal for .NET interop (usable in C# `switch`, attributes, etc.).
- An **explicit** `@kotlin.clr.ClrEnum` declaration is also a real CLR enum. It has exactly one non-property
  compile-time constructor parameter of type `Byte`, `UByte`, `Short`, `UShort`, `Int`, `UInt`, `Long`, or `ULong`;
  every entry supplies one distinct in-range constant. That parameter emits no constructor, field, or property. The
  chosen Kotlin type becomes the exact CLR underlying type, while Kotlin `ordinal`, `values()`, and exact-name
  `valueOf()` continue to follow declaration order rather than numeric order. Generic `T : Enum<T>` ordinal reads use
  the compiler-stamped declaration ordinal rather than recovering it from CLR FieldDef or `Enum.GetValues` order.
- A **rich** enum (constructor params, methods, per-entry bodies) → a **singleton-field class** (one static readonly
  instance per entry, with real properties/methods; `name`/`ordinal`/`values()`/`valueOf()` synthesized).
- Kotlin enum comparisons use declaration order for all three forms, including through generic bounds and callable
  references. The shared `Enum<E>` value view is CLR `object`, since neither a CLR `System.Enum` base nor one generic
  comparison constraint can cover both native enums and singleton classes. Source bounds remain in Kotlin metadata;
  singleton classes implement a compiler-owned comparison face using their declared ordinal field, independently
  of any user-authored CLR `IComparable` implementation.
- In Kotlin-to-Kotlin DLL round-trips, declared enum entries are restored as enum entries for both
  basic and rich enums, including exhaustive `when`. Basic and explicit `@ClrEnum` carriers
  preserve names, physical values and declaration ordinals. A rich enum carrier identifies its
  entries and synthesized members without turning the emitted singleton class into a CLR enum.
  An authored `toString()` override retains virtual dispatch, including through `T : Enum<T>`;
  it does not change `name` or `ordinal`.
  Generic and star-projected `name` reads and property references use the same declaration name, independently
  of virtual rendering.
  An explicit `super.toString()` executes the selected base implementation; the `Enum` base returns the stored
  declaration name without redispatching to the authored override, including for entry-specific subclasses.
- A projected **.NET** enum retains its nominal CLR enum identity and exact native literal values.
  Unlike distinct Kotlin-authored entries, native aliases with the same underlying value compare equal
  and cannot be distinguished by equality or separate `when` branches. The CLR can also supply
  values that have no declared entry.
- Imported native enum `ordinal`, `values()` / `enumValues`, and Kotlin comparison operations follow the visible
  FieldDef declaration order projected by dll2klib, not CLR unsigned numeric sorting. Values lists retain aliases
  in that order, but equal native alias bits have the first matching declaration's ordinal and compare equal.
  No wrapper or integer API replaces the native CLR enum type. An undeclared native bit pattern has ordinal `-1`.
- `E.entries` and `kotlin.enums.enumEntries<E>()` share one cached, immutable `EnumEntries<E>` list per enum type.
  They are ordinary list values, including across DLL argument/return boundaries; `values()` still returns a fresh
  array. The entries list preserves declaration order and every native alias slot. Equal native aliases therefore
  have the same first `indexOf`, while `lastIndexOf` returns the last matching slot, as for any Kotlin list.
  A generic runtime lookup consumes the exact enum declaration/API metadata; NativeAOT or trimmed builds emit
  `DOTKTENUM001` because that metadata must be preserved. JSON carrier parsing itself does not use a reflection-based serializer.
- Kotlin `E.valueOf(name)` and `enumValueOf<E>(name)` accept one exact declared entry name, including for
  projected native enums and generic calls. Numeric strings, extra whitespace, case changes, and combinations
  are not alternate entry names. Explicit calls to CLR `System.Enum.Parse` retain CLR parsing semantics.
- A referenced CLR enum carrying the target core library's exact `[System.Flags]` attribute additionally exposes
  typed `or`, `and`, `xor`, `inv`, and `contains` operations. Every non-Boolean operation accepts and returns that
  exact enum type, including unnamed and unknown bit patterns; distinct enum types never mix. `flag in value` means
  `(value and flag) == flag`, so the zero value is contained in every value. `inv()` is truncated to the enum's exact
  signed or unsigned 8/16/32/64-bit underlying width. Binary operations evaluate the receiver before the argument,
  once each; Kotlin's reversed `in` surface therefore still evaluates the flags value before the requested flag.
  Bound and unbound callable references retain the same behavior. The contract also round-trips for a DotKt
  `@ClrEnum` carrying `[Flags]`; a same-name user attribute is not sufficient.

## 5f. `value class` is a real wrapper class — never erased

The OPPOSITE of Kotlin/JVM: a `value class Money(val amount: Int)` is emitted as an **ordinary reference
class** (an ordinary accessor-routed property — §5h — plus synthesized `equals`/`hashCode`/`toString`) — no inline-class erasure, no
mangled `-impl` statics, no .NET `struct`. Structural equality survives; what is lost is the value-ness itself
(identityless-ness is not enforced). Kotlin/CLR does not require the JVM-specific `@JvmInline` opt-in annotation.
See §10.3 for the round-trip view.

With `-Xfull-value-classes`, full value classes likewise use reference classes. Their fields are
ordinary properties, not a list of inline storage slots. A base initializer can observe a
derived value class's constructor properties through virtual dispatch. The option is not
enabled by default.

### Reflecting Kotlin types

`typeOf<List<String?>>()` returns a `KType` with the `List::class` classifier and one
invariant argument whose classifier is `String::class` and whose `isMarkedNullable` is true.
The same information crosses a separately compiled `inline fun <reified T>` call: it describes the
Kotlin type, not the CLR type used to store the value. Star projections have no argument type.
This does not add runtime discovery of arbitrary declaration members or type-use annotations.

## 5g. `KClass.simpleName`/`qualifiedName` report Kotlin names for the statically-known `::class` case (#138)

`T::class` produces a native `System.Type` token (`Foo::class`→`typeof` = an UNBOUND
`classRef`; `x::class`→`GetType()` = a BOUND `getType`, reflecting the value's runtime class). **Kotlin contract
(restored):** the NAME accessors report the Kotlin name — not the .NET reflection name — whenever the receiver's Kotlin
type is **statically known**. bir2cir `KClassMemberBinding` runs BEFORE `BirTypeLowering`, so the receiver's type slot is
still a pure Kotlin FQN token (`kotlin.Int`, `kotlin.String`, a user FQN); the pass **const-folds** the accessor straight
off it — `qualifiedName` = the FQN verbatim, `simpleName` = its last `.`-segment. No CLR→Kotlin reverse table is needed:
the Kotlin identity is still in hand. It folds two cases:

- **Unbound `classRef`** (`Int::class`, `Foo::class`, a generic `Box::class`, a reified `T::class` after inline-splice):
  foldable for a named non-local type — the token IS the literal type. `Box::class.simpleName` = `"Box"` (class literals drop type args).
- **Bound `getType`** on a **known-final builtin** — the primitive tower + `String` (`1::class`, `"x"::class`). A final
  type has no subtypes, so the runtime class == the static type carried on the argument's `sty`/`type` slot; the fold is
  sound (and gated to a side-effect-free `const`/`local` receiver so no evaluation is dropped). `1::class.simpleName` =
  `"Int"`; `1::class.qualifiedName` = `"kotlin.Int"`; `"x"::class.qualifiedName` = `"kotlin.String"`.

The old **backtick-mangled** (`IList\`1`) and `null` outputs are gone for these statically-known cases: they arose only
from reading `Type.Name`/`.FullName` at run time, which the const-fold no longer does.

**Framing:** Kotlin-contract restoration — `KClass.simpleName`/`qualifiedName` carry the Kotlin KDoc contract ("the name
as declared in source code"), so reporting the Kotlin name (not `Int32`/`System.Int32`) honors the contract by default.

**Dynamic Kotlin classifiers:** `value::class` evaluates its receiver once and uses its runtime class. For a Kotlin
generic declaration with an existential interface, its constructed CLR types and that interface identify the same
Kotlin classifier. Thus `Box(1)::class`, `Box::class` and `typeOf<Box<String>>().classifier` compare equal and can
be used interchangeably as map keys, including across DLLs. Its stored `KClass` reports the source name, not the
physical interface name. A reified `T::class` for the same declaration yields the same key. Reading annotations
uses the declaration, not its implementation interface. A local class has no qualified name and an anonymous
object has no simple name either. A subclass still reports its own class; classifier metadata is never inherited.

An imported native generic's class literal identifies its open CLR definition in the selected reference assembly,
in ordinary expressions and in annotations. The value representation of a star-projected instance is unrelated.

Collection class literals identify Kotlin declarations, even when those declarations share CLR storage.
For example, `List::class`, `Set::class`, `Map::class` and `Any::class` are four distinct keys.
The classifier returned by `typeOf<Map<String, Int>>()` is the same key as `Map::class`; this also holds
in a separately compiled reified function. A collection token's `isInstance` checks Kotlin membership,
not whether the value fits in an Object slot. A dynamic `value::class` for a native collection
retains its closed CLR type, so passing that token back to a CLR generic API preserves its actual type arguments.

This does not change a CLR `GetType()` call or erase generic arguments from unrelated native CLR types. For dynamic types with
no Kotlin classifier association, names still come from CLR reflection. For example, a nested CLR type can report
`Outer+Inner` and an `Int` passed as `Any` can report `System.Int32`.

Ordinary `KClass<T>` values use Object slots: native tokens and Kotlin implementations retain their original
identity, without wrapping. Type arguments remain in Kotlin metadata rather than becoming arguments of Object.
When a call to `lookup<T>(key: KClass<T>)` captures `T` from a `KClass<*>`, the CLR method receives
the represented type for a native token, or the declared `KClass<T>` argument for a Kotlin implementation.
The implementation's own class and its other generic parameters do not determine `T`.
Declaration-owned classifiers and nominal interface slots also preserve `KClassifier`, `KAnnotatedElement` and
`KDeclarationContainer` membership. A CLR-only binding carrier names the unchanged common `KClassifier`
declaration explicitly. Name/isInstance accessors dispatch to either the native type or the selected Kotlin
implementation. Native annotations can be read; reflective enumeration of native callable members remains
unimplemented. This is not full Kotlin reflection or a new semantic runtime-type witness.

The CLR extensions `kotlin.reflect.full.isInterface` and `companionObjectInstance` query the declaration,
not the storage used for a star projection. For example, `Box::class` and `Box(1)::class` can share a CLR
interface token yet both report a class and return the same Kotlin companion singleton. For a CLR alias the
token reports the represented CLR declaration kind: `Annotation::class` and `Any::class` represent the same
`System.Object` token, so neither reports an interface. The stdlib links unambiguous aliases such as `Int`
to their Kotlin companions. A token shared by several exported aliases cannot identify one companion,
and returns null, as does an unrelated native type. A static companion block alone creates no
singleton. A user implementation of `KClass` without a represented CLR type cannot answer these
declaration queries; both throw `UnsupportedOperationException`. Neither query changes Kotlin classifier
equality or the result of casting the raw token to `System.Type`.

## 5h. An auto-property's backing field is a compiler-generated `<Name>k__BackingField` (#228)

An **accessor-routed** Kotlin property becomes a real CLR property (`Name` + dedicated
getter/setter methods); its storage is
emitted as a non-public field named **`<Name>k__BackingField`**, stamped
`[System.Runtime.CompilerServices.CompilerGenerated]` — the same convention and attribute `csc` uses for a C#
auto-property. Kotlin/JVM instead names the field after the property, which on the CLR would put a property and a field
of the SAME name on one type: reflection-driven .NET libraries group candidate members by name and cannot resolve that
pair (Newtonsoft's `SerializeObject` silently returned `{}`, and the round-trip back threw).

Accessors normally use `get_Name` / `set_Name`. A native base override keeps the selected CLR accessor name,
even when a Kotlin function would otherwise take that same signature. The function is still called by its
original name in Kotlin, but its CLR MethodDef has a distinct name;
when it implements a distinct interface slot, the implementation is mapped explicitly. A freely named accessor
that collides with a reserved function name may itself receive a distinct physical name instead.
The CLR Property row identifies its actual MethodDefs through MethodSemantics, not their spelling.
Same-kind declarations that become identical only after CLR erasure use the same declaration-identity allocation.

**Framing:** interop-first, CLR-native. The name is un-writable in Kotlin: even backtick-quoted, the frontend rejects
``var `<Value>k__BackingField` = 0`` with *"name contains illegal characters: <>"* — so it can never collide with, or be
referenced by, a user declaration; and it is derived from the property name, so two properties never share one. The
rename lives in `bir2cir` (the layer that owns the Kotlin↔CLR representation); kotc keeps emitting the pure Kotlin
identity.

"Accessor-routed" is the exact scope, and it is **wider than "default accessors"**: a property that has a backing field
*and* a custom accessor (`val p = 7; get() = field + 1`) still emits a CLR property, so its storage is renamed too.
Only a property whose storage **is** the user-visible member emits no CLR property and therefore keeps its plain field
name: `const`, a delegated property's `p$delegate`, a field-routed companion/top-level `val`/`var` (a static field),
and the `@ClrField` opt-out (§5f-adjacent: `@ClrField` deliberately emits a plain public field instead of a property).
An ordinary `lateinit var` exposes a typed CLR property, not a public field. Its private backing slot is
`object`: null means uninitialized, and assigned CLR value types are boxed. The getter checks initialization before
casting or unboxing to the declared type, so `lateinit var value: T` works for both `T = Int` (including zero) and
reference types. Kotlin and C# assignments and callable-reference writes use the same typed accessors. C# cannot
take the property or its private backing slot by `ref`/`out`; no native `T` field is exposed for this property.
This representation is specific to lateinit, not a change to ordinary generic backing fields or native CLR fields.
`@ClrField` cannot be combined with `lateinit` and produces a compile error.

`this::value.isInitialized` checks that selected declaration's storage without invoking its throwing getter. Kotlin's
frontend restricts this query to a property literal with lexical backing-field access; arbitrary saved references
and external properties do not acquire a reflective initialization API. Receiver expressions are evaluated once.
Reading an uninitialized slot throws Kotlin's `UninitializedPropertyAccessException`, with the Kotlin source
property name in the message. The stdlib deliberately retains upstream's `DEPRECATION_ERROR` on naming that exception
type in common source; callers should normally catch a public supertype rather than depend on that implementation type.

## 5i. A context parameter is an ordinary POSITIONAL parameter (`[__self?] + contexts + regulars`)

Kotlin has four `IrParameterKind`s; DotKt gives each exactly one physical form:

| kind | physical form |
|---|---|
| `DispatchReceiver` | the CLR call receiver (`this` in the body) — never a parameter slot |
| `ExtensionReceiver` | a leading parameter explicitly marked as the extension receiver |
| `Context` | an ordinary positional parameter |
| `Regular` | an ordinary positional parameter |

So the emitted parameter sequence of ANY declaration is **`[extension receiver?] + contexts + regulars`**. The
receiver's physical name is an implementation detail; its explicit role marker is authoritative and the name is
freshened if a value parameter is itself named `__self`. `context(s: Scale) fun String.deco(a: Int)` conventionally
emits `deco(string __self, Scale s, int a)`.

The declaration's parameters, the call's arguments, the inline argument count, and the default-argument positions
all use this sequence. Inline payloads are selected by declaration ID. A layer that
counted only the regular parameters on one side of a call produced a short argument list against a longer method —
`InvalidProgramException` at run, or (for a generic context type) a silent `null` argument.

A **property** with context parameters is the same rule applied to its accessors: `context(s: Scale) val gauge`
emits `get_gauge(Scale)`, and `context(s: Scale) val Int.bumped` emits
`get_bumped(int __self, Scale)`. A TOP-LEVEL one is a pair of getter/setter statics on the
file class and no CLR property at all; a MEMBER one additionally gets a
CLR property whose accessors take those arguments — a *parameterized* property, exactly as a member extension
property (`class C { val T.p }`) already produced. Reflection therefore reports one index parameter for it, which is
why dll2klib's `this[i]` indexer probe has to exclude an extension-receiver / context slot rather than take the first
one-parameter property it finds.

**Deviations, both deliberate:**

- **No non-null precondition is emitted for a context parameter** (§6's `#6` precondition family). A context
  argument is resolved by the frontend from a value already in scope, so a Kotlin caller cannot pass null; this
  matches the existing treatment of receivers, which are also unchecked.
- **The extension receiver precedes the contexts**, where Kotlin's own function-type layout puts contexts first
  (`context(A) B.(D) -> E` is `@ExtensionFunctionType Function3<A, B, D, E>`). The two orders coexist without ambiguity because they are
  different surfaces: a *declaration* is `[extension receiver] + contexts + regulars`, a *function type / lambda* keeps
  Kotlin's `contexts + receiver + params` (it must — that layout IS the `FunctionN` type argument order, and the
  delegate has to match it).

Cross-module, FIR records context parameters; `[KotlinDotKtAbi]` carries only residual slot roles (see §6) so a consuming Kotlin module restores
it AS a context parameter. Without that distinction the same physical method would surface as a plain leading value
parameter and `with(scale) { scaled(5) }` would have to become `scaled(scale, 5)` — a Kotlin **source** break at
the module boundary, which is the one thing the round-trip metadata exists to prevent.

### A context FUNCTION TYPE carries its arity as a separate fact

`context(A) B.(D) -> E` is physically `@ExtensionFunctionType Function4<A, B, D, E>` — **contexts first, then the
receiver, then the value params** — and fir2ir ERASES which leading arguments were contexts: at IR level it is
*identical* to `B.(A, D) -> E`. Kotlin treats them as the same type; on the JVM only `@kotlin.Metadata` tells them
apart, and DotKt emits no `@Metadata`.

That erasure was a silent miscompile across a module boundary. bir2cir stamped `[KotlinExtensionFunctionType]` from
the presence of a receiver and dll2klib promoted the delegate's FIRST argument to the restored receiver — but that
argument is the CONTEXT. A consumer of `fun evaluate(f: context(Box) Box.() -> Int)` saw `Box.(Box) -> Int`; a bare
lambda still compiled (its one ordinary parameter became the unused implicit `it`), and at run `this` bound to the
context. `evaluate { this.n }` returned the context's field instead of the receiver's, with no diagnostic anywhere.

So kotc CAPTURES the arity from FIR before fir2ir drops it (`kotc.frontend.ClrContextFnTypes`, keyed by the
declaration slot's source range) and carries it as the slot fact `ctxFnType` / `retCtxFnType`. When the selected
function type lacks the count, bir2cir records it in `[KotlinDotKtAbi]`, and dll2klib restores the leading N
arguments as contexts in the reference KLIB. The selected type's structural receiver supplies its own annotation;
the slot's function-receiver flag supplies a receiver only when the selected type does not. The context count is a
SLOT fact rather than a field of the type node because a type node is rebuilt by a dozen lowering passes, any of which
would drop it — the same reason `suspendFnType` is one.

For `@ClrField`, the property has no CLR accessor to carry the count. The same slot fact attaches to the actual
field and is restored when that FieldDef is projected as a Kotlin property, without changing its CLR signature.

A lambda LITERAL of such a type needed one more thing: its receiver had to become reachable. A lambda's receiver
parameter is the anonymous `<this>`, and the lifted static / closure `invoke` had nothing to bind the body's `this`
to — so it fell through to `{k:this}`, which is the ENCLOSING instance or nothing at all. That was already broken for
the context-FREE form (`val f: Int.(Int) -> Int = { d -> this + d }` threw a NullReferenceException), and once
contexts joined the physical sequence the same `this` began reading physical slot 0 — the CONTEXT — and returned a
wrong number instead. The lift now mints a name for the receiver parameter and binds `this` to it for the body
emission, exactly as the inline splice carrier already did; both shapes (non-capturing static lift and capturing
closure) are covered, with and without contexts.

Limits of the carrier, all of them "the slot degrades to a plain function type", never a wrong arity:

- It holds ONE arity per declaration slot, so a context function type NESTED inside another type
  (`fun use(xs: List<context(Ctx) () -> Unit>)`) is not carried.
- The fact is keyed by the slot's file path and its END source offset — the one offset FIR and IR always agree on (a
  leading comment moves FIR's start off IR's; nothing moves the end). A declaration whose IR range is not the source
  range therefore carries nothing: measured cases are a data class's GENERATED members (`component1`, `copy` — fir2ir
  gives them `UNDEFINED_OFFSET`) and DELEGATED members (`class C(d: I) : I by d` — `SYNTHETIC_OFFSET`, and they are
  scope-generated rather than declared). A default SETTER is in the same family and IS carried, by falling back to its
  property's fact: the setter's parameter type is the property's type.
- Only DECLARATIONS are recorded — classes, members, parameters, accessors — never a body, an initializer or a default
  value. That is a correctness requirement, not an optimisation: a callable nested in an expression body ENDS where its
  enclosing declaration ends (`fun f(block: context(A) (context(B, C) () -> Unit) -> Unit = { }) {}`), so recording
  both would put two different arities on one key. Nothing inside a body is ever looked up, so nothing is lost.

Kotlin itself rules out the shapes this projection could not express: a callable reference to a context function, a
context parameter on a constructor, a *delegated* context property, and a *field-backed* context property are all
frontend errors, so no emitted form has to exist for them.

## 6. Consuming a DotKt assembly AS KOTLIN — what rides metadata vs. needs an attribute

When another `.ktproj` consumes a DotKt assembly, the Kotlin facts with **no native .NET representation** are carried
by `DotKt.Runtime.CompilerServices` attributes and restored on the consumer's FIR; the rest round-trips through plain
.NET metadata. Those attributes are **compiler-EMBEDDED** into each emitted assembly (internal types, like csc's own
`NullableAttribute`/`IsReadOnlyAttribute`) — they are metadata-only, never executed, so they don't live in a referenced
runtime.

| Kotlin construct | carrier |
|---|---|
| Kotlin `typealias`, including an actual alias | The private `DotKt.KotlinMetadata` resource retains the actualized declaration, original visibility, alias-owned parameters, underlying and expanded Kotlin types, and annotations. An alias has no CLR TypeDef or facade; `is`, `catch`, construction and calls use the expanded type's existing runtime identity. Alias-only packages survive DLL-to-KLIB projection. The stdlib frontend KLIB remains authoritative; stdlib-marked DLLs are not projected a second time. |
| `infix` / `operator` | FIR function flags in the `DotKt.KotlinMetadata` resource |
| `suspend` (a `suspend fun`) | FIR modifier and logical result; `[KotlinDotKtAbi]` identifies lowered entry points and any result difference. |
| source function overload priority | FIR carries `@kotlin.internal.LowPriorityInOverloadResolution`. A lowered entry with no corresponding source needs its own priority decision. |
| a `suspend (…) -> T` **function TYPE** | The linked FIR occurrence gives the source type even when the CLI slot is `object`. An ABI slot can refer to that occurrence; a distinct physical view must retain its own type. |
| top-level functions | FIR identifies a top-level declaration; `[KotlinDotKtAbi]` identifies the generated file facade itself. A linked method alone does not determine the role of its declaring TypeDef. The CLR facade is normally named `<File>Kt`. When that name belongs to a Kotlin classifier in the same assembly, the facade uses `<File>Kt_DotKtFile`, appending `_` until the name is free. This does not change Kotlin source names. A module-local token in the `DotKt.KotlinMetadata` resource links each restored declaration to its exact physical MethodDef, including same-name overloads in different file facades and Kotlin signatures that share one erased CLR signature. Calls use the selected CLR signature, including its modifiers. |
| a Kotlin `companion object` | `kotc` preserves its semantic declaration; `bir2cir` creates a singleton carrier whose source owner/name/visibility come from the linked FIR declaration and links it using the physical owner's `KotlinCompanionInstance` attribute. `dll2klib` validates the exact link and writes the standard KLIB `companion_object_name` and nested-class link; no CLR suffix/name heuristic is used. |
| `inline` (with a lambda) | `[KotlinBody(-1, "bir-msgpack/1", bytes)]` (only for cross-module non-local return; see §3) |
| a **context parameter** (`context(s: S) fun f()`) | The selected FIR declaration gives the context parameters; the ABI records only a non-direct physical placement or an unlinked role. |
| an **extension receiver** (`fun T.f()`) | The selected FIR receiver, not a parameter's spelling, determines the role. A companion extension may need an ABI edge when there is no CLI receiver parameter. |
| **reference-type nullability** (`String?`) | **.NET's own NRT** `[Nullable]`/`[NullableContext]` (§9) — readable by C# too |
| `final`/`open`/`abstract` | **none** — ride .NET virtual-ness |
| source visibility differing from CLR accessibility | Visibility on the linked FIR declaration (or an unlinked ABI visibility delta) preserves Kotlin access independently of the public CLR ABI needed by `@PublishedApi internal` declarations. A property retains its accessor visibility as well; a public physical member does not grant ordinary Kotlin source access. |
| generics, `reified` | FIR records reified parameters; `[KotlinDotKtAbi]` records physical nullable-witness indices (§2) |
| parameter names (named-argument calls) | emitted via `DefineParameter` (were dropped before; not a FIR limitation) |

Deep dive: `docs/design-kotlin-metadata-attributes.md`.

### Frontend-selected overloads remain authoritative after CLR erasure

Kotlin may distinguish two callable declarations that the CLR cannot distinguish by signature. This includes
top-level extensions and independently introduced member slots. For example, distinct `Map<K,V>` value
applications project to `object`, while `String` and `String?` both project to `System.String`.
FIR nevertheless selects one exact Kotlin declaration at every call,
property access, and callable reference.

`kotc` writes that selected declaration identity into BIR. `bir2cir` lowers an isolated signature projection to find
the declarations that actually collide. An explicit function/accessor `@ClrName` on the declaration introducing a
slot is authoritative, whether or not a collision occurs; function/accessor `@JvmName` has the same physical effect.
Open and abstract declarations may introduce a name. Overrides, including implementations of interface members,
cannot repeat or replace it. Accessors follow their property's override relationship. Kotlin callers still use the
original Kotlin name. A class override inherits its selected class slot's CLR name, and an implementation of several
differently named interface slots preserves each interface mapping.
Freely named MethodDefs retain their
preferred name unless the final signatures collide. A disambiguated method is selected by declaration identity;
irreconcilable fixed slots or explicit names are not silently renamed.
Declarations and uses follow the same authoritative identity map, never a fresh search of the erased overload set.
A declaration in an erased collision set additionally carries its pre-erasure Kotlin parameter and return types in
`[KotlinDotKtAbi]`; the FIR metadata supplies the original overload set and points to each exact MethodDef. The set includes pairs that live in different file facades and therefore do not collide as CLR
MethodDefs: dll2klib merges those facades back into one Kotlin package. Ordinary declarations continue through their
existing specialized metadata paths. Older compiler-produced artifacts are not inferred or repaired.

Independent overloads distinguished by method-type-parameter upper bounds or Kotlin nominal parameter types can
retain the same physical name even when their value parameter types erase identically. For example, `Iterable<T>`
and `Sequence<T>` both project to CLR `IEnumerable<T>` without becoming the same Kotlin declaration. In that
collision set, `bir2cir` represents the distinguishing source types structurally with compiler-private nominal
signature types and places them in optional custom modifiers on the corresponding
parameter. These types describe declaration identity, not values: they do not replace generic arguments, impose new
runtime constraints, or change parameter storage. Their structural names are deterministic within the authoritative
source owner's naming domain, so unrelated producers do not introduce identical private TypeDefs; declaration order
does not choose a winner. Nullable reference wrappers are not signature discriminators. These temporary physical
capture facts are removed before serializing a source-level inline carrier.

This extends the explicit-naming contract for distinguishable source signatures without modifying their CLR value
representation. The same rule is applied to the selected suspend cold entry and its calls. Kotlin consumers recover
the original nominal types and bounds from metadata and link
the exact selected MethodDef across DLLs. C# overload resolution does not use these modifiers to distinguish the
otherwise equal signatures; a C# caller can therefore require distinct explicit `@ClrName` names. Ordinary CLR APIs
are not projected into a different Kotlin type by this rule.

Two explicit names cannot reserve the same signature, even when Kotlin distinguishes the parameters
by nullability. An override must continue to implement its selected slot; a derived declaration cannot independently
rename a fixed class override to escape a collision. `ilemit` receives the completed signatures and names and rejects duplicates, never applying
a late `$dupN` repair or reselecting an overload.

## 7. Default arguments — a two-tier rule (native metadata, else a carried BIR expression)

For binary callers, `@IntroducedAt` requests forwarding overloads for earlier versions of a declaration.
Kotlin's common IR pass groups parameters by version and calls the selected original with omitted arguments.
These extra CLR entry points are not additional candidates when importing the library into Kotlin.

Kotlin's default arguments use the scope of the declaring callable. Kotlin/JVM implements this with a synthetic
`f$default(…, mask)` dispatcher. DotKt instead binds omitted arguments **positionally at the call site**.
When the parameter's own CLR type can carry a `[DefaultParameterValue]` constant, it uses native default metadata;
otherwise Kotlin supplies the value through a default carrier. Filling is
POSITIONAL: an omitted middle default keeps every later provided argument in its own parameter slot, so
default-omission works **everywhere** — trailing, named-middle, reordered, and mixed with a trailing lambda
(`list.joinToString("-") { … }`, `str.substringAfter("=")`, `p.copy(field = x)`), not only cross-module.

- **Tier 1 — YES (native).** A primitive/char/bool const on its primitive param, a `String` const on a `String` param,
  or a `null` const on any reference/nullable param → the parameter is emitted `[Optional]` + `[DefaultParameterValue(const)]`.
  ilemit's `EmitDefaultArg` fills the omitted arg from that metadata, and **C#/VB/F# consumers get the default natively**.
  Works for named-middle and reordered omission (`greet("C", punct = "?")`, `box(1, c = 9)`, `Pt(y = 4)`).
- **Tier 2 — NO (a carried BIR expression).** The prime cases are a `String` const on a `CharSequence`/interface-typed
  param (a string constant cannot sit in a `[DefaultParameterValue]` on an interface type) and **any non-constant
  default** — a call (`= emptyList()`), an empty lambda (`= {}`, the Avalonia `configure: Panel.() -> Unit = {}` idiom),
  a receiver-reading default (`= this`). Such a parameter is emitted **REQUIRED** for a C# consumer (no `[Optional]`); a
  **kcc** consumer instead sees it OPTIONAL, because dll2klib surfaces the indexed default carrier with a
  `nonConst` default marker so the frontend accepts the omission (#146). The carrier's **CLOSED** BIR sub-tree is
  stored in the compiler-generated `DotKt.Runtime.CompilerServices.KotlinBodyAttribute(index, codec, byte[] content)`.
  It carries either a call to the declaring evaluator or the expression to splice. For a spliced default, a
  non-capturing lambda default, whose `newDelegate` would point at a library-LOCAL lifted method, is carried as a
  `{"k":"defaultCarrier","expr":…,"lifted":[…]}` envelope embedding that method so it is self-contained (kotc detaches
  the dead method from the library dll). kotc states `defaultBir: {index, body}`; bir2cir selects the physical carrier
  and uses the shared BIR codec. Capturing closures, SAMs and suspend lambdas need no lifted-declaration
  envelope: their construction nodes carry their capture descriptors, construction values and synthesis facts.
  A mutable local that the default captures lives in the producer's generated cell. Each consuming call site allocates
  a fresh instance of that cell, selected by its published constructor identity, so it agrees with any producer
  object literal that captures the same local; an inline body's cells are linked the same way.
  For a CROSS-MODULE call kotc emits a POSITIONAL `{"k":"defaultArg"}` placeholder for each omitted arg of such a
  callee (so a later provided arg keeps its slot), and `bir2cir.DefaultArgSplice` — integrated into the recursive
  **PHASE 1** inline/default traversal (before owner attribution / text storage lowering / type-lowering, so the spliced RAW
  expression re-lowers in THIS app's context) — reads the default from its selected Kotlin declaration or CLR
  MethodDef. An inherited default can have a different declaring owner from the call target. It replaces each
  placeholder in place by array index (matching the `@KotlinDefault` stamp
  index), RE-HOISTING a `defaultCarrier`'s lifted method into the consumer's file class under a fresh per-splice name.
  Every read of the callee's scope is explicit: an earlier value parameter carries
  `{"k":"defaultArgParam","idx":N}`, while a receiver carries
  `{"k":"defaultArgReceiver","kind":"dispatch|extension|enclosing"}`. The consumer binds each kind to the matching
  call-plan value: an instance-call receiver, an extension argument, or an inner constructor's hidden enclosing
  argument. Ordinary `{"k":"this"}` inside a carried closure/SAM/suspend-lambda remains that synthesized object's own
  receiver and is never rebound. For a SAME-MODULE call kotc has the real default IR. It emits the same omitted
  slot for a declaration-owned default; caller-owned defaults can still expand directly.
  An inner constructor evaluates its declaration-owned default on the actual enclosing instance, which owns
  its captured generic arguments even when the caller sees a star-projected view. A
  **C#** consumer sees a required parameter and passes it explicitly. A function with ≥1 Tier-2 parameter carries
  `@KotlinDefault` on ALL its defaulted parameters, so a run of omitted params that interleaves Tier-1 and Tier-2 fills
  contiguously from one source. Example — `Iterable.joinToString`: `limit: Int = -1` is Tier 1;
  `separator`/`prefix`/`postfix`/`truncated` (`CharSequence = "…"`) and `transform (…)? = null` are Tier 2, so
  `list.joinToString("-") { … }` fills the omitted CharSequence defaults by positional splice (kcc) — keeping the
  trailing `transform` lambda in its own slot — or requires them (C#).

A directly expanded SAME-MODULE default that references the callee's own scope — an earlier VALUE parameter (`b: Int = a * 10`, a
constructor's `h: Int = w * 2`), the RECEIVER (`= this`), or an ENCLOSING INSTANCE
(`inner class In(val x: Int = outerProp)`, also from a member of an inner class) — is inlined at the omitting call
with each such read **bound by symbol** to THIS call's expression for that value: the filled argument for a parameter,
the call's receiver for the receiver, and for an enclosing instance the constructor call's dispatch receiver (a member
call, and each further level, through the `__outer` capture field). That is the `$default` scope, applied at the
emitted-JSON level. Binding by SYMBOL (rather than rewriting the emitted `this` token) is what keeps a substituted
expression that itself contains `this` — `c.m(this.k)`, or the receiver bound for an enclosing instance — from being
re-pointed at the call's receiver. The **same** filling pass serves every Kotlin call site — a function call, a `new`,
an array ctor, a lifted local/class `new`, a `: this(…)` / `: super(…)` **constructor delegation**, and an **enum
entry**'s `NAME(args)` (including a per-entry body's base call) — so a class, data class, secondary constructor,
delegation or enum entry omits such a default exactly as a function does. (A .NET-interop call shape fills nothing
here: `[DefaultParameterValue]` is native metadata and ilemit's call path backfills it.)

**Every value a call supplies is evaluated exactly once, in Kotlin's order — same-module and cross-module alike.**
Kotlin evaluates the receiver, then each supplied argument, then the callee's defaults, and DotKt reproduces that
literally: at any call site where a fill can give one of those values a second reader, kotc emits the call's
**evaluation plan** — the values in that order, each a BINDING, with every reader a pure READ of it
(`docs/bir-cir-spec.md` §2.7). The readers are the call's own receiver and argument slots, an inner-class `new`'s
enclosing-instance argument, each spliced same-module default, each field a cross-module data-class `copy`
reconstructs, and each `{defaultArgReceiver kind}` / `{defaultArgParam n}` token a `@KotlinDefault` carrier binds. So
`mkOuter().In()` runs `mkOuter()` once (the constructor and its default see the SAME instance); `f(next())` with
`b: Int = a * 10`
calls `next()` once however many defaults read `a`; `sideEffect().substringAfter(".")` — whose
`missingDelimiterValue: String = this` rides a cross-module carrier — evaluates `sideEffect()` once; and
`nextPair().copy(second = 9)` evaluates `nextPair()` once, not once per omitted field.

Order is never traded for storage. A value that turns out to need a local is materialised ahead of the call, so every
earlier value is materialised with it — `host().f()` logs the receiver before the default, `host().g(arg())` logs
receiver, argument, then default, and a byref-like argument at such a call keeps its position rather than being jumped.
A value that is free to re-read (a literal, an immutable local or parameter read) is spliced directly and needs no
local at all, so an ordinary call emits exactly what it did before. A by-reference argument (`byref(x)`) is an
ADDRESS rather than a value — no storage holds one — so what is pinned in its place is whatever its location is
computed from: `byref(mk().f)` evaluates `mk()` at the argument's own position and takes the address off that.

CLR `ref`/`out` consumes an exact typed location, not a converted Kotlin value. When a generic Kotlin value
uses a separate physical storage representation, a local passed by reference retains the selected CLR
parameter's element type for that local's storage lifetime. Ordinary initialization and assignments to it
are checked value conversions into that type; loading it into a Kotlin value slot converts the value back
as required. Neither an unchecked Kotlin cast nor a variance conversion relaxes the native location's type
requirement. Passing the same local twice preserves aliasing during the call, rather than using
copy-in/copy-out temporaries.
Narrowing a nullable reference local, such as a `String?` checked against null, does not change its
location: a write through `ClrRef<String>` updates that same local, including when it is captured.
A value-type local backed by CLR `T` and one backed by `Nullable<T>` have different locations
for this purpose. Passing either as a reference to the other is a compile-time error. A null
check narrows the value read from the local; it does not convert its writable storage.
A generic Kotlin backing field addressed by `ref`/`out` likewise keeps its ordinary CLR type-variable slot,
not the separate Kotlin value-storage companion. Its layout is fixed for the instance's entire lifetime,
including ordinary property writes before and after a native call; those writes check the exact field type.
Passing the same field as both `ref` and `out` addresses that one field, while getter/setter value conversions
do not convert or replace the managed reference.
Likewise, a supported `ClrRef<T>` parameter and live ref-return delegate retain their exact pointer element
type; only the values read or written through the pointer are converted. This rule does not require tracking
when the last native alias is used, and does not permit storing or capturing `ClrRef<T>` outside its supported forms.

A default is the CALLEE's expression evaluated in the CALLER's frame, so every type it mentions is closed against the
call site's instantiation — the omitted parameter's type, the owner of a member it reads off the receiver, a type
argument it passes on. Without that, `class G<T>(val v: T) { fun one(a: T = v) }` spliced into a non-generic caller
left `G`'s positional type variable naming a slot that frame does not have.

An **INLINE** call is no exception, even though its callee's body ends up inside the caller: the values it supplies are
bound at the call, and each read of one in the spliced body is a read of that binding. So a body that reads a parameter
twice, or in a loop, re-reads a local rather than re-running the argument; a body that never reads one still has the
argument evaluated; and a default the splice fills runs after every supplied value rather than in its parameter's slot
(§3). A filled default is the CALLEE's value — Kotlin evaluates it in the callee's scope — so it becomes a local of the
spliced block, which is where the call site's own bindings have already been evaluated ahead of.

The two call sites that ride a DECLARATION rather than an expression behave the same: a constructor **DELEGATION**
(`: this(…)` / `: super(…)`, and a per-entry enum body's base call) carries its plan on the constructor declaration and
evaluates it as the first thing the constructor does, ahead of the `this`/`base` call; an **ENUM ENTRY**'s `NAME(args)`
is an ordinary expression (its static initializer).

**Storage is a separate decision, made once and later.** A plan says which values exist and in what order; whether a
value needs a CLR local at all, and whether a coroutine state machine may keep that local in its frame or must promote
it to an instance field, is decided by liveness after every splice has run (§4d). No layer may answer the storage
question by declining to bind — that is what previously produced, by turns, a duplicated evaluation, a reordered call,
or an unloadable state machine. Where the CLR genuinely has no representation — a byref-like value that must SURVIVE a
suspension — the result is a compile-time error naming the value's source role ("the receiver of `copy`"), mirroring
C#'s CS4007; never a silent duplication or reorder.

The generated `copy` of a data class defaults each omitted parameter to the corresponding value on
the receiver. A differently signed authored `copy` overload uses its own ordinary defaults.
For imported declarations, including `Pair` from the stdlib frontend KLIB, kotc preserves
the omitted argument position; bir2cir reads the selected DLL declaration's `@KotlinDefault`
carrier just as it does for other imported defaults. The carrier retains the source member
identity and binds the read to the instantiated receiver's type frame. For example,
`nextPair().copy(second = 9)` evaluates `nextPair()` once, before the supplied argument.

A GENERIC callee's non-constant default closes its type frame at the call site too, like every other default. A
`@KotlinDefault` carrier holds the default as the CALLEE wrote it, so its type parameters ride it as positional type
variables; the splice substitutes this call's TYPE arguments into the materialized carrier before binding its
`{defaultArgReceiver kind}`/`{defaultArgParam n}` tokens — the same thing an inline body's splice does, and the
cross-module half of the rule kotc applies to same-module and external defaults. So
`fun <T> f(xs: MutableList<T> = mutableListOf())` omitted
from a consumer as `f<String>()` builds a `MutableList<String>`, not a `MutableList<Any>` holding the right values.

An exported ordinary default that needs the declaring scope evaluates there. Its carrier selects a compiler-generated
evaluator and passes only the receivers and earlier arguments the expression reads. Local omissions, including
those inside exported inline bodies, select that same evaluator. The original default's lambda or callable-reference
body stays in that lexical scope; the helper is not a Kotlin source declaration.

A read of a bound argument or receiver needs no evaluator. A composition of those values, constants, and fully
public calls also stays in the caller's evaluation plan. This preserves the selected type application as one
default supplies an input to the next, even when the declared parameter type is star-projected. Defaults of
non-exported declarations and inline defaults continue to expand in their existing scope. Annotation declaration
defaults remain metadata values, including exact class tokens.

## 7a. A call value NOTHING reads is still evaluated — unless evaluating it is genuinely unobservable

Kotlin evaluates a call's receiver and every supplied argument, in order, whether or not the callee uses them. The
emitted CLR call shape does not always have a slot for each of those values, and where it has none the value has no
reader at all. **The evaluation still happens.** The one exception is a value whose evaluation cannot be detected:

| Evaluating it is… | Kinds | With no reader |
|---|---|---|
| undetectable | a literal, `this`, a local read, a read of another value of the same call, a filled default, a class token | dropped |
| detectable | everything else — including a **static field** read, an **enum value** read, and an **instance field** read | evaluated into a local nobody reads |

The two entries that look like harmless loads and are not:

- **A static-field (or enum-value) read runs the declaring type's initializer.** On this backend that initializer is
  where a Kotlin top-level property initializer and an `object`'s body live, so it can print, throw, mutate global
  state, or simply happen at a different moment than the program expects. Skipping the read deletes that.
- **An instance-field read dereferences,** so it throws `NullReferenceException` on a null receiver — and a null
  receiver is reachable, because a platform type carries no null assertion (§9a). A throw is observable.

The cost of the rule is at most one unread local, and only at a call site that supplies a value the emitted shape has
nowhere to put — a rare shape, since a receiver and an argument normally each have exactly one slot.

**A parameter the CLR mapping maps AWAY is one of those readerless values**, and the rule is the same one: keep
discarding the value, never the evaluation. `HashSet(initialCapacity, loadFactor)` is mapped onto the capacity-only
BCL constructor because `System.Collections.Generic.HashSet<T>` has no load-factor concept, so the load factor's slot disappears — but
`HashSet<Int>(cap(), computeLoadFactor())` still calls `computeLoadFactor()`, still calls it after `cap()`, and still
propagates what it throws. Because the mapped-away argument is expressed as a plan binding nothing reads, the table
above decides it: the `HashSet(16, 0.75f)` literal idiom is dropped and costs nothing. Ordering is preserved where it
is observable, not textually — a capacity that is a literal stays in its slot and is therefore pushed after the load
factor's evaluation, which no program can tell apart.
Kotlin-owned `HashMap` and `LinkedHashMap` constructors retain both arguments and their evaluation order.

**An `object` qualifier splits on whether this backend gives it an instance**, and the split follows the same rule:

- A **real `object`** and every `companion object` have singleton storage. Loading it runs the object's body,
  which can print, throw or mutate — an observable evaluation. So it
  is evaluated where Kotlin evaluates it: **before every argument**. `O.f(side())` runs `O`'s initializer first, and
  if that initializer throws, `side()` has not run.
- An ordinary object's CLR singleton field is named `INSTANCE` unless an authored FieldDef already uses that
  label after backing fields have been placed. A true collision gives the synthetic field a reserved CLR name;
  it may then be accessible to C# only through reflection. Kotlin always uses the selected singleton FieldDef,
  including across assemblies, independent of its CLR label.
- `kotc` always emits one logical companion declaration. `bir2cir` gives it a compiler-reserved CLR carrier with one
  `$INSTANCE`; calls, defaults/inlines, callable/property references, value identity, and type uses all share that
  carrier. **The carrier never declares a generic parameter, and a companion is therefore one object no matter how its
  owner is instantiated** — `ReferenceEquals(Foo<int>.Companion, Foo<string>.Companion)` is true, and so is the shared
  state behind it. CLR static storage belongs to each closed constructed type, so the carrier is **hoisted** out of
  the generic owner's frame. An accessible owner normally has a
  top-level sidecar (`p.Foo$companion$Companion`); a restricted nested owner keeps the frame-free sidecar inside the
  enclosing CLR access scope. A non-generic owner keeps its nested carrier (`p.Host+$Companion`). The source-name
  accessor stays an ordinary CLR
  static field, of which a generic owner has one per closed instantiation, each initialized from that one singleton.
  Hoisting costs the carrier CLR nested access to the owner's `private`/`protected` declarations. Those edges are
  restored by the same lexical-access lowering as other cross-TypeDef accesses, so
  Kotlin's visibility rules are unchanged and no target member is widened to reach the companion.
- A basic CLR enum retains its enum representation and nested companion carrier. Its Kotlin companion round-trips,
  while the outer C# source-name accessor is deferred because a CLR enum cannot own its required type initializer.
- A projected .NET static holder still has no instance. There is no value to evaluate and the emitted static call has
  no receiver, so nothing is emitted at the qualifier's position at all.

The type initializer passes the singleton field by reference to the private constructor. After the
base constructor returns, the instance publishes itself to that field before its own property initializers
and `init` blocks run in source order. Reentrant reads on the initializing thread therefore see the
same object and its already-initialized state, including through other functions or default arguments.
The companion field remains CLR `initonly`; its address is taken by the declaring type initializer.

## 7b. A slot whose type cannot be derived is a REFUSAL, not `kotlin.Any`

Every local, state-machine field and plan binding the backend mints needs a declared type. Where the type could not
be derived, bir2cir used to write `kotlin.Any`. That is never a neutral choice: it BOXES a value type, it makes the
CLR refuse the read unless an unbox is emitted, and it turns *an earlier layer dropped this stamp* — a diagnosable
compiler bug — into a runtime `InvalidCastException` at whatever later read happens to want the real type. So the
rule is: **an underivable slot type is a compile-time refusal that names the shape**, and derivation is one shared
answer (`bir-common/NodeType.cs`, spec §2.7) rather than a per-site guess.

The refusals cannot fire on the BIR the frontend produces — that is what makes them invariant asserts rather than
diagnostics. They are witnessed instead by synthetic documents under `tests/ir/lowering/reject-*.bir.json`, so an
assert cannot be silently defeated by a later change.

The monomorphic coroutine value ABI does not change a generic declaration's lexical receiver. A method or
backing-field operand on its own `this` retains the exact declaring frame, including generated forwarding methods
and constructor stores. Explicit enclosing receiver locations retain their authored construction too. Ordinary
parameters, peer values, allocations and inherited protocol edges still follow the erased ABI; preserving a lexical
receiver never substitutes that receiver's frame for a separately selected ancestor's physical contract.

The `kotlin.Any` that remains is **ABI**, not fallback: the cold entry's return slot genuinely IS `Any?`, a
continuation genuinely IS `Continuation<Any>`, a resume result genuinely IS `Result<Any?>`. Site by site:

| Site | Class | Why |
|---|---|---|
| `SuspendColdLowering.EmitCondValue` — the `cond` temporary | RETIRED | A conditional's value slot is typed from its LIVE branch through the shared deriver (a `throw`/`return` arm produces no value, so it cannot answer for the arm that does). This is what made every value-type `x?.suspendFoo()` across a suspension box and unbox. Refuses otherwise. |
| `TypedPhysicalOperandNormalization.Spill` | RETIRED | Final CIR operand materialization consumes the shared physical result oracle, exact authored call/constructor contracts and lexical declarations. It never substitutes `Any` for a missing physical result type. |
| `SuspendColdLowering` `_methodRets` index (2 sites) → `MethodDeclRet` | RETIRED | Surveyed: **0 of 7308** stdlib method declarations lack both `suspendRet` and `ret`, and every kotc method emitter writes `ret` unconditionally. A miss is a slot dropped by a pass that synthesized the declaration. |
| `SuspendColdLowering` `calleeRet` index | RETIRED | Admission to the suspend registry requires the `suspend` modifier, and kotc stamps `suspendRet` on exactly the declarations that carry it — the two cannot disagree on valid input. |
| `EmitSuspensionPoint` resume slot; `IsUnitTn(retTok) -> AnyTn` | LEGITIMATE-ABI | The cold entry's physical result slot is `Any?`. Successful Unit completion carries the Kotlin `Unit` singleton, not null; the object-valued slot preserves that value across direct completion and resumption. |
| `EmitSuspendCoroutineCall` result slot | LEGITIMATE-ABI | `suspendCoroutineUninterceptedOrReturn`'s block yields `Any?` by contract (its value may be `COROUTINE_SUSPENDED`). |
| `Continuation<Any>` / `Result<Any?>` / the cold `resumeWith` and `create` signatures | LEGITIMATE-ABI | The published cold-core ABI (§ the coroutine design). Substituting the Kotlin `T` there would be the bug. |
| `SuspendColdLowering.Normalize` catch `excType` | LEGITIMATE-ABI | A catch with no declared exception type catches everything; exceptions are reference types, so the widest reference type is the correct filter. |
| `FaithfulHintRecognition` missing `argTypes` entry | LEGITIMATE | A CLASSIFIER's "not a bare primitive / not a collection" posture. It types no slot, so it cannot box anything. |
| `FunGen`'s cold `create`/`resumeWith` param types (2 sites); `SuspendLambdaLowering.ReadNameTypes`; `FBoundStarProjectionErasure` bridge params | RETIRED | Surveyed **0 of 10980** stdlib parameter declarations lack `type`. The consumers now share mandatory-type checks and refuse a producer drop; synthetic suspend-lambda and star-bridge documents witness the boundary. |
| `SuspendLambdaLowering` ctor `typeArgs` entry | RETIRED | A `typeArgs` entry is a type node by schema (`verify-schema` enforces it). The consumer preserves every entry and requires its count to match the SM declaration, or fails at the boundary; it never substitutes a CLR-shaping type. |
| `FunGen.FieldType` SM-slot lookup | RETIRED | Physical field reads use a required lookup after `_fields.Contains`; the lexical `IsSuspendValueCallInScope` query alone receives null for an untracked name and decides “not a known suspend function value”. |
| `Rewrite`'s result-less suspension-bearing `valueBlock` | RETIRED | The node produces no value and carries no result fact. `Rewrite` receives the enclosing return/local/branch/ABI slot's expected type and uses that type for the unreachable placeholder; the lowering fixture pins the Unit-return case. |

## 7c. `Nothing` is a CLR `object` return, and a call to one is TERMINATED where it stands (#197)

`kotlin.Nothing` has no CLR analog — it is the type of an expression that never produces a value — so a
`fun f(): Nothing` is emitted as a method returning `object`, with a Kotlin source type or a bottom flag in
`[KotlinDotKtAbi]` on the return so a re-consuming
DotKt module recovers the Kotlin classifier (§10). The return slot's source type and nullability still
distinguish `Nothing?` from `Nothing`: a consumer can override a `Nothing?` return and execution can
continue after the call returns null. Nothing on the CLR side records "this never returns", which matters
wherever such a call sits in a **value** position:

```kotlin
val r: String = if (n >= 0) "kept" else boom()      // boom(): Nothing
```

There is no value to merge here — the `else` arm throws — but the arm's emitted type is `object`, and `object` is
not a `string`. bir2cir therefore terminates a `Nothing`-typed value position rather than letting it reach the
reader: `else boom()` is emitted as `else throw boom()`. The added `throw` is unreachable by construction, so the
program's behavior is unchanged; what changes is that no ill-typed merge, and no papering-over cast, is emitted.

An inline splice instantiated with non-null `Nothing` explicitly terminates its synthetic result continuation:
it evaluates and discards the routed or tail-folded result, then throws null. This preserves evaluation and
non-local transfers without exposing a synthetic return temporary as a value. `Nothing?` is not terminated:
its null result remains an ordinary value. If an inline body violates its `Nothing` result contract and reaches
this continuation, the null throw raises `NullReferenceException` rather than throwing the discarded result.

**If a `Nothing` declaration returns anyway** — only possible from a foreign assembly whose implementation violates
the contract — the returned reference is thrown, wrapped in a `RuntimeWrappedException` when it is not an exception.
Kotlin leaves this unspecified (a `Nothing` function returning is a contract violation, not a program state), and
failing closed is the same shape Kotlin/JVM emits (`ACONST_NULL; ATHROW` after such a call).

## 8. Reverse / cross-assembly interop

- A DotKt assembly is a first-class .NET assembly. `ilemit` encodes BCL `TypeRef`s directly against the exact target
  contract assemblies selected by MSBuild (`Object`/`Task`→`System.Runtime`,
  `List`/`Dictionary`→`System.Collections`, …), so C# can consume the raw output through `<Reference>` or
  `<ProjectReference>` without a repair stage.
- Forward (`Kotlin → .NET`): `dll2klib` projects every resolved reference assembly to a metadata-only KLIB, so
  `import System.X` and C# `<ProjectReference>` declarations resolve through the ordinary frontend classpath.
- `kotlin.ClassCastException` aliases `System.InvalidCastException` at runtime. Failed native casts and
  compiler/runtime classifier checks are caught with either exception vocabulary; Kotlin constructors and
  subclasses use that same native base. The two frontend views remain distinct as described in §8b.
  `as?` still produces null on failure, and unrelated exceptions are not wrapped or reclassified.
  No separate runtime `kotlin.ClassCastException` CLR class is emitted; C# consumers use `System.InvalidCastException`.
- An explicit source cast to a non-null reference target rejects null with `NullPointerException` before the
  nominal cast, including native CLR types and arrays with generic elements. Nullable and safe casts retain their
  null behavior; this does not add null checks to unchecked bare type-parameter casts or internal coercions.
- A public CLR class can legally implement an `internal` or otherwise inaccessible interface. That interface edge is
  omitted from the Kotlin supertype list, while every independently public interface edge remains visible. A default
  `MethodImpl` on the omitted interface can still supply a callable public member. For a private explicit `MethodImpl`
  on the class, dll2klib instead projects the public interface signature as a declaration marked
  `@Deprecated(level = HIDDEN)`. This satisfies the slot for Kotlin subclasses without exposing the implementation
  as an ordinary class member. Colliding explicit method,
  property, indexer, and event slots remain distinct through their interface-typed receivers. A derived Kotlin class
  can reimplement a slot by declaring its interface, or a derived interface that inherits that same constructed
  interface, and overriding the member. Merely declaring a same-named member does not reintroduce the
  interface. If the CLR base also has a final public member with the same source
  signature, that member remains directly callable and is source-open only enough to express the separately owned
  interface reimplementation; its non-virtual CLR slot is not rewritten into a physical base override.

## 8b. Dual representation: `import System.Text.StringBuilder` vs `kotlin.text.StringBuilder` — two typed VIEWS of one CLR type

A BCL type that the stdlib **also** aliases (`kotlin.text.StringBuilder` is `@ClrTypeAlias`-bound to
`System.Text.StringBuilder`; same pattern for the aliased collections, exceptions, …) can appear in a program under
**two distinct frontend identities**:

- **the stdlib view** — default-imported, Kotlin-flavored members (`append`, `length`, the stdlib extensions);
- **the imported .NET view** — `import System.Text.StringBuilder` injects the RAW reflected surface
  (`Append`, `Length`, `ToString`, every BCL overload) as a separate classifier at its .NET namespace.

**The rule (deliberate, decided 2026-07-02): both views are legal and coexist; they are NOT unified.** Each is a
typed view of the SAME CLR runtime type (both erase to `System.Text.StringBuilder` at emit), but the frontend keeps
them distinct:

- Used separately in one program, both just work (`il-dualrep` gates this).
- **Other than the protocol-view case below, mixing identities is a frontend type error** with an explicit message
  (`actual type is 'System.Text.StringBuilder', but 'kotlin.text.StringBuilder' was expected`). This is the
  intended diagnostic, not a bug.
- **Escape hatch**: an explicit cast crosses the views — `net as kotlin.text.StringBuilder`
  (plus `@Suppress("CAST_NEVER_SUCCEEDS")`; the frontend can't know they unify, the runtime checkcast is a no-op
  because the CLR type is literally the same).

For an unambiguous public, top-level, non-generic interface binding, dll2klib also records the Kotlin protocol
view supplied by the compiler binding declaration. A native value implementing that interface can be assigned
to the Kotlin protocol or passed to its generic bounds without a cast. For example, native `IDisposable`
instances support unchanged `AutoCloseable.use`, including inherited implementations, nullable receivers and
ordinary CLR struct boxing. Native reference objects are not wrapped or copied.

This is a typed protocol view, not a second native member contract: raw `Dispose` remains `Dispose`, and a Kotlin
class implementing the raw interface is not asked to implement an additional `close`. An independently authored
`close` keeps its own meaning; accessing the Kotlin protocol view dispatches its declared native binding.
Member lookup, including smart casts and intersected bounds, includes that protocol vocabulary. Among visible,
applicable candidates a native declaration keeps precedence over a same-signature protocol member; an explicit
protocol view selects the protocol declaration instead. These lookup aliases do not become inherited implementation obligations.
Genuine Kotlin `AutoCloseable` implementations still implement their ordinary Kotlin `close` contract.
Generic, ambiguous, arity-changing and reverse binding associations remain separate design work; this rule does
not unify the two classifiers or change the CLR inheritance graph.

Why not unify (the Kotlin/JVM `typealias` precedent)? Resolving the import TO the stdlib type would erase the very
thing the import asks for — the raw .NET member surface — and breaking the .NET view would break real interop code
(`sb.Append(...)`, `sb.Length`). Rejecting the import needs the alias map (`@ClrTypeAlias`, stdlib ref.dll) in the
frontend path, which the layer rules forbid (kotc reads no CLR-binding metadata). Two views with a clear boundary
diagnostic is the clean 1.0 rule; an explicit `clrView<T>()`-style conversion intrinsic is possible later if the
cast proves too blunt.

## 8c. Projected .NET STATIC members: `Type.member`

A reference-KLIB-projected .NET class's static members remain declarations directly on that class, marked with the
standard KLIB `IS_STATIC_FUNCTION` / `IS_STATIC_PROPERTY` flags:

```kotlin
import Avalonia.Application
Application.Start(...)             // implicit companion access — the natural form
```

They have no companion type or singleton value: `Application.Companion` is not synthesized. Instance members,
constructors, properties, events, and operators also resolve directly. A conventional C# extension MethodDef has
two non-duplicated Kotlin views: its declaring class exposes the ordinary static call
`Extensions.method(value, ...)`, while its CLR namespace package exposes the receiver call `value.method(...)`.
The extension is imported from the namespace, not from a synthetic package named after `Extensions`; this keeps the
same physical method from appearing twice in completion under one qualified name. The rule is identical for the
global CLR namespace, whose extension view belongs to Kotlin's root package.

Projected fields and non-indexed properties share a source member name. Their physical binding selects the
nearest visible class declaration before searching farther base classes or interface slots; a nearer field
does not lose to a farther property. Reads, writes, and the static/instance bit follow that selected declaration.
An explicit interface implementation's hidden slot-completion declaration does not replace a class's visible
field. Both declarations remain in the KLIB: class access uses the field, while access through the interface uses
the interface property. Inherited fields retain their constructed type, nullability, mutability and visibility.

A class qualifier exposes static declarations from its base-class chain, for both imported CLR subclasses and
Kotlin subclasses. Lookup selects the nearest visible property declaration. Method calls select among visible,
applicable overloads, preferring the nearer declaration for the same signature; a nearer method that requires a
missing argument does not prevent calling an applicable base overload with a default argument. Distinct inherited
overloads remain available. Lookup does not copy a member into the subclass.
`Sub.Shared` therefore references `Base.Shared` — one member, one storage location. For a constructed generic base,
the selected owner retains its substituted type arguments: `StringSub.Shared` on a subclass of `Base<String>`
uses `Base<String>` storage, not `Base<Any>` storage. This applies to fields, properties, and methods, including
generic methods whose own type parameters are distinct from the declaring class's parameters.

Protected statics are accessible inside their declaring class, derived classes, and their nested declarations;
the class qualifier is not an instance receiver and imposes no protected-instance receiver restriction.
Sharing a namespace/package does not grant access. A nearer protected static hides an inherited public static
only where the nearer member is accessible. Accessors retain their own visibility, so a public getter does not
make its protected setter public. These rules also apply to Kotlin companion-block statics after DLL reimport.

Kotlin visibility does not require a synthetic accessor when the physical CLR caller already has family access.
A derived class, including its lexically nested closure, can access a protected instance member through a receiver
of that derived declaration or a subclass. An arbitrary base-typed receiver does not acquire that permission.
This is a declaration-family check: `Derived<T>` can use a `Derived<U>` receiver without changing the selected
`Base<U>` member operand. Genuinely inaccessible crossings still use their exact accessor contracts; target member
visibility and virtual versus explicit-super dispatch are not widened or changed.

Direct CLR static-member access uses Kotlin's `CompanionBlocks` analysis feature. Kotlin/CLR enables it as a target
capability for every `kotc` invocation; any other analysis host that consumes CLR reference KLIBs (including a future
DotKt LSP/IDE integration) must install the same CLR language-version settings. A generic Kotlin LSP that is unaware
of the CLR target configuration is not an authoritative analyzer for a `.ktproj` and may diagnose these direct static
declarations as unavailable.

A companion restored from a DotKt assembly is a different declaration. The producer records its Kotlin identity and
visibility in the FIR declaration directly linked to the carrier. The owning TypeDef links to that carrier via
`KotlinCompanionInstance`. The source companion retains its singleton value, supertypes, instance members, and
source name (`Companion`/`Factory`/`Key`); a same-named ordinary nested class remains a separate classifier.
`dll2klib` resolves and checks the exact local link, never inferring one from a physical type suffix.
Source-invisible associations are validated but omitted from public KLIB
projection. Lifted-carrier occurrences in method and property signatures are restored to the exact standard KLIB nested
companion classifier, so a companion used only as a parameter or return type remains source-resolvable cross-module.

## 8c-bis. Kotlin STATIC declarations: `companion { }` and `companion fun C.f()`

Kotlin's `CompanionBlocks` and `CompanionExtensions` give Kotlin its own spelling for a platform-static declaration. Both
forms are supported natively; no CLR-specific source annotation is involved.

```kotlin
class Counter(val n: Int) {
    companion {
        fun twice(x: Int): Int = x * 2      // a static method OF Counter
        val origin: Counter = Counter(0)    // static storage, initialized in the type initializer
        var seen: Int = 1
    }
}

companion fun Tag.of(label: String): Tag = Tag(label)   // a static declaration ASSOCIATED with Tag
companion val Tag.blank: Tag get() = Tag("")
```

### A companion BLOCK member is a genuine static member of its class

`Counter.twice(...)`, `Counter.origin` and `Counter.seen` compile to static members of the CLR type `Counter`
itself — a static method, and a static property over static storage. There is no carrier type, no singleton and no
instance: a companion-block member is exactly the shape §8c projects an ordinary CLR static back into, so the two
directions agree. It works in a class, a nested class, an `inner` class, an interface (a CLR interface legally
carries static methods, static fields and a type initializer) and an enum class. The frontend rejects the rest —
an `object`, a `companion object`, an anonymous object and an enum entry — and rejects nested classes, typealiases,
constructors, `init` blocks and extensions *inside* a companion block.

Storage is initialized in the **type initializer**, not in any constructor, which is what "initialized before the
class is first used" means. A companion-block property on an enum class initializes after the entry singletons.

A real `companion object` stays what it was (§7a): its own singleton carrier, restored from the companion link and
source metadata. A class may declare both, and they remain structurally distinct — the
block's members are statics of the outer type, while the object's members belong semantically to the carrier.
An object `const val` is the physical exception required by CLR metadata: it is a static literal field on that
carrier, but dll2klib clears the physical static bit when restoring the ordinary companion-member declaration.

**Collisions.** A companion-block member and an instance member of the same class cannot share a name — the
frontend rejects that outright (`CONFLICTING_OVERLOADS` for functions, `REDECLARATION` for properties) — so no
Kotlin-visible name can clash on the emitted type. Overloads that differ by signature are fine and are emitted as
ordinary CLR overloads. The one clash that would otherwise reach metadata is internal: an accessor-routed property
emits both a `count` property and its storage, and ECMA-335 name uniqueness within a TypeDef does not care that the
storage is static, so a companion-block property's backing field is renamed to the unspeakable
`<count>k__BackingField` exactly as an instance property's is.

**Generic containing classes.** Kotlin forbids a static member from mentioning the enclosing class's type
parameters, so `class Box<T> { companion { var count: Int } }` declares ONE logical `count`, not one per `T`. The
CLR's per-closed-generic static storage would give `Box<Int>.count` and `Box<String>.count` separate slots. bir2cir
therefore moves the block's static surface to a public, compiler-generated, non-generic carrier associated explicitly
with `Box`; dll2klib merges those declarations back into the semantic owner. No representative type argument is
invented, so the rule also works for constrained owners that cannot be constructed as `Box<Any>`. A private initializer
sentinel on the generic owner touches the carrier, so constructing the first `Box<T>` still runs the logical static
initializer; constructing another closed `Box<U>` cannot run it again. `Box.count` remains one variable, exactly as the
Kotlin source says. A local or anonymous implementation type declared inside such a static member is likewise nested
under the non-generic carrier and does not capture the semantic owner's type-parameter frame.

Non-`inner` classifiers declared in a generic class are placed under that same non-generic carrier: they do not
capture the enclosing type parameters either. Kotlin consumers retain the original source nesting through explicit
carrier metadata; C# consumers see the physical carrier instead of `Box<T>.Nested`. Private classifiers moved this
way use assembly visibility, and protected classifiers use public CLR visibility while retaining protected Kotlin
visibility. Actual `inner` classes keep their enclosing generic frame.

**Constants.** A Kotlin `const val` declaration is emitted as a CLR `static literal` field with an ECMA-335 Constant
row. This is declaration metadata, not an executable initializer: dll2klib restores `IS_CONST`, `HAS_CONSTANT`, and
the compile-time value so a second Kotlin module can use the declaration in another constant expression.

### A companion EXTENSION is a receiverless static associated with a type

`Tag.of("hi")` and `Tag.label` pass no receiver — the association is not a parameter. `bir2cir` emits the released
C# 14 static extension-member metadata graph. The source-named executable method lives
on a public top-level extension container partitioned by receiver; nested signature and receiver-marker declarations
make `Tag.of(...)` visible to a C# 14 compiler. Kotlin and C# calls both target the executable method, never the
signature-only throwing declaration. The member is not injected into `Tag` itself, so the same rule works when the
associated type belongs to an external CLR assembly.

An ordinary companion extension property uses the same graph. Its marked Property row and special-name accessors
live on the nested signature group, while ordinary source-named `get_`/`set_` methods live on the executable
container. A field-backed `val`, `var`, or `lateinit var` keeps only private storage on the source file facade;
every Kotlin and C# read or write calls the executable accessor, including same-module property references. Keeping
all fields in that one physical type preserves Kotlin's declaration-order initialization across distinct associated
receivers. The extension container itself owns neither fields nor Property rows, matching the released C# 14 ABI.

For a generic associated classifier, C# needs receiver-block type parameters on the source-named executable wrapper
so `GenericTag<string>.of()` can infer the closed receiver. Kotlin has no such callable type parameters: its bare
`GenericTag.of()` call targets a receiverless semantic core. The wrapper forwards to that core, and both property
accessors share the same file-facade storage. The linked FIR declaration selects the
Kotlin entry directly. The C# wrapper graph is not searched to recover the Kotlin method or its backing field.

The source property supplies `const` and `lateinit`. The FIR property can link to its FieldDef, including a
relocated field, for native field annotations and literal values. When initialization must be queried across
assemblies, a separate ABI edge points to the selected state MethodDef, not to a storage name.

Like any extension, it must be in scope at the use site
(same package, or `import`ed by name).

This is an incremental migration: suspend functions and context-parameter properties still use the trusted
companion-extension member metadata on a file facade. The context
case remains staged because its same-named accessor overloads require CIR Property edges to identify a full method
signature rather than only an accessor name. Subsequent increments move those remaining shapes and then remove that
internal ABI rather than retaining a compatibility path.

The frontend restricts the receiver to a bare classifier: no type arguments, no type parameter, no nullable
receiver, no `object`, no `dynamic`. A typealias receiver is allowed and denotes the class it expands to. The trusted
carrier validator enforces the same bare-classifier shape; compiler-produced metadata does not gain a broader language
surface on round-trip.

### Feature enablement

Kotlin/CLR installs `CompanionBlocks` and `CompanionExtensions` as a target
capability for every `kotc` invocation (§8c). They are deliberately NOT routed through the ordinary `-XXLanguage`
channel: that channel marks a feature as manually opted into a preview and stamps the output pre-release, which is
wrong for a platform capability. `kotc` therefore ignores user-supplied `-XXLanguage` switches for these two features
and emits no "manually enabled features will force generation of pre-release binaries" warning. Any other analysis
host — including a future DotKt LSP/IDE integration — must install the same CLR language-version settings; a generic
Kotlin LSP unaware of the CLR target is not an authoritative analyzer for a `.ktproj` and may report these
declarations as unavailable.

## 8d. Same-name .NET arity families: `Task` stays `Task`, `Task<TResult>` becomes `Task1<TResult>`

.NET allows a non-generic type and generic definitions that differ **only by arity** in one namespace
(`Task`/`Task``1`, `TaskCompletionSource`/`TaskCompletionSource``1`, `Tuple`/`Tuple``1..``8`, `Func``1..``17`,
`IComparable`/`IComparable``1`). C# disambiguates at the use site by type-argument count; a **Kotlin classifier
cannot be overloaded by arity** (one classifier per `(package, name)` — a K2 hard limit, typealiases included).
DotKt therefore projects the names (the `kotlin.Function0/Function1/…` precedent):

- the family's **non-generic** member keeps the plain simple name: `Task`, `Tuple` — so `Task.Delay(100)`,
  `Task.WhenAll(...)` read exactly like C#;
- each **generic** definition in a multi-member family is named `<Simple><arity>`: `Task1<TResult>`,
  `TaskCompletionSource1<T>`, `Func2<T,R>`, `Tuple2<A,B>`;
- a **singleton** generic family keeps the plain name: `List<T>`, `IEnumerable<T>` (`IEnumerable` non-generic
  lives in a *different namespace*, so no clash), `HashSet<T>`, …

The family is computed against the **loaded reference universe** (all `--refs` assemblies + BCL), not the
emitted closure, so a type's Kotlin name never changes when an unrelated import is added. `import
System.Threading.Tasks.Task` resolves against the **whole family** (both `Task` and `Task1`); `import
System.Threading.Tasks.Task1` also works (dll2klib maps the trailing digits back to the CLR backtick arity).
The projected declaration retains the **true CLR name** (`System.Threading.Tasks.Task``1`), so the
KLIB surface remains collision-free.

**Implementing an arity-family generic interface uses the arity-qualified name + the VERBATIM .NET member surface.**
`class Ver : IComparable1<Ver> { override fun CompareTo(other: Ver?): Int }` — the classifier is `IComparable1`
(the generic member of the `System.IComparable` family), and its member is the .NET name `CompareTo` with an
NRT-oblivious `Ver?` parameter, NOT the Kotlin operator `compareTo`. Native declarations retain their CLR names;
the interface itself does not acquire a renamed or additional abstract method. The natural spelling
`IComparable<Ver>` does **not** resolve to
the generic — `IComparable` is the non-generic (arity-0) member, so it errors *"no type arguments expected"*; this is
the arity hard-limit above, not a bug. **For Kotlin comparability, implement `kotlin.Comparable<T>` instead** — it
gives the `operator compareTo` / `<` and emits BOTH CLR faces (`System.IComparable``1<T>` and the non-generic
`System.IComparable` cast-and-forward bridge), so a BCL consumer's natural-ordering dispatch works.

Native **classes** with an applicable, publicly visible constructed core `System.IComparable<T>` contract also
receive an additional final `operator fun compareTo(other: T): Int` view. It calls that exact interface slot,
including inherited/explicit implementations and contracts whose argument is not the receiver type. Original
native `CompareTo` APIs and CLR signatures/interfaces are unchanged; no comparison is synthesized from relational
operators. Kotlin nullability comes from the selected contract and its actual constructed arguments.
The standard low-priority marker keeps an existing native lowercase `compareTo` preferred for an ordinary named
call, while relational syntax considers only operator candidates and uses the contract view.

This view is a source convenience, not a new CLR virtual slot: override the native `CompareTo` when that CLR
member is virtual. It follows Kotlin's ordinary final-member rules and can shadow an existing extension or
conflict with a same-signature declaration in a Kotlin subclass.

**Nested generic types are not projected** (`List<T>.Enumerator`); members referencing them degrade to `Any?`.
Iteration is unaffected because the backend enumerates through `IEnumerable<T>` and
`GetEnumerator/MoveNext/Current`.

## 8d. .NET event subscriptions and closeable tokens

A .NET **event** (`ObservableCollection.CollectionChanged`, a WinForms/WPF `Button.Click`, a custom library
`Widget.Changed`) is consumed through a closeable subscription token:

```kotlin
val c = ObservableCollection<Int>()
c.CollectionChanged.subscribe { sender, e -> println("scoped") }.use {
    c.Add(1)                                                  // automatically unsubscribed at the end of use
}
```

- The event surfaces as a **read-only property** `CollectionChanged: ClrEvent<H>`, where `H` is the complete
  nominal delegate type. A lambda `{ s, e -> … }` binds through ordinary SAM conversion. The compiler neither
  chooses an event payload nor drops sender/return/argument information.
- Reading an event creates a retained `kotlin.clr.ClrEvent<H>` handle bound to that event and source, evaluating
  the source once. Handles can be parameters, returned values, fields, locals, and captures, including across DLLs.
  An ordinary property storing a handle remains an ordinary property, not a new CLR event declaration.
- `val E: ClrEvent<H> by clrEvent(policy)` declares a native event with user-defined
  `ClrEventPolicy<H>` storage and dispatch. The policy is initialized once at the ordinary Kotlin
  declaration position. Its protected add/remove hooks receive the exact native handler; its
  `invoke(vararg Any?)` receives the native raise arguments. Native metadata and interface slots
  remain compiler-owned. `val handle by policy` without the explicit factory is an ordinary property.
  Native raise arguments must fit the policy's `Any?` array; managed references, native pointers and
  byref-like arguments are diagnosed rather than boxed or silently copied.
- `subscribe(handler)` adds the handler and returns `kotlin.clr.EventSubscription<H>`, an `AutoCloseable`.
  `close()` atomically claims removal and removes the **same handler instance** exactly once, including concurrent
  or reentrant close calls. It does not wait for callbacks already in flight; a Flow adapter's channel owns delivery
  and cancellation semantics. The stdlib has no dependency on kotlinx.coroutines.
- Public `+=` / `-=` are intentionally not exposed: they split handler identity and subscription lifetime across
  caller-managed values. This also replaces the earlier `add_<Event>` / `remove_<Event>` accessor-method spelling.
- **Static events** subscribe the same way and are reached directly on their declaring type
  (`TaskScheduler.UnobservedTaskException.subscribe(h)` or `System.Console.CancelKeyPress.subscribe(h)`). They bind
  to the event's **static** add/remove accessor (a plain `Call`).
- **Declaring static events:** a receiverless `companion { val E: ClrEvent<H> by clrEvent() }`
  declares static add/remove/raise accessors; `clrEvent(policy)` uses static policy storage instead.
  Subscribe and raise through `Owner.E`, including after DLL projection. A generic owner uses the
  same non-generic static carrier described in §8c-bis: one event store and one policy initialization,
  independent of its constructed type arguments. Ordinary objects and companion objects retain
  their instance event semantics.
- **Interface events** (`INotifyPropertyChanged.PropertyChanged`) surface as a `ClrEvent<T>` member and **consume**
  the same way on an interface-typed receiver (`n.PropertyChanged.subscribe(h)`). When a Kotlin class **subclasses** a .NET
  class that already implements the interface (`class MyApp : Avalonia.Application`), the inherited concrete
  `ClrEvent<T>` fake-override satisfies the slot and is elided — nothing to declare. This includes a C# explicit
  implementation whose add/remove accessors are private: subscription binds to the interface accessor and hence the
  class's existing `MethodImpl`/backing store; it never synthesizes a second Kotlin event store.
- **Ordinary property contracts:** a native event may also implement an ordinary Kotlin property returning
  `ClrEvent<H>`. In that case the emitted type exposes both native Event metadata and a getter-backed CLR Property;
  the getter returns a retained handle to that same event. Inherited events and class delegation preserve both
  obligations. An ordinary handle-valued property alone does not become an event, and an event without an
  ordinary property obligation does not acquire a getter.
- **Implementing and raising a CLR event from Kotlin** (MVVM / `INotifyPropertyChanged`): a Kotlin class that directly
  implements an event-bearing interface writes `override val E by clrEvent()` to synthesize the event (a backing
  delegate field + real `add_E`/`remove_E`/`raise_E` accessors); the event declaration exposes `invoke(sender, args)`
  to **raise** it. **Deliberate CLR-native deviation (interop-first):** C# permits raising an event only from **within**
  its declaring type, but the DotKt event declaration exposes raise, so `vm.PropertyChanged.invoke(vm, args)` is
  legal from **outside** the declaring type when the event is public (it calls a synthesized `raise_`
  accessor — the `.event`'s `.fire` — with the event's visibility). Private/protected/internal events
  retain their source access restrictions; returning a retained handle grants subscription, not raising.
  In `source.Changed(first, *rest)` the receiver and each operand are evaluated once, in Kotlin
  vararg order. If the resulting array length does not match the selected raise accessor, the
  call throws `IllegalArgumentException` before dispatch.
  This is exactly the raiser .NET libraries hand-roll as `protected virtual void OnPropertyChanged(...)`, promoted to a
  part of the event declaration — it is what lets the idiomatic property-delegate MVVM pattern
  (`ViewModelProperty.setValue` raising a base class's `PropertyChanged`) work. Consumer handles support subscription;
  only declaration-bound access supports raising. This boundary is consistent, documented, and explainable — it passes all
  three conditions of the acceptance test. A **consumed** foreign .NET event has no synthesized `raise_`, so `invoke`
  on it stays an error — you still cannot raise an event you did not declare. Full model:
  [`docs/design-clr-event-model.md`](design-clr-event-model.md).

## 8e. A .NET delegate is a nominal Kotlin `fun interface`

A CLR delegate, including `System.Func` and `System.Action`, is projected as its own Kotlin **nominal callable SAM
type**. For example, `SendOrPostCallback` exposes
`operator fun invoke(state: Any?): Unit`, and a value is constructed with
`SendOrPostCallback { state -> ... }`. A method signature continues to name `SendOrPostCallback`; it does not collapse
to `(Any?) -> Unit`. Consequently a Kotlin subclass overrides the exact CLR slot:
`override fun Post(d: SendOrPostCallback, state: Any?)`, and two delegates with identical `Invoke` shapes remain
distinct overload types. A bare lambda can use normal SAM conversion when the expected delegate is unambiguous;
explicit `DelegateType { ... }` construction selects an identity when several nominal SAM overloads apply.

The rule is independent of the parameter and return shapes, including `object`/`Any?`, generic constraints, and
delegate types nested recursively inside their own signatures. Recursion stays finite because every edge names the
nominal interface. `bir2cir` resolves that semantic SAM to the exact CLR delegate constructor and `Invoke` MethodDef;
`ilemit` emits the already-resolved CIR one-to-one.

Imported `System.Func`/`Action` signatures retain their exact delegate identity. For example an override taking
`System.Func2<Int, Int>` must name that nominal type, not `(Int) -> Int`. Lambdas and stored Kotlin functions can
cross the SAM boundary; this conversion does not make the two source types identical. Select ambiguous nominal
overloads explicitly with their SAM constructor. The compiler-owned stdlib `KAction`/`KFunc` families retain their
internal function-family role for arities 17..22.

Kotlin variance can cross a value-type boundary that native CLR delegate variance cannot.
For example, a native `Func<object, int>` can fill a Kotlin call's `Func2<Int, Int>` parameter:
the adapter boxes the input before invoking the original delegate. The same rule applies to
callbacks received as arguments or returned from another callback. A null delegate remains null;
an already CLR-compatible delegate needs no adapter.

## 8e-bis. Ordinary Kotlin function values use identity-preserving delegate carriers

Every non-suspend Kotlin function type is one CLR delegate type, chosen by ARITY. An extension or context receiver
occupies a delegate slot, so it counts toward that arity; a `suspend` function type is not a delegate at all (§4).

| Kotlin arity | CLR delegate | Defined by |
|---|---|---|
| 0..16 | `System.Func\`N+1` | the BCL |
| 17..22 | `DotKt.Runtime.CompilerServices.KFunc\`18` … `KFunc\`23` (the return type is the last type argument) | **the DotKt stdlib** |
| 23 and above | — | **unsupported — refused by bir2cir** (see below) |
| any arity, `suspend` | not a delegate — an object carrier (§4) | **no arity limit applies** |

For ordinary Kotlin functions, boxable parameter and result slots use `object`, including `Unit` results. Typed
consumption restores the required type; a Unit result is the Unit singleton, and `Unit?` also permits null. Kotlin
function variance therefore preserves the original function object's identity across assignments, storage, and
DLL boundaries. Metadata retains the source signature. Metadata-proven byref-like types cannot be boxed and retain
their exact physical slots. A nominal CLR delegate crossing uses its own declared signature instead of this carrier.

A C# slot can also use a wide `KFunc` or `KAction` with native value-type parameters. Passing a Kotlin
function to that slot leaves the original Kotlin value unchanged. CLR code can receive a separate
delegate to convert arguments or check the result, even when the delegate types are assignable.
Passing the same function to the same closed CLR delegate type preserves event registration identity:
adding a handler and later removing it with the same function removes that registration.
An already compatible CLR-origin delegate passes through unchanged; null stays null.

In the other direction, a Kotlin function can return a wide callback read from a CLR property. The getter runs once.
If the native delegate's value-type slots differ from ordinary Kotlin storage, the callable view converts the
arguments on invocation and converts the result back to Kotlin. A nullable read preserves null; public non-null
return checks still apply (§9c).
Calling a native callback exposes array arguments to CLR code even when the delegate already has the
Kotlin carrier signature. Compatible arrays keep their identity; an incompatible unchecked array
is rejected before the native body runs. Calling an ordinary Kotlin function through the same
carrier does not expose its arguments merely because the carrier is a CLR delegate.
For a Kotlin virtual method, the implementation selected at runtime determines
whether its array arguments cross into CLR code. A C# override or explicit
interface implementation receives only representable arrays, without a copy.
A C# subclass that inherits the Kotlin implementation still sees Kotlin's
original elements. Taking a bound reference to the method does not change this rule.
If CLR code retains a Kotlin callback, an array it returns is checked when the callback
returns to CLR, even when the delegate signatures already match. A compatible return
is the same array, not a copy. Calling the original Kotlin function does not publish its result.
For a multicast invoked by CLR, each handler checks its own return before the next handler
runs. An incompatible array throws even if a later handler would have supplied the final
return value. No later handler runs after that exception.
If the result is itself a Kotlin function, compatibility includes that function's invocation signature, recursively.
An outer delegate can be CLR-assignable by covariance while its inner result still requires boxing. When the whole
chain is compatible no signature conversion is needed; result publication at the CLR boundary still applies.
A nominal CLR delegate result stays nominal.

A Kotlin class may implement a function type directly or through an interface. At a function-typed
boundary its delegate calls the selected `invoke` implementation. Converting the same instance
again preserves identity, including when it is viewed as `Any`. Writing `instance::invoke`
instead creates an ordinary bound reference, distinct from the instance.

`Function<R>` does not specify an arity. Its CLR storage is `object`; the Kotlin classifier recognizes
nominal Function implementations (including suspend function objects) and the exact ordinary
delegate carriers above. An arbitrary CLR delegate with a different family or signature is not
thereby a Kotlin Function. Widening to this root preserves the callable's identity.

`System.Func`/`Action` stop at 16 value parameters, so 17..22 is the band that needs a DotKt type — and 22 is where
it stops, because each arity is one more pre-baked type in the stdlib (see the refusal below). Those six pairs are
emitted **unconditionally into both stdlib twins** (`DotKt.Private.Stdlib.dll` and `DotKt.Stdlib.dll`, with
identical signatures) whether or not the stdlib sources use them — the definition exists because the ABI says so.
Every other assembly REFERENCES them and defines nothing, which is what makes a wide function type legal in a
public signature: `fun f(g: (…17 Ints…) -> Int)` names
the same Reflection type in the producer and in every consumer. Each is declared **variant exactly as its BCL
sibling** — `KFunc<in T1, …, out TResult>` / `KAction<in T1, …>` — because a Kotlin function type is contravariant
in its parameters and covariant in its result, so `(Any, …) -> String` is assignable to a `(String, …) -> Any` slot
at every arity. All twelve carry `[CompilerGenerated]`. bir2cir authors those physical declarations in CIR for
both stdlib builds; ilemit does not synthesize the family out of band. `dll2klib` restores a referencing signature
by resolving the TypeRef against the stdlib TypeDef and decoding the delegate's actual `Invoke` signature. The stdlib
still produces no projected KLIB of its own; keeping it in the reference catalog is distinct from projecting its
Kotlin surface.
The family deliberately needs no `[KotlinDotKtAbi]`: that record describes lowering choices, whereas
delegate restoration is the canonical function-family rule; arbitrary CLR delegates retain their nominal identity
under §8e instead.

An assembly that names a 17..22 function type therefore needs the stdlib in its compile reference set, which every
ordinary build has.

**Kotlin function arities of 23 and above are UNSUPPORTED and refused.** The limit is not a frontend one — the
frontend resolves `kotlin.FunctionN` for arbitrary N, because its builtin provider synthesizes the class on demand
— it is a limit of the REPRESENTATION: a delegate has to be a real type in a real assembly, each arity is a
distinct pre-baked type in the stdlib, and Kotlin's function types are unbounded, so the family cannot simply grow
another row. Going further needs a variadic representation, which is a separate design. bir2cir refuses such a type
where it decides the representation, naming the source file and the arity; nothing is minted for it anywhere.
Arities 0..22 are the supported surface, and every one of them has exactly one definition site. A receiver counts
toward the arity, so the practical remedy is to group parameters into a class or pass them as a collection.

**The limit is on delegates, so a `suspend` function type has no arity limit at all.** A suspend type is not a
delegate: it lowers to an object carrier plus the suspend-function role in `[KotlinDotKtAbi]` (§4), which costs nothing per arity, so
`suspend (…23 params…) -> R` — and `suspend R.(…22 params…) -> R`, receiver included — compiles, emits and
runs exactly as a two-parameter one does, same-module and across a module boundary. Measured rather than
assumed: across
the entire stdlib build, every suspend function type that reaches the delegate path at all has arity **1** (the
`sequence {}` / `iterator {}` receiver lambda, whose arity the stdlib's own signature fixes), and an application's
own suspend lambda is replaced by its state machine before type lowering runs. Cross-module coverage is the
23-parameter `invokeWideSuspend23` case in `tests/roundtrip/{producer,consumer}`.

Two positions of a suspend function type do not survive a module boundary — a **return** and one **nested in a
generic** (`List<suspend (…) -> R>`) are not restored by the consumer's frontend. That is a property of the carrier,
not of arity: it is identical at arity 2 and 23, and is unrelated to this section.

## 8f. A SOURCE declaration wins over a reference-KLIB-projected copy of the same identity (#15)

If the SAME top-level type or function is BOTH declared in the compiled Kotlin **source** AND present in a
reference KLIB, the **source declaration wins** and the external copy is suppressed. This
arises from a project **mislayout** — the app's `**/*.kt` glob reaches a `<ProjectReference>`'d library's *own source
files*, so the app compiles `class Plain` / `fun hello()` from source while the referenced dll also supplies
`demo.Plain` / `demo.hello`. Before #15 the external copy collided with the source (`overload resolution
ambiguity` at the use site + `conflicting overloads/declarations` at the source decl site) — only when the name was
actually used. Now the source declaration is authoritative and emits as a plain local type/call.

- **Granularity is package + name, not signature.** Suppression is per (package, name) and per *kind* (a source `val
  hello` does not suppress an external `fun hello`, and vice versa), but a source top-level function of a **different
  signature** (`fun hello(s: String)`) still suppresses the referenced dll's `fun hello(): Int` overload — so that
  referenced overload becomes unreferenceable (a **loud** unresolved-reference, never a silent miswire). The fix for
  this is to not compile the referenced library's source into the app (correct the glob / project layout); the
  source-wins rule only guarantees the compiler no longer *doubles* the declaration.
- **MPP residual.** The shadow query sees only the current module's source, so a **common-module** source declaration
  does not suppress a platform dependency declaration of the same identity.

### Same-named referenced types never merge

The backend keys every fact about a referenced type by its defining assembly and exact metadata name. Two references
that define the same type name are two types: a use that cannot tell which one it means fails the build loudly instead
of borrowing facts from either. Three spellings are nevertheless unambiguous by definition:

- a type this module declares (the source declaration above), including each compiler helper every module
  synthesizes for itself (the suspend root continuations);
- a plain spelling of a .NET arity family that has a non-generic member names that member ([8d](#8d-same-name-net-arity-families-task-stays-task-tasktresult-becomes-task1tresult));
- a spelling in the compiler runtime namespace `DotKt.Runtime.CompilerServices` names the compile stdlib's
  declaration. Another reference's type in that namespace is not reachable through an unqualified compiler spelling.

## 8g. A .NET `params` parameter is a Kotlin `vararg`, and it competes for overload resolution

`dll2klib` projects `params T[]` as an ordinary Kotlin `vararg`, so the overload carrying it is one of the frontend's
candidates like any other. Kotlin's most-specific rule compares parameter types before it reaches its non-vararg
tie-break, while C# erases nullable-reference annotations for overload resolution. A literal call would therefore
invert this NRT-only family if projected naively:

```kotlin
// CLR declarations:
// WriteLine(string? value)
// WriteLine(string format, params object?[] arg)

Console.WriteLine("hello")        // -> fixed WriteLine(value), as in C#
Console.WriteLine(maybeNullable)  // -> fixed WriteLine(value)
Console.WriteLine("{0}", "x")   // -> params WriteLine(format, arg)
```

For a foreign CLR assembly, `dll2klib` recognizes this only when the fixed overload's complete physical parameter
signature is exactly the `params` overload's physical prefix and the projected Kotlin prefix differs solely by a
strict outer NRT narrowing (`T?` to the same `T`). It retains both declarations and adds a metadata-only non-null view
of the **fixed physical member**. Its original nullable view remains present with Kotlin's standard low-priority
annotation: it is still the only applicable view for a nullable actual, but does not create a three-way ambiguity in
generic `T?`/`T` families when the non-null view applies. The ordinary Kotlin resolver then sees equally specific
non-null prefix types and applies its normal non-vararg tie-break. Supplied or explicitly spread varargs still use the
`params` member. No backend overload is reselected.

The physical-signature condition is load-bearing. Given `Some(object? value)` and
`Some(string format, params object?[] args)`, `Some("")` selects the `params` overload in both C# and Kotlin because
`object` versus `string` is a real nominal type difference, not erased NRT. No view is added. Platform types, nested
generic nullability differences, widening conversions, and DotKt-produced assemblies are likewise outside this rule;
the last exclusion preserves the original Kotlin overload semantics across a round trip. The rule is owner- and
library-independent, so third-party assemblies receive the same treatment as the BCL without a member catalog.

An **omitted** vararg is Kotlin's empty array, at every callee — same-module, cross-module, or a projected `params`
member. `Path.Combine()` passes `new string[0]`, exactly as `f()` on `fun f(vararg xs: Int)` passes an empty
`IntArray`. It is ONE array: the call allocates it once and every reader of that argument reads the allocation, so
for `fun f(vararg xs: Int, y: IntArray = xs)` the call `f()` satisfies `y === xs`. Kotlin's rule that each argument
of a call is evaluated exactly once covers a synthesized value as much as a written one, and identity is the only
observable that can tell two empty arrays apart.

## 9. Reference-type nullability ⇔ .NET NRT; un-annotated .NET types are PLATFORM types

A Kotlin value-type `X?` is the structural `System.Nullable<X>` (§ value types). The **not-null assertion**
`v!!` on such a value (`Int?`/`Long?`/`Double?`/`Byte?`…) is therefore not a no-op: kotc lowers `CHECK_NOT_NULL`
to a `Nullable<X>.HasValue` test that throws `NullPointerException` on empty and otherwise unwraps the bare
value via `Nullable<X>.Value` (the same `nullableHasValue`/`nullableValue` nodes the smart-cast path uses, #15).
A raw pass-through would leave the `Nullable<X>` **struct** on the stack where the use site expects the bare
value — invalid IL for `v!! + 1`, garbage for `v!!.toLong()`, and no throw for `null!!` (#56). A
**reference-type** `X?` has no
structural form on the CLR (a reference is always null-capable), so it rides **.NET's own nullable-reference metadata**:
ilemit stamps `[NullableContext(1)]` per type (reference positions default to non-null) and `[Nullable(2)]` on each
nullable reference return/parameter — the exact encoding the C# compiler uses, so a **C# consumer also sees** DotKt's
`String?` as nullable. There is no DotKt-specific nullability attribute.

Reading the other direction, consuming **any** .NET assembly:

| the .NET reference type's NRT info | projected Kotlin type |
|---|---|
| `[Nullable(2)]` / nullable context | `T?` |
| `[Nullable(1)]` / non-null context | `T` |
| **none** (assembly never opted into NRT) | `T!` — a **platform type** |

CLR virtual overrides share one slot even if their nullable-reference annotations differ.
When conflicting parameter annotations would split that slot in Kotlin, the differing occurrence
in the override is exposed as a platform type. Matching annotations stay precise, and an override
can strengthen a nullable return to non-null. Unrelated overloads and new virtual slots do not
inherit another method's annotations.

A **value type never takes an annotation from this metadata**, whatever the declaration's `[NullableContext]` says: its
one nullable form is the structural `System.Nullable<T>`, which the signature already states. The byte array is a
pre-order flattening of the type tree, and value-ness decides POSITIONS in it as well as annotations — a bare struct,
enum or primitive holds no byte at all, a CONSTRUCTED generic value type holds one (always `0`), and `System.Nullable<T>`
and byrefs are transparent. So `String.Compare(string?, string?, StringComparison)` under `[NullableContext(2)]`
projects its enum parameter as `StringComparison`, and `Dictionary<int, string?>`'s `[Nullable(1,2)]` puts the `2` on
the `string`. Reading a value type's position as an annotation does not merely mis-annotate it — every later byte in the
same slot shifts with it. `bir2cir` writes the same flattening from the other side (`NullableFlags`).

**Deviation for ordinary declaration slots: `kotlin.Unit` occupies no byte in this flattening, at any depth.** On the CLR `Unit` is a class, so C#'s
own rule would give it one; DotKt does not, because `Unit` is also the type ECMA `void` projects to and a reader cannot
tell the two apart by name. Both ends implement the same rule — `dll2klib` seeds `kotlin.Unit` into the set of names
that hold no byte, `bir2cir` skips it when it writes the array — so `Pair<Unit, String?>` is `[1, 2]` and its `?`
survives the round trip. A C# consumer reading such an NRT signature counts one position too few. Nullable Unit
in DotKt declaration signatures (including nested types) instead retains its exact source type through the
`KotlinDotKtAbi` carrier, so DLL-to-KLIB import restores `Unit?` without changing this NRT byte convention.

The public **suspend Task bridge return** is a separate boundary: its Unit reference positions do occupy NRT bytes
for CLR consumers. In particular, `suspend fun f(): Unit?` exports `Task<kotlin.Unit?>` with `[Nullable({1,2})]`;
non-null `Unit` still exports non-generic `Task`. DotKt imports this return's logical Kotlin type from the exact
logical result in `KotlinDotKtAbi`, not by decoding those Task return NRT bytes. `SuspendColdLowering` therefore must not
apply the ordinary `NullableFlags` Unit-skipping convention to this return slot.

`T!` is a flexible type `(T..T?)` (`ConeFlexibleType`): the consumer may use it as `T` or `T?` and the compiler
enforces neither — exactly how Kotlin/JVM treats un-annotated Java. This avoids the unsound alternative of forcing a
possibly-null .NET value into a Kotlin non-null type.

### 9a. Platform-type `T!` null-legitimacy — a null flows to the dereference (no eager boundary assertion)

The flexibility of `T!` is settled between the frontend and `bir2cir`: `dll2klib` records flexible lower and
upper bounds in the reference KLIB for an NRT-oblivious .NET member. The frontend loads this as
`ConeFlexibleType(T, T?)` in an OUTPUT position (a getter/return) — where it stays flexible so a `[MaybeNull] T` keeps
its platform-type null-checkability — while an INPUT/param `T!` type-variable collapses to the bare `T` (#157). Fir2Ir
attaches the `@kotlin.internal.ir.FlexibleNullability` marker onto the flexible IR type (kotc installs the
`JvmIrSpecialAnnotationSymbolProvider` — see `ClrCliPipeline`), so `kotc`'s `BirEmitterTypes.birType` **emits
`TypeNode.Oblivious`** for it rather than collapsing it to a plain `nullable`. `bir2cir` then **lowers `Oblivious` to the
bare inner** (a value `Int!` → bare `int32`; a reference `String!` → a bare NRT-oblivious ref) — never a `Nullable<T>`
wrapper — so **`ilemit` never sees a platform type** (it has no oblivious case). This settles the null-legitimacy
question:

- **No spurious null-check is inserted when a `T!` is used as a non-null `T`.** kotc emits nothing at the implicit
  boundary — a `T!` value assigned to a `T` local, passed to a `T` parameter, or returned as a declared `T` is a plain
  copy of the reference. Inserting a check here would *violate* platform-type laxity (the developer has taken
  responsibility), so its absence is correct, not a gap.
- **A genuinely-null `T!` used LOCALLY flows UNCHECKED until a real dereference**, where the CLR raises
  **`NullReferenceException`** — the CLR analogue of the JVM's NPE. The throw lands at the **use site** (the member
  access / call on the null receiver), not at the assignment/return boundary that first admitted the null. kotc inserts
  nothing at this CALLER-side implicit boundary — a `T!` assigned to a `T` local or returned as a declared `T` is a
  plain copy of the reference; a check here would violate platform-type laxity (the developer took responsibility).
- **But if the null is PASSED INTO a public/protected function's non-null parameter, it fails fast at that CALLEE
  entry** with a Kotlin-messaged `NullPointerException` — the public-surface parameter precondition (§9c). So the
  CALLER-side boundary stays lax (this bullet), while the CALLEE's own declared non-null contract is enforced. This is
  the one place the JVM's eager `checkNotNullParameter` assertion IS reproduced (deliberately, as a contract).
- **`?.` and smart-casts behave normally.** A safe-call `t?.member` on a `T!` receiver null-gates in the frontend
  (returns `null`, never throws / never asserts). A flow smart-cast (`if (t != null) t.member`) works: the frontend
  proves non-null-ness by control flow and picks the lower bound, needing no runtime assertion.

Practical upshot for interop: treat a `T!` from an un-annotated .NET assembly as you would an un-annotated Java value —
if you use it as non-null LOCALLY and it is actually null, you get a `NullReferenceException` at the point you
dereference it; if you pass it to a public Kotlin non-null parameter, you get a Kotlin `NullPointerException` at that
call's entry (§9c). Prefer `T?` + a null check (or `?:`) at the boundary when the .NET API can legitimately return null.

### 9a-bis. A VALUE-type platform `T!` has NO null state — it is the CLR default (`0`), and `== null` is statically false (#8)

§9a is written for REFERENCE platform types (a reference is always null-capable in IL). A VALUE-type platform member —
a reference-KLIB-projected `[MaybeNull]`/un-annotated .NET member whose type is a value type, e.g. `ThreadLocal<Int>.Value` —
behaves differently, because a CLR value type has no null representation:

- The oblivious `Int!` lowers to a **bare `int32`**, NOT `System.Nullable<Int32>`. Reading `ThreadLocal<Int>().Value`
  when the slot was never set yields the CLR **default `0`**, whereas the SAME code on Kotlin/JVM (where `ThreadLocal`'s
  `T` is a boxed `Integer` and `.get()` is `@Nullable`) yields `null`. This is a deliberate divergence: DotKt reifies
  the type argument to the value type `int32`, so the .NET runtime's own default applies. (Contrast the reference twin
  `ThreadLocal<String>().Value`, which IS `null` when unset — a reference platform type keeps a real null.)
- Because the value has no null state, a `threadLocalInt.Value == null` comparison is **statically false**, and a
  `threadLocalInt.Value ?: fallback` elvis always yields the value (the fallback is dead). No `Nullable<T>.HasValue`
  test or `.Value` unwrap is emitted — there is no wrapper struct to unwrap.

This falls out of the reification rule (§2, `clr-all-type-args-reified`): a platform `T` reified to a value type takes
that value type's null-lessness. If you need a genuine "unset vs 0" distinction over a value type, use an explicit
Kotlin `Int?` (which IS `Nullable<Int32>`), not the platform default.

**Writing** a bare value works (`threadLocalInt.Value = 5`). A value-type platform slot has no null state, so a source
that carries one is coerced at the `clrPropSet` boundary (`ValueSlotNullableWrite`, bir2cir — the WRITE twin of the #8
read side), NOT stored as a `Nullable<Int32>` (the setter is a bare `int32`):

- A `Nullable<V>` source — a genuine Kotlin `Int?` (`threadLocalInt.Value = someIntQ`) — is **unwrapped** to the bare
  `V` the slot expects (bir2cir emits the `nullableValue` = `Nullable<V>.get_Value()`). If the source is dynamically
  `null` at runtime, `get_Value()` throws `InvalidOperationException` — the faithful "there is no value to store into a
  null-less slot" outcome (contrast Kotlin/JVM, where the boxed slot would just hold `null`).
- A **literal `null`** source (`threadLocalInt.Value = null`, compile-legal under platform laxity) is a **loud bir2cir
  emit-time error** — a CLR value type has no null representation, so a silent `default(V)` (0) would mask a user bug.
  Use an explicit Kotlin `Int?`-typed property/variable when you need nullable value storage.

Only a **bare** value slot triggers this: a genuine `Nullable<V>` .NET property (a real `int?` slot) or a
`ThreadLocal<Int?>` (a `Nullable<Int32>` slot) keeps the source verbatim, and a reference slot (`ThreadLocal<String>`)
is untouched — a `String!` platform reference has a real null.

### 9c. Non-null CONTRACTS on the public surface — fail-fast at the callee boundary (#6)

Independent of platform-type laxity (§9a is a CALLER-side fact), DotKt synthesizes JVM-Kotlin-style design-by-contract
checks on the CALLEE side of the PUBLIC/PROTECTED surface, reproducing (and slightly extending)
`Intrinsics.checkNotNullParameter`. These are ordinary BIR emitted by kotc (visibility + nullability are frontend
facts); kotc names no CLR type — `kotlin.NullPointerException` resolves to the BCL exception via the same
`@ClrTypeAlias` path a user `throw NullPointerException(...)` uses.

- **Parameter preconditions.** Every PUBLIC or PROTECTED member (top-level fun, member fun, constructor, property
  setter, default interface method, and `@PublishedApi internal`) checks each NON-NULL REFERENCE **value parameter** at
  entry: `if (p == null) throw NullPointerException("Parameter specified as non-null is null: <owner>.<method>,
  parameter <p>")`. A null crossing a boundary (a platform `T!`, an unsound cast, reflection ignoring NRT) into such a
  param fails fast at the entry with a Kotlin-messaged NPE instead of propagating to a later, mis-sited `NullReferenceException`.
- **Return postconditions (a DotKt addition beyond JVM Kotlin).** A NON-NULL REFERENCE return of a public/protected
  member (top-level/member fun, property getter, default interface method) is checked at each `return`: the value is
  bound to a temp, yielded when non-null, else `throw NullPointerException("<owner>.<method>, non-null return value is
  null")`. This guards a null leaking OUT via a platform type or an unsound generic — the callee promised non-null.
  SUSPEND functions are excluded (kotc emits their body plainly; bir2cir's Continuation state-machine rewrites the
  returns, and wrapping would collide with that shape).

Scope discriminator, and the deliberate deviations from JVM Kotlin (both directions share the same discriminator):
- **Primitive and unsigned types are skipped** (`Int`/`UInt`/…), as are nullable `T?`, `Unit`, and `Nothing`.
  User-defined Kotlin `value` classes are reference wrappers (§5f), subject to the same non-null contracts
  as ordinary classes, including explicit casts.
- **Type-parameter-typed params are skipped ENTIRELY.** On the CLR generics are REIFIED, so a bare `T` may instantiate
  to a value type; a null-check would force a box and be meaningless. Stricter than JVM (which erases `<T : Any>` to
  `Object` and DOES check it) — a `clr-all-type-args-reified` deviation.
- **Receivers are NOT checked** (dispatch or extension), only value parameters. A dispatch receiver can never be null;
  an extension receiver can be LEGITIMATELY null on the CLR — a Kotlin extension on a companion object
  (`fun String.Companion.format(...)`) lowers to a static method whose receiver is a null singleton (companion-object
  elision), so asserting it fires spuriously. JVM asserts the extension receiver; DotKt does not.
- **private/internal/local/inline members are skipped** — trusted within the module; and an `inline` body travels as a
  splice payload, so a check would apply inconsistently (cross-module vs same-module splices).
- **Constructor preconditions land AFTER the base/`this` ctor delegation** (the delegation rides a separate BIR field),
  not before `super()` as on the JVM — so a null user param first dereferenced by a base-ctor argument NREs before the
  friendly NPE. An accepted ordering deviation.

## 9b. `System.Byte` is UNSIGNED — it maps to `kotlin.UByte`, not `kotlin.Byte` (STRICT, #53)

Kotlin's `Byte` is **signed** (−128..127); the CLR's `System.Byte` is **unsigned** (0..255). So the mapping is strict
in both directions, exactly parallel to the wider unsigned widths (`UInt16↔UShort`, `UInt32↔UInt`, `UInt64↔ULong`):

| Kotlin | .NET | why |
|---|---|---|
| `kotlin.Byte` (signed) | `System.SByte` | both signed 8-bit |
| `kotlin.UByte` (unsigned) | `System.Byte` | both unsigned 8-bit |
| `kotlin.ByteArray` | `System.SByte[]` | signed native array |
| `kotlin.UByteArray` | `System.Byte[]` | **unsigned native array** |

Consequences:
- A .NET `byte` member (return/param/field) surfaces to Kotlin as **`UByte`**, and a `byte[]` as **`UByteArray`** (the
  specialized primitive array — a native `System.Byte[]` at the CLR boundary, **not** `Array<UByte>`). A
  .NET byte value `200` reads as `UByte 200`, where the previous lossy collapse to signed `Byte` gave `-56`. This makes
  `UByte`/`UByteArray` round-trip faithfully through a DotKt emit → re-consume cycle.
- Direct `UByteArray` storage uses a native `System.Byte[]` (like `ByteArray` uses `System.SByte[]`).
  The same distinction applies at 16, 32 and 64 bits. Kotlin `Any`, interface and generic slots retain the
  unsigned array's value-class identity and its upstream `Collection` and `Iterable` contracts. The carrier
  holds the original vector; it does not copy elements or attach a global view to the vector. A signed array,
  `Array<UInt>` or raw CLR array received as `Any` does not thereby become a Kotlin `UIntArray`.
  A saved view keeps its own backing if a native `ref` or `out` call replaces the variable's vector.
- CLR compilation implicitly opts in to `kotlin.ExperimentalUnsignedTypes`, including the `UByteArray`,
  `UShortArray`, `UIntArray` and `ULongArray` APIs routinely exposed by native interop. Direct CLI and SDK
  compilation share this platform policy; a source or compiler opt-in remains valid but is not required.
  Upstream annotations are unchanged, and unrelated experimental APIs still require their own opt-in.
  This does not change other Kotlin targets or unsigned values' representation and semantics.
- Native arrays cannot host Kotlin instance method bodies. For generic and signed primitive arrays,
  `bir2cir` places those bodies in static helpers with an explicit native-array receiver. For unsigned
  arrays, the selected value class provides the instance members. Its iterator reads live storage and
  produces unsigned elements rather than borrowing the signed array's iterator. `ilemit` consumes the
  selected CLR calls without choosing a representation.
- When consuming the frontend stdlib KLIB, all Kotlin array classifiers expose `System.Array` as their
  CLR-platform base during frontend type checking.
  Primitive, unsigned and generic arrays can be assigned or passed to that base, including through a generic
  upper bound. Overload resolution sees the same relation. For an unsigned view this passes the same
  backing array, not a copy of its elements. The selected
  CLR declaration still owns its exact parameter type. This does not make unrelated values such as strings or
  collections assignable to `System.Array`, or change Kotlin array element variance or storage rules.
  Its public instance members and inherited statics are available too: for example `xs.Length`, `xs.Clone()`
  and `CharArray.Clear(xs, 0, xs.size)`. As for other inherited members, they take precedence over same-named
  extensions; a user-defined `IntArray.Length` extension, if present, is shadowed by the native member.
- **Signed and unsigned byte arrays:** `UByteArray.toByteArray()` and `ByteArray.toUByteArray()` copy the underlying
  bytes with the opposite signed interpretation. `asByteArray()` and `asUByteArray()` share storage instead, so
  mutations through either view are visible to the other. Scalar `UByte.toByte()` and `Byte.toUByte()` reinterpret
  a single 8-bit value.

## 9c-bis. Nullable carrier arguments and explicit representation frames

`Int?` is `System.Nullable<int32>` and `String?` is a bare `string` plus an NRT byte (§9). Neither shape can express
`T?` for an **unconstrained** type variable: `Nullable<T>` requires `T : struct`, and a bare `!T` slot collapses a
null to `default(T)` — at `T = Int` a `null` written through it reads back as `0`, and `ldnull` into an `int32` slot
does not even pass JIT verification. A CLR generic construction is also invariant unless its declaration says
otherwise: `Box<object>` is not a substitute for an existing `Box<string>`. Representation must therefore agree
between an open declaration and each closed use, without copying the object or changing its identity.

> **A direct concrete value-type `V?` slot remains `System.Nullable<V>`; a direct unconstrained `T?` slot is
> `object`. In a reified argument position, a concrete nullable value type uses `object`, a reference type keeps
> its reference representation, and an open `T?` uses an explicit companion generic parameter `N(T)`.**

For example, the ordinary parameter `T` and its nullable companion close to `string, string` for `T = String`,
and to `int32, object` for `T = Int`. Thus an open `Box<T?>` is `Box<N(T)>`: both an existing `Box<String?>` and
an existing `Box<Int?>` reach the matching construction unchanged. Passing an open type variable forwards its
companion from the caller's frame. The rule applies to constructed arguments and array elements;
it does not replace ordinary `Box<T>` values with existential interfaces. Ordinary Kotlin function slots
instead use the identity-preserving representation in §8e-bis.

Native delegate slots retain the selected CLR declaration's convention. For example a native
`Func<Nullable<int32>, string>` keeps that exact signature. A Kotlin `(Int?) -> String` value instead uses
`Func<object, object>`; SAM conversion bridges these signatures without changing an authored method's slots.

A directly generic Kotlin storage slot uses a separate value-storage companion while its ordinary argument
retains the original CLR construction. A Kotlin callable and its implementation publish the same declared value frame,
independently of the implementation body. Compiler-generated shared cells follow the same storage rule.
A CLR override or intrinsic instead retains the selected native declaration's generic arity and signature.
Additional representations required only by a virtual implementation belong to a private body entry; they do
not enlarge its published dispatch slot. Source constraints and role correspondence remain explicit metadata,
not facts reconstructed from a physical companion's index or a method's spelling.
An ordinary Kotlin callable's directly generic scalar parameter or result transports
an opaque `object` value instead of extracting its caller's closed CLR `T`. Its source
type and generic construction witnesses remain explicit metadata. This also applies
to inherited and virtual Kotlin callables and DLL consumers. Concrete scalar slots,
native CLR declarations, constructors/fields and supported managed-reference locations
retain their exact physical types; consuming an opaque value there performs the
required checked extraction. Collection query entry barriers retain their selected
contract's representative-bound/concrete guard rather than using this ordinary-call rule.
Suspend return transport remains owned by suspend lowering: its cold object entry
and exact public CLR Task result are not ordinary scalar MethodDef return slots.
An array argument's value-storage companion is `System.Array` for both open and closed
instantiations; its ordinary argument still names the exact native array witness. This
keeps a separately compiled `Cargo<Array<T?>, U>` consistent with its concrete consumer.

Constructed value types such as `KeyValuePair<K,V>` follow the same concrete nullable-value rule as `Int`.
Concretely:

| Kotlin | CLR |
|---|---|
| `fun f(x: Int?)`, `fun f(): Int?`, `val x: Int?` | `Nullable<int32>` — the direct slot is unchanged |
| `fun <T> f(x: T?)` | `object` — no CLR slot expresses an unconstrained `T?` |
| Open `Box<T?>` | `Box<N(T)>` in the declaration's explicit frame |
| Open Kotlin `Array<T>`, `Array<T?>`, star/use-site-projected array value slots | `System.Array`, retaining the allocation's runtime component |
| `List<Int?>` / `MutableList<Int?>` ordinary values | `object`; the exact native list's nullable-element storage remains boxed |
| `Map<String, Int?>`, `Pair<Int?, String>`, `Box<Int?>` | `object`, `Pair<object, string>`, `Box<object>` |
| `Array<Int?>` | `object[]` |
| `(Int) -> Int?` | `Func<object, object>` — ordinary Kotlin function carrier |
| `(Int?) -> String` | `Func<object, object>` — ordinary Kotlin function carrier |
| `f<Int?>(…)`, ordinary `Comparable<Int?>` value | instantiated at `object`, opaque `object` value; exact native comparison descriptors retain `IComparable<object>` |
| `List<String?>`, `Array<String?>`, `(String?) -> R` | `object`, `string[]`, `Func<object, object>` for boxable `R` |

**Why the two positions differ.** The Kotlin type system's contract for an unconstrained `T?` is a runtime null for
every `T`, which is more than a reified CLR argument expresses — so a generic position has to box. A scalar slot has
no such meeting to arrange: nothing is reified over it, so it keeps the CLR-native `Nullable<V>`, which is what a C#
caller expects to see and what interop is written in. `object` is not an approximation for the boxed case, it is the
CLR's own boxed form of a nullable value: boxing an empty `Nullable<V>` produces a genuine null reference, and
`unbox.any Nullable<V>` accepts a null back into an empty one, so the two interconvert in one verifier-clean
instruction and **null stays distinct from `0`**. Native scalar storage and native `List<Int>` element storage
remain monomorphized and unboxed; opaque Kotlin generic callable values use the separate rule above.

Frame demand is structural, not inferred by chasing upper bounds. A nullable argument can require a companion even
when its source variable has a reference-only bound. Ordinary source parameters retain their constraints. Companions
are implementation parameters, not new Kotlin parameters or a requirement that users add a `reified` modifier.

In an exact physical frame (including an exact closure), an ordinary parameter also carries a CLR upper bound naming its nullable-argument companion, when present.
The companion closes to the same reference type or to boxed `object` for nullable values; it is not the scalar
`Nullable<V>` representation. This states the physical relation needed when Kotlin supplies `T` and `T?` to a
declaration with a dependent type-parameter bound. No such relation is inferred for storage companions. The original
Kotlin bound list is recorded separately before adding the physical constraint, including an explicit empty list for
an originally unbounded parameter. Readers replace physical bounds with that complete source list; they do not expose
the implementation-only companion as a Kotlin type parameter or bound.

A projected Kotlin method can instead receive separate witnesses for the class bound and the nullable argument.
For example, given `Item<T> : Root(), Mark`, a call at `Item<*>` can use `Root` to prove the class bound while a
native `List<A?>` must retain its actual element type, the Kotlin value interface for `Item<*>`. The projected entry
does not require `Root` to implement that interface. Forwarding to another Kotlin method uses the constraints of
the selected entry; calling a fixed CLR method must still satisfy its authored constraints. Neither the native list
nor its elements are copied, and the caller need not add a cast.
An open Kotlin member with independently required class and nullable witnesses follows the same single-slot rule as
other projected virtual methods: C# callers can use the exact entry, but overrides and interface implementations use
the projected entry. Both paths dispatch to that implementation.

Each frame records its source arity, the source indices requiring nullable companions and the physical slot order.
Nested types preserve the entire enclosing CLR parameter prefix using that explicit correspondence. Owned TypeDefs
and independent nonvirtual methods may include body-only demands. A virtual method's body-only demand must not grow
its dispatch slot: private implementation entries select reference/value representations without changing the
published slot. Independent inline methods retain their body and lambda operations in their own expanded frame.

The formula holds recursively and everywhere the slot's type is written — method return, method parameter,
constructor parameter, field, property, body local, nested type argument, array element, delegate component,
supertype edge, generic constraint, and the signature a call is resolved by. A **use** of a slot `s` is typed
`Subst(Materialize(declared, declarationFrame), closedPhysicalArguments)`. Declaration-owned descriptors use that
declaration's frame; supplied arguments and expression results use the caller's frame. No cast between unrelated
invariant constructions is introduced to repair a disagreement. A CLR alias retains only its ordinary arguments;
the extra implementation parameters do not alter the native CLR TypeDef's arity.

The Kotlin surface survives through explicit metadata, which a re-consuming DotKt reader recombines:
the selected FIR declaration supplies the Kotlin type. An erased slot in `[KotlinDotKtAbi]` can point at its
source position; the ordinary `[Nullable(2)]` NRT byte carries the outer `?`. A TypeDef can also require
non-native hierarchy edges, as in `class E : Sink<Int?>` or `class Box<T : Sink<Int?>>`. The type and method
records preserve their respective physical frames and bound differences, not a copy of the FIR bounds.
`dll2klib` consumes those facts to hide companions and restore source variables, rather than deriving a frame from
parameter names or CLR arity. A class type parameter's ordinary CLR constraint rows are projected directly: an unmoved
`class Box<T : Sink<String>>` retains that bound, while the carrier replaces only bounds whose Kotlin type arguments
were erased. The physical-only roots and flags cannot be represented as Kotlin nominal upper bounds: a type or member
parameter's `System.ValueType`/`System.Enum` rows, including the modified `ValueType` row used by `unmanaged`, are
omitted from the KLIB. bir2cir validates them together with CLR
`class`, `struct`, and `new()` flags against every referenced constructed type before CLR type lowering, and against
every generic member use after exact member resolution identifies the authoritative MethodDef. The selected
declaration's generic variables stay in its own frame; each supplied argument is evaluated in the caller's lexical
frame.
This test is against the emitted CLR shape, not Kotlin call syntax: a rich enum is physically a reference class and
does not satisfy a CLR `System.Enum` row, while a constructor whose arguments are all defaulted is still not a CLR
parameterless constructor unless the emitted metadata contains a public zero-parameter `.ctor`.

**Restoring the surface is only half of consuming it.** Consuming `unwrapSlot(slot: Slot<T?>)` also closes the
producer's physical frame: `T = String` selects `Slot<string>` and `T = Int` selects `Slot<object>`. Existing values,
fields, managed references and constructor signatures must agree with those exact constructions. Metadata is trusted
compiler input; older generated artifacts are unsupported and missing frame facts are not reconstructed from names,
layout or bodies. This representation is internal ABI, not a compatibility promise to older compiler versions.

What this is observable as:

- **Boxing.** A `T?` argument, return, field or local at a value instantiation allocates. `Cell<Int>(5)` where the
  slot is `T?` boxes the `5`; `Cell<Int>(x)` where the slot is `T` does not.
- **`===` on two boxed values is `false`** even when they are equal, because each crossing produces a fresh box and
  the CLR has no small-integer cache. This is the same rule as §5a-bis, reached through the erasure instead of
  through an explicit `Any` — `val a: Int? = 1; val b: Int? = 1` compared as `T?` through a generic slot is `false`.
- **Narrowing null to a physical value-type slot throws** because `unbox.any` on a null reference raises
  `NullReferenceException`. A non-reified unchecked generic return and its directly initialized generic local
  can retain the erased object until a typed consumer needs that narrowing, as described in §2; merely storing
  an unused result must not force the exception earlier. Concrete and reified cast operations still perform
  their explicitly resolved checks.
- **Reflection loses intensionality.** `GetType()` on a value read out of an erased slot reports `Int32`, not
  `Nullable<Int32>` (the CLR has no boxed `Nullable<V>` — that is the same collapse the representation relies on),
  and an absent value has no object to ask at all. The semantic type comes from the DotKt metadata, not from
  reflection.
- **A C# consumer sees `object`.** `fun <T> firstOr(x: T?, d: T): T` surfaces as
  `static T firstOr<T>(object x, T d)`, so a C# caller passes `null` or a boxed value rather than a `T?`.

### Nullable arrays: concrete value elements use `object[]`

An array element is the position where the erasure is hardest to miss, because `object[]` and `Nullable<int32>[]` are
**unrelated** CLR types: array compatibility requires reference-compatible elements (ECMA-335 I.8.7.1), and no cast
converts one to the other. `Array<String?>` keeps `string[]`, `Array<Int>` keeps `int32[]`, and `IntArray` is
untouched.

What this is observable as, beyond the boxing already listed above:

- **A .NET `int?[]` has no Kotlin counterpart, and calling the member that declares it is REFUSED** — the same
  crossing as any other foreign `G<int?>` (below). It was not usable before either (it collapsed to `IntArray`,
  dropping the element's `?`), so this is the same gap named honestly rather than a new one — but it now fails with
  a message instead of with a wrong array.
- **`Array<Int?>` surfaces to C# as `object[]`, not `int?[]`.** A C# caller passes and receives `object[]`, and each
  element is a boxed `int` or a null.
- **Elements box on the way in and unbox on the way out.** `a[0] = 5` boxes; `a[0]` reads the box back. This is the
  Kotlin/JVM `Integer[]` shape rather than the CLR `int?[]` one.
- **`is Array<Int?>` loses precision.** Every `Array<X?>` at a possibly-value `X` has the same runtime type, so a
  runtime test cannot tell `Array<Int?>` from `Array<Boolean?>` — the semantic element comes from the DotKt metadata,
  as it does for every other erased slot.
- **A generic instantiated at a nullable value type is instantiated at `object`.** `listOf<Int?>(null, 2)` and
  `arrayOfNulls<Int>(3).copyOf(4)` alike bind their type argument to `object` — for the array because that is the
  only instantiation whose `T[]` parameter the receiver inhabits, and for the collection because that is what
  `List<Int?>` is. The two agree by construction, which is what lets an `Array<T>` extension over an `Array<Int?>`
  hand its `List<object>` result to a declared `List<Int?>` slot.
- **A definitely-not-null element is distinct from the original nullable element.** When an inline
  call selects `T & Any` from a nullable value argument, array allocation, reified class literals,
  and reified checks use the selected non-null element representation. Other uses of the same
  argument can still use the nullable representation.
- **Open Kotlin arrays keep their allocation's runtime component.** An open `Array<T>` or `Array<T?>`,
  `Array<*>`, or use-site-projected array value slot uses `System.Array`; it does not force the existing allocation
  to have the caller's concrete `T[]` shape. This includes `Array<out Any?>`, the readable approximation of an
  existential generic owner's `Array<T>` property. The source array type remains in Kotlin metadata.
  Element reads and writes are explicitly lowered by bir2cir. Stores retain component checks and do not acquire
  `Array.SetValue`'s numeric-widening or null-to-default behavior. Array identity and aliases are unchanged;
  `copyOf` creates an independent allocation and preserves the receiver's runtime component where its nullable
  result permits it.
- **Projected array classification uses the same storage rule.** Casts and `is` tests against `Array<*>` accept
  value- and reference-component vectors without copying. An `in X` component has readable bound `Any?`, so
  `as Array<in X>` does not require the allocation's component to be `X`; an incompatible subsequent store throws
  `ArrayTypeMismatchException`. Nested open components accept their selected `System.Array` storage as well as
  native vector components. Reads of Kotlin generic elements use their declaration's projected storage;
  reading back an unchecked element does not cast it to a closed CLR instantiation.
- **Enum arrays retain their element identity.** A Kotlin type test or cast cannot reinterpret an enum vector as
  its underlying primitive vector or a different enum vector, or vice versa. This also applies inside jagged
  arrays. It does not change signed/unsigned primitive storage views or the erased bounds of open components.
- **An unchecked generic array cast checks the erased component bound, not the caller's concrete `T`.**
  `arrayOfNulls<Node>(n) as Array<T?>` inside `fun <T : Node>` is valid internal storage. The cast checks vector
  shape and Kotlin's representative upper bound (class bound, otherwise first interface bound), including nested
  array shape. It does not check every intersection bound. A concrete or reified array cast still checks its
  concrete component; exporting that `Node[]` as `Array<Item>` can therefore fail at the concrete boundary.
  An opaque Kotlin alias component uses its erased `Object` component as valid storage; a different
  actual component must still provide the requested classifier. The erased component cannot identify the source
  alias or its type arguments, and it does not make an unrelated `String[]` a collection-component array.
- **An open generic element is an erased value until a typed consumer requires extraction.** Reading `xs[0]`
  from `Array<T>` does not by itself narrow to the caller's concrete `T`; ordinary local aliases, assignments,
  loop variables, object consumers and constructor delegation can retain that erased value, including null.
  An explicit non-reified generic cast checks its representative bound. Bound-member dispatch checks the
  selected member's owner. Ordinary non-reified Kotlin generic scalar forwarding
  retains the opaque value, including through a generic return and another DLL;
  concrete/native calls and storage still require their actual physical slots. A local
  passed by managed reference keeps the selected native parameter's exact element type for its whole storage
  lifetime; initialization and later assignments must satisfy that location, and repeated references alias it.
  Fresh value-component reads can therefore be distinct boxes for `===`; a saved alias or an existing boxed/reference
  element keeps identity, while a real typed consumer retains its required extraction (§5a-bis).
- **Native array boundaries remain exact, with no manual conversion API.** CLR arguments, results, overrides,
  nested native generic constructions and supported `ref`/`out` or live-reference locations retain the selected
  declaration's native array shape. Crossing from open Kotlin storage checks that shape without copying or
  changing aliases. Kotlin allocations carry a separate element witness: native value types stay native,
  while a Kotlin generic element can use its declaration's erased storage.
  Attribute constructor/field signatures and attribute blobs likewise retain concrete CLR array types, not open
  array storage; this does not change ordinary projected array slots on an annotated Kotlin method.
  A collection factory's native container element, key or value argument is such a witness too;
  storing an open array in that container checks its exact array shape at the insertion edge.
- **Sharing a mutable collection does not freeze or recursively validate its contents.** If CLR code retains
  a Kotlin `MutableList<Any>` and Kotlin later adds a representable array, a CLR reader using `IList` and
  `System.Array.GetValue` observes the same reference elements. That reader has not requested a typed `T[]`.
  If an unchecked Kotlin write put a value in the array that its native element type cannot represent, the
  indirect read is not guaranteed to recover that value or to throw at a particular point. This does not
  change Kotlin-only reads and writes or the exact checks at direct typed CLR boundaries.

An array element is therefore not a special case but the most visible instance of the general rule, and a generic
that carries an element from an array into a collection stays consistent: `fun f(xs: Array<Int?>): List<Int?> =
xs.toList()` forces `T = object` at the receiver and hands back a `List<object>`, which is exactly what the declared
`List<Int?>` slot is.

Collection-to-array conversion uses the upstream common helpers. A supplied destination is reused when large enough;
otherwise a new array retains the destination's actual CLR component. Spare entries are not modified: CLR follows
the non-JVM contract, not JVM null termination. Reified `Collection<T>.toTypedArray()` allocates its native component
directly and enumerates once, without an intermediate boxed array.

### Ordinary .NET `G<int?>` crossings are refused; explicit bottom collection views remain checked

The rule makes `object` the only argument Kotlin can put in a reified position for a nullable value type, so **no
Kotlin expression's physical form is `List<Nullable<int32>>`**. A .NET API may still declare one — `List<int?>`,
`Dictionary<string, int?>`, `int?[]` — and a resolved foreign declaration is authoritative: the erasure never
restates what a CLR member declares. The two do not meet, and neither can be bent to the other: `List<object>` and
`List<Nullable<int32>>` are unrelated invariant reified generics with no conversion between them, and adapting by
copying would give the argument different identity and different mutation semantics than the Kotlin source says it
has. Such crossings are refused at compile time, except for the checked readonly edges below; they are not silently
restated as object-generic CLR signatures.

An explicit read-only native view of a declaration-proven bottom collection is a narrow exception.
For a closed nullable value element, the view implements both the canonical object-reified Kotlin
storage face and the exact CLR nullable face on the same object. Reusing that stored view at a native
boundary preserves its identity, including when passed as `object`; it does not copy elements or
recreate an adapter for each call. Its compiler-owned recovery capability retains the original Kotlin
source. An explicit cast back to a Kotlin collection checks the actual returned value and recovers that
source when present: a native method is not assumed to return its argument. Canonical source casts
still preserve an already compatible object-generic value and its identity; that alone does not
prove it has the exact nullable CLR face. A selected readonly CLR parameter performs a checked export:
it reuses a real compatible native face, or creates the readonly-bottom view; incompatible values throw
`InvalidCastException`. Mutable bottom sources do not acquire fabricated readonly nullable faces.

A collection-classifier recovery may carry the actual native return through its object ABI, including
expression-local null-check staging, and then apply the ordinary Kotlin classifier to the actual value.
Safe and checked casts agree on supported foreign Set values. This permission follows only the result
delivered to recovery, not unrelated call arguments or escaping values elsewhere in its operand.
Native nullable collections are not generally imported into typed object-generic storage, and mutable,
ref/out and implementing-slot rules are unchanged.

**Constructing the .NET type by hand is not a way round it**, and the refusal deliberately does not suggest one:
`System.Collections.Generic.List<Int?>()` written in Kotlin erases its own argument the same way and produces a
`List<object>`, so it does not create `List<Nullable<int32>>`. The readonly export check above is not a mutable
storage conversion. What does move is the .NET surface — an overload whose argument is
object-typed, or whose element is not a nullable value type — or keeping the value on the .NET side of the boundary
entirely. This is a real source break against a .NET API that declares such a member: `Api.CountPresent(NetList<Int?>())`
compiled and ran before the erasure and is refused now, exactly as an `int?[]` parameter is.

**Only a REIFIED-ARGUMENT position is a crossing.** A direct `Nullable<V>` parameter or return is untouched — a
Kotlin scalar `Int?` IS a `System.Nullable<int32>` — and a native delegate's concrete parameter also keeps
its declared `Nullable<V>` slot. A lambda can SAM-convert to that native delegate; a stored Kotlin function
uses an adapter between its object carrier and the exact native slots. This does not make the native
delegate and the Kotlin function type identical (§8e).

**The same crossing at the IMPLEMENTING position is refused too.** A Kotlin type can meet the slot by DERIVING from
a .NET type that declares one — `class C : ITake` for a C# `interface ITake { string Take(List<int?> xs); }` — and
there the crossing is in the slot the type must fill rather than in anything it calls. Emitting the declaration's
own signature would not help: no Kotlin type states that position, so the body could not name the value it is
handed, and the mismatch would move out of load time and into the body. The claim is exactly that narrow — a body
whose parameter type no Kotlin expression inhabits is not expressible here, not that no CIL exists — and it is why
the refusal names the deriving type, the supertype that declares the slot, and the member.

**It fires only where THIS type is obliged to fill THAT slot**, which is a question about the type and not about
what it inherits. The slot is looked for over the whole supertype graph, transitively and across provenances (a
.NET interface reached through another .NET interface, or through a Kotlin one declared here), in the frame the
deriving type constructs it in (a `Base<String>`'s `Put(T, List<int?>)` is `Put(String, …)` here), and EVERY virtual
member counts — a property's `get_Items`, an event's `add_E`, an indexer's `get_Item`. But an obligation is only
discharged by a body, so:

- a Kotlin `interface KI : ITake` and an `abstract class KA : BTake()` are ACCEPTED. Neither is instantiable and
  neither emits a body; Kotlin re-declares the inherited member on them as a fake override, which states the slot
  again and fills nothing. Their concrete subclasses are refused instead, wherever they are declared.
- an abstract slot that some .NET type in the chain already implements is nobody's obligation, so a Kotlin class
  below that implementation is ACCEPTED — including where the implementation is an EXPLICIT one, whose CLR member
  name is qualified with the interface it fills.
- a CONCRETE virtual is refused only where this type actually overrides it, decided by the signature the override
  would physically state — the erased image of the slot — and not by the member's name and parameter count. So with
  a .NET `Take(List<int?>)` beside a `Take(string)`, overriding the `String` one is an ordinary program.

WHICH SOURCE SLOT A BODY BELONGS TO IS NOT A PHYSICAL QUESTION. That image is an ordinary .NET signature, and a
sibling slot may state it outright: with a real `Take(List<object>)` beside the `List<int?>` one, the Kotlin
`override fun Take(xs: List<Int?>)` and `override fun Take(ys: List<Any?>)` emit the SAME CLR member. The first is
the crossing's and is refused; the second fills the sibling and is accepted. They are told apart by the fact this
erasure recorded on the declaration — at a position it moved, the parameter carries its pre-erasure Kotlin type on
the erased role in `[KotlinDotKtAbi]`. Letting the sibling's existence discharge the crossing instead accepted both, and the CLR
then bound the emitted body to the `object` slot while a call through `Take(List<int?>)` ran the base
implementation: a silently wrong answer, which is the outcome this refusal exists to prevent.

That record is READ and not counted, because its PRESENCE says only that the erasure moved this parameter. The
sibling slot need not be on the same supertype and its argument need not be a reference: `List<Boolean?>` records
its pre-erasure type exactly as `List<Int?>` does and erases to the same `List<object>`, so a Kotlin class filling a
DotKt supertype's `Take(List<Boolean?>)` beside a foreign `Take(List<int?>)` is ACCEPTED — the record says
`List<Boolean?>` and the crossing slot says `List<int?>`, and they are two slots. The comparison is made at exactly
the positions the erasure moved, and it reads the Kotlin name and the CLR one as the same type through the stdlib's
own `@ClrTypeAlias` (`kotlin.Int` IS `System.Int32`).

The consequence a Kotlin author can see is where a DotKt supertype's slot states the crossing's type EXACTLY —
`interface KSink { fun Take(xs: List<Int?>): String }` beside a foreign `Take(List<int?>)`. That body states both
slots and is REFUSED, even though filling only the Kotlin one would have a valid lowering. The type it wrote is the
uninhabitable one, so there is nothing in the source to choose with; naming a different element type for the Kotlin
slot separates the two.

### Delegate targets and ordinary function carriers

Ordinary Kotlin function values use §8e-bis: boxable parameters and results are `object`, whether their source
types are concrete or generic. Thus both `(Int?) -> String` and `(T?) -> String` use `Func<object, object>`.
Metadata-proven byref-like slots stay exact because they cannot be boxed. Native nominal delegates instead
retain their selected declaration's physical signature, including concrete `Nullable<V>` parameters.
Compiler-generated targets and adapters must satisfy that delegate's parameter and return compatibility;
representation conversions belong in their bodies, not in an unrelated authored method's declaration.

A callable reference never makes the authored declaration itself the movable delegate target. kotc synthesizes a
static forwarder for `::fn` (including an explicit companion receiver) and a receiver-capturing closure for an
ordinary `expr::member`; each calls the selected declaration with its frontend identity and declared signature
intact. A member projected from a foreign CLR assembly uses the same compiler-owned closure; bir2cir resolves its
physical owner, overload, value-type capture conversion, and dispatch slot from the selected CLR declaration.

The adapter is not the reflective declaration. A genuine function reference exposes its Kotlin name through
`KCallable.name`, including when first stored as an ordinary function value. Ordinary lambdas are not reflective.
Genuine references with the same selected declaration, type application and bound receiver instance compare
equal. In particular, two references to the same local function can remove one another from a Kotlin listener
list even when created by different calls. Each still invokes its own captured environment. Lexical captures
are not bound receivers, and equality does not make the underlying CLR delegates interchangeable.
A reference adapted by Kotlin for default arguments, varargs, result discard or suspend conversion
does not acquire a reflective view. A second reference with the same adaptation can nevertheless remove the
first from a Kotlin list. Without lexical captures the equivalent delegate also removes a handler registered
with a CLR event. With captures, including captures in an omitted default, keep the original handler for CLR
unsubscription: two equal Kotlin references can invoke different environments. Different receiver instances
remain distinct even if their own equality methods say otherwise; separately boxed value-type receivers
are distinct instances. Sharing does not root the callable or its
receiver. For a suspend reference, starting a coroutine still uses the selected cold state machine.

For `fun <T> invokeNullable(block: (T?) -> String)`, the function slot is `Func<object, object>` whatever
`T` is. When a callable reference enters it (`invokeNullable<Int>(3, ::handleQ)`), bir2cir gives the synthesized
target the object-carrier signature and inserts the argument/result conversions inside its forwarding body. The authored
`handleQ(Nullable<int32>)` remains unchanged. The same rule works across a DLL/KLIB boundary because the restored
declaration identity stays on the inner call. A lambda follows the same compiler-owned target rule.

### An override that narrows a `T?` slot keeps its own signature and gets a bridge

`class IntSink : Sink<Int>` overriding `Sink<T>.accept(x: T?)` writes `override fun accept(x: Int?)`. The CLR slot it
must fill is the base's erased `accept(object)` — the erasure belongs to the *declaration*, not to the type argument —
but the override's own declaration is `Int?`, which erases to `Nullable<int32>` like any other concrete `Int?`. Both
are true at once, so both are emitted:

> **The override keeps `accept(Nullable<int32>)`, and a compiler-generated private bridge with the base slot's exact
> signature (`accept(object)`) carries the MethodImpl and forwards to it.** One bridge fills every slot of that shape
> the supertype graph declares — the constructed interface, its own base interfaces, the base-class chain.

That graph is walked on **both sides of a module boundary**. A supertype declared in this compilation hands over its
slot list; one declared in a *referenced* assembly — including the stdlib, which is where `kotlin.Comparable` lives —
is read through the same slot metadata reader the argument axis uses, asked from the other end: every
override that must fill a slot names its owner and member, so the question is what THAT member declares. The
MethodImpl then names the CLR slot rather than the Kotlin member, which is how `compareTo` fills
`System.IComparable.CompareTo`.

So the type's Kotlin surface and its physical members agree, and both entry points work: through the base slot, and
through the override's own declared type — including from a separately compiled consumer, which type-checks against
the re-imported `accept(x: Int?)` and finds a member of exactly that signature. The bridge is private, so it is not
part of the Kotlin surface and cannot be called directly; a public one would re-import as a second `accept(x: Any?)`
overload and make `IntSink().accept("s")` compile.

The one position where the declaration still moves is a `T?` **nested** in a constructed generic: a base `Box<T?>`
erases to `Box<object>`, and `Box<object>` and `Box<Nullable<int32>>` are unrelated invariant reified generics that no
cast converts, so there is no forwarding body to write and the override's own `Box<Int?>` becomes `Box<object>`. Its
Kotlin type rides the erased role in `[KotlinDotKtAbi]`, so the surface still reads `Box<Int?>`.

### A covariant return keeps its narrow member and fills every referenced interface slot

Kotlin also permits an override to narrow only its result, such as an interface declaration returning `Base` and an
implementation returning `Derived`. CLR MethodImpl requires the body and declaration signatures to match exactly;
assignability of `Derived` to `Base` is not enough. DotKt therefore keeps the public `Derived`-returning member and
adds a private forwarding body returning `Base`, with an exact MethodImpl for each interface declaration it fills.
The body calls the distinct narrow member virtually, so an inherited bridge still reaches a further-derived Kotlin
override; its private physical name and broad signature keep that dispatch separate from the bridge itself.

This rule crosses module boundaries. kotc's override edge identifies the source declaration selected by Kotlin, and
bir2cir combines that fact with `ReferenceMetadataIndex`'s exact referenced MethodDef name, generic parameter shape,
parameter vector, return type, and physical declaring interface. It does not resolve the override again from names or
infer it from the lowered signature. If an intermediate interface redeclares the member, that declaration and the
generic root declaration are distinct CLR slots; when their physical signatures agree, one bridge body carries both
MethodImpl rows. The same construction applies to property getters, ordinary and method-generic functions, and a
legal `Nothing` return; the final Nothing-value sweep turns the forwarding call into a terminator before CLR type
lowering.

A spelling difference that lowers to the same CLR type (`void` / `System.Void`, nullability-oblivious wrappers, or an
exact alias) is not covariance and does not allocate a return bridge. Other slot passes retain ownership of their own
representation seams, and ilemit only emits the declarations and MethodImpl descriptors bir2cir has already stated.
Referenced suspend declarations are not routed through this bridge path until their logical result is carried
explicitly (#511); bir2cir does not reconstruct that missing Kotlin fact from the physical `Task<T>` signature.

### Erasure collisions are resolved by declaration identity

If Kotlin selects different declarations but their parameter and return types erase to the same CLR signature,
bir2cir allocates different MethodDef names and binds each call to its selected declaration. A collision is
refused if neither name can change, for example when both declarations explicitly request the same CLR name.

Method **generic arity is part of the signature** (ECMA-335 I.8.6.1.6), so the neighbouring pair does *not* collide and
keeps compiling: `fun <T> f(x: T?)` beside `fun f(x: Any?)` is two slots, and Kotlin reaches the generic one through
an explicit type argument (`f<Int>(3)`) and the non-generic one otherwise.

## 10. Round-trip fidelity

A DotKt assembly is re-consumed through a metadata-only reference KLIB. Standard KLIB declarations preserve
classes, objects, enums, value classes, companions, type aliases, functions, properties, generics, bounds,
variance, sealed modality, function types, visibility, and Kotlin modifiers. DotKt carrier attributes supply the declaration facts
that cannot be recovered from the lowered CLR signature alone, such as file-facade ownership, suspend and extension
function shapes, inline payloads, collection identity, and Kotlin nullability. A source classifier's
qualified name retains its declaration path, including nested and companion-owned classifiers; the
physical CLR owner is recorded separately where needed for binding.

Current deliberate limits are:

- unmanaged pointers use the opaque `kotlin.clr.ClrPointer<T>` vocabulary and retain
  their CLR `T*` signatures. Function pointers use `ClrFunctionPointer<C, F>`:
  `C` names a `kotlin.clr.signature` convention (Managed, Cdecl, Stdcall, Thiscall,
  Fastcall, or Unmanaged), and `F` describes the native callable signature. This
  is not an ordinary Kotlin function or a delegate. Handles can be passed through
  projected CLR APIs and retained in native-signature fields, properties and locals;
  this feature does not add a direct Kotlin call operator for a native pointer;
- data and function pointers are unboxed native values, not reified Kotlin objects.
  They can pass through slots with the same pointer value type; signature modifiers stay on the
  declaration, not the evaluation stack. Operations requiring an object (including `as?` to an
  interface, runtime-class lookup, and string interpolation) are rejected during lowering.
  A native null pointer is not Kotlin's null object reference: obtain or test it through a
  pointer-typed CLR API instead of returning `null` or comparing the pointer with `null`;
- signature-only `Required<M,T>`, `Optional<M,T>`, `Array1<T>` through `Array32<T>`
  and `Value<T>` preserve native modifiers, non-vector array ranks and explicit
  value positions. In particular `Value<Unit>` means the Unit class, whereas a
  plain Unit native return means CLR void. Native pointers cannot occupy CLR
  generic arguments, but arrays of pointers remain array types. Generic/vararg/
  instance function pointers, bounded native arrays and unrepresentable modifier
  orders produce diagnostics. The compiler's emitter requires the .NET runtime
  10.0.12 or later for persisted function-pointer emission; because this is its
  process-wide runtime requirement, it applies to all DotKt builds, including
  those that do not use function pointers;
- native callable signatures retain the nominal CLR `Nullable<T>` constructor
  separately from NRT annotations on generic variables. A nullable Kotlin type
  variable alone is not an exact native signature description;
- Kotlin function arities 0..22 round-trip exactly; 23 and above has no CLR delegate and is refused (§8e-bis);
- arbitrary CLR custom-attribute applications are not reproduced as Kotlin annotation applications;
- SOURCE-retained annotations and compile-time-only facts such as contracts are not present in CLR metadata; and
- Ordinary `internal` declarations use CLR assembly visibility. `@PublishedApi internal` declarations may be
  physically public for cross-module inline/default use, but explicit declaration metadata restores Kotlin
  internal visibility for ordinary source access. There is no friend-module or `InternalsVisibleTo` wiring.

## Quick "this surprised me" index

- `inline` written but no lambda passed → ordinary call; nullable-sensitive generic operations still receive their witness. §2, §3.
- `reified` keeps Kotlin's ordinary source restrictions even though the CLR carries runtime generic types. §2.
- `tailrec` **is** tail-call optimized — kotc rewrites a self-tail-call into a back-jump loop, so deep tail recursion runs in constant stack like the JVM. §2b.
- Inlining is done by the backend at emit, not the frontend. §3.
- A non-local `return` into a cross-module inline lambda → works (body is carried in `[KotlinInline]`). §3.
- `println(true)` prints `True`, `println(4.0)` prints `4`. §5.
- `String.toInt()/toLong()/toByte()/toShort()` are strict base-10 (like JVM): no leading/trailing whitespace, no group
  separators, and a bad string throws `NumberFormatException` (a `catch (IllegalArgumentException)` also catches it). §5.
- `String.toDouble()/toFloat()` parse with **InvariantCulture** (a `,` is always rejected, never a group separator, so
  `"3,14".toDouble()` throws like JVM). The accepted grammar is otherwise .NET's `Double/Single.Parse`
  (decimal point, sign, exponent, `NaN`/`Infinity`); the JVM-only hex-float and trailing `d`/`f` suffix forms are **not**
  accepted. Failure throws `NumberFormatException`. §5.
- `String.format` uses the .NET composite format (`"{0}"`), not Java printf (`"%d"`). §5.
- `suspend fun` has no Continuation parameter — it returns `Task<T>`, and it starts **hot** (like C# `async`), not cold. §4.
- A `Span`/`ref struct` value is fine inside a `suspend fun` — until it has to survive a suspension, or be captured by a (non-inline) lambda; both are compile-time errors, mirroring C# CS4007/CS4012/CS8352. §4d.
- Ordinary `CharSequence` and `Appendable` slots surface as `object` and retain the original instance. §5b.
- Kotlin `Map` and `MutableMap` value slots surface to C# as `object`, preserving Kotlin covariance and unchecked casts; exact native dictionary declarations remain reified. Authored maps preserve their views; BCL-backed read-only views retain the selected dictionary. §5c.
- A function type of 17..22 parameters is not `System.Func`/`Action` (they stop at 16) but the stdlib's canonical
  `KFunc`/`KAction` — one definition for the whole platform. An extension receiver counts toward the arity, and
  23 and above has no CLR delegate at all and is refused — the frontend accepts it, the representation cannot.
  A `suspend` function type is not a delegate, so no arity limit applies to it. §8e-bis.
- A `value class` is a real (reference) class on the CLR — never erased, never a struct. §5f.
- A value a call supplies that the emitted CLR shape has no slot for is still evaluated (a static-field read runs a type initializer; a field read can throw) — only a literal/local/`this`-class load is dropped. §7a.
- A value-type `x?.suspendFoo()` across a suspension is no longer boxed: the conditional's slot is typed from its live branch, and a slot the backend cannot type is a compile-time refusal rather than a `kotlin.Any` box. §7b.
- A `fun f(): Nothing` returns `object` on the CLR, and a call to one in a value position is emitted as `throw f()` — nothing is merged, so `val r: String = if (c) x else f()` carries no cast and no ill-typed join. §7c.
- An auto-property's backing field is named `<Name>k__BackingField` (C# convention, `[CompilerGenerated]`), not `Name` — so reflection never sees a property and a field under one name. §5h.
- `System.Byte` is UNSIGNED → maps to `UByte` (and `byte[]` → `UByteArray`, a native `System.Byte[]`); `kotlin.Byte` is signed = `System.SByte`. `toByteArray()` copies; `asByteArray()` shares storage. §9b.
- `import System.Text.StringBuilder` and `kotlin.text.StringBuilder` are two distinct typed views of one CLR type; mixing them is a type error (cast to cross). §8b.
- A projected .NET class's statics remain direct static declarations (`Application.Start(...)`); no synthetic
  `.Companion` type or value is created. §8c.
- Two same-simple-named classes in different packages coexist (packages are namespaces now). §1.
- A reference type from a .NET assembly built WITHOUT `<Nullable>enable</Nullable>` arrives as a platform type `String!`, not `String`. §9.
- A null platform-type `String!` used as non-null does **not** throw at the boundary — no assertion is inserted; the null flows to the first dereference, where the CLR throws `NullReferenceException` (faithful to Kotlin, = JVM with call/param assertions off). §9a.
- DotKt libraries are re-consumed through ordinary reference KLIB declarations; the deliberate projection limits are listed in §10.
