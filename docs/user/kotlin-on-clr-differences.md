# Kotlin on the CLR — what's different from Kotlin/JVM

For 23 or more parameters, a supported entry exposes a typed delegate from
its own assembly. Pass a lambda or use `var` for a returned delegate. To pass
it to another library, use its `Invoke` method group: the two libraries can
define distinct delegate types even when their parameters match.
DotKt runs real Kotlin, but it is a **.NET program**, not a JVM program wearing a mask. Where
Kotlin's surface carries JVM-specific baggage, DotKt follows the .NET host instead — openly and
by design. This page is the friendly tour; the canonical, exhaustive reference is
[`docs/dotkt-semantics.md`](../dotkt-semantics.md).

## Printing follows .NET conventions

```kotlin
println(true)   // True   (not "true")
println(4.0)    // 4      (not "4.0")
```

Same program logic, host-native formatting.

## `String.format` uses the .NET composite format

```kotlin
String.format("{0} items, id {1:D5}", n, id)   // .NET "{0}" style
"{0,-8}|".format(name)                          // padding/alignment too
```

Not Java `printf` (`"%d"`). It binds straight to `System.String.Format`.

## Live text values

Ordinary Kotlin `CharSequence` and `Appendable` parameters appear as `object` in CLR signatures.
A string, a builder or a Kotlin implementation keeps its identity. Mutating a builder is
observable through the same `CharSequence`, including after a call across assemblies.
Implementing either interface in another file does not change these signatures.
Use `toString()` explicitly to take a snapshot. Native CLR parameters keep their declared types.

## Calling suspend functions from .NET

```kotlin
suspend fun fetch(): Int          // CLR signature: Task<int> fetch()
suspend fun refresh(): Unit       // CLR signature: Task refresh()
```

- C# awaits the exported task. Kotlin suspend callers compose through a compiler-generated
  continuation entry, which is CLR-public for calls across assemblies. `.await()` consumes
  .NET awaitables from Kotlin.
- The exported task method starts execution immediately, like C# `async`. A `sequence { ... }`
  builder remains lazy and is driven by iteration.
- The exported task method has no `Continuation` parameter; the continuation entry carries it.
- Suspend lowering, continuations, coroutine context, and `Sequence`/`yield` builders are
  implemented. Add the separate `dotktx.coroutines` library for structured concurrency APIs
  such as `Job`, `CoroutineScope`, `launch`, and `async`; they are not bundled in the stdlib.

For a [supported concrete callback](#passing-a-callback-from-c), a suspend
function value is a delegate, not an already started task. For example,
`suspend () -> Int` maps to `Func<Task<int>>` and `suspend (Int) -> Unit`
maps to `Func<int, Task>`. Passing the delegate does not run the operation.
Each invocation calls it once. The returned task represents completion or
failure; a callback may be nullable, but must not return a null task.
Kotlin clients keep their original suspend function values. This projection
applies to direct slots. A function value returned *inside* the task of a
named suspend function retains its existing representation.

## Generics are real (reified) — and that mostly helps

The CLR keeps physical type arguments at runtime, but those arguments do not always identify the
original Kotlin type: nullable value arguments may use `object`, and collection storage does not encode
every Kotlin classifier. Operations such as reified `is T` and checked casts receive a compiler-hidden
type witness when needed. It carries Kotlin nullability, classifier identity, and an optional classifier
predicate; it follows captured lambdas, SAMs, suspend lambdas, delegates, and object expressions.
`T::class` uses the physical CLR type. Kotlin's source rules for `reified` still apply, including the
restriction on passing a non-reified type parameter into a reified function. `inline` is
otherwise a no-op unless you pass a lambda literal (then it's really inlined, including non-local
`return`, even cross-module).

When a reified function has a [scalar C# entry](#calling-generic-methods-from-c),
pass just its type arguments and values. For example, call
`ApiKt.matches<int?>(null)` for `inline fun <reified T> matches(value: Any?): Boolean`.
`int?` admits null; `string` and `string?` both mean a non-null Kotlin String
because CLR type arguments do not retain nullable reference annotations.
A foreign generic type keeps its CLR arguments, not Kotlin use-site variance.
For a constructed DotKt type the CLR token does not identify which arguments
are Kotlin arguments, so the reflected type omits them. For Kotlin-specific
type projections, call from Kotlin.

- `T : Any` projects as C# `notnull`. This is a nullable-analysis constraint,
  not a runtime guard or a restriction to reference types.
- For `E : Enum<E>`, the C# entry accepts CLR enums (`where E : struct, Enum`).
  Use the Kotlin entry for class-based rich enums.
- A bound such as `T : Number` has no equivalent CLR base class. Where Kotlin
  provides an exact runtime type test, the reified entry checks the type
  argument before executing the body. For example, `numeric<int>(42)` works;
  `numeric<string>("text")` compiles in C# but throws `ArgumentException`.

## Collections use BCL storage and Kotlin type metadata

Factories use BCL collections. Ordinary value slots for covariant aliases such as `List<Int>` and
`Map<K,V>` are emitted as `object`, with the original Kotlin types retained in metadata. This lets
Kotlin covariance preserve the same collection reference even when CLR value-type instantiations are
invariant. Exact native declarations and invariant mutable collection slots, such as
`MutableList<T>` and `MutableMap<K,V>`, retain their CLR interfaces.

- C# consumers of an opaque Kotlin collection slot see `object`; a Kotlin consumer recovers the
  source type. Widening a Kotlin collection does not copy it or create a wrapper.
- `Map.get` keeps Kotlin's null-on-missing semantics. Kotlin-authored map implementations retain
  their original methods and views.
- BCL-backed read-only `Map.keys` / `values` / `entries` are live views over the selected dictionary.
  Key membership uses the dictionary's comparer; Kotlin Set equality compares the elements themselves.
  An entry reads the current value for its key. `MutableMap.keys` is live and supports remove/clear;
  `MutableMap.values` is a live Kotlin collection; removals, including iterator removals, update
  the backing map. These views do not replace the native dictionary's directly imported properties.

## Ordinary CLR classes for data exchange

```kotlin
import kotlin.clr.ClrClass

@ClrClass
class Box<T>(val value: T)
```

`@ClrClass` emits a sealed CLR class with a public constructor, private
storage, and CLR properties. `T` is a single unconstrained CLR type
parameter, so C# and .NET serializers can use `Box<string>` directly.
Use `@property:` for attributes intended for the CLR property. A Kotlin
consumer in a different assembly sees the same projection as an equivalent
C# class.

The annotation is for public top-level classes made only of primary
constructor `val`/`var` properties with default accessors. It does not
support a data class, custom members, generic bounds or variance. Property
types can be non-null scalar primitives, ordinary CLR reference types
(including `System.Collections.Generic.IList<T>`), or a bare `T`. Arrays,
other CLR value types (including `Int?`), Kotlin collections, and explicit
`T?` are not supported. Within the defining assembly, a type check such as
`value is Box<*>` recognizes any construction of `Box`; reading or writing
its properties requires a concrete construction. Other Kotlin types in the
same assembly keep their existing Kotlin ABI.

## Calling generic methods from C#

For a declaration such as `fun <T> echo(value: T): T = value`, use
`ApiKt.echo(42)` or `ApiKt.echo<string>("text")`. The public C# signature
uses one CLR type argument per Kotlin type parameter. Kotlin consumers use
a separate compiler entry that can carry different storage types.

For an interface declaring this `echo` without a body, implement
`public T echo<T>(T value)` in C#. The same typed slot serves calls from
both languages. A virtual method with bounds that require independent
Kotlin proofs may instead expose a customization method with a callback.

For an invariant input `Array<T>` or `Array<Array<T>>` with a plain method
type parameter, use `T[]` or `T[][]` respectively. This includes virtual
methods and interface implementations. For example, an interface can
declare both `int count<T>(T[] values)` and `int count<T>(T[][] rows)`.
Use a jagged array such as `int[][]`, not a rectangular `int[,]`.
The method receives the original rows. At a CLR override the type
argument describes the physical array component. For example, passing
an `Array<UIntArray>` to the first method supplies `T = uint[]`, not
the Kotlin wrapper type. A qualified element such as
`T & Any` need not have the CLR representation of `T`, so its virtual
input can instead be `System.Array`. Results can also use `System.Array`
when Kotlin storage does not guarantee the required CLR component.

The projection depends on the declared bounds and storage. It is not a
general translation of every nested generic type. For a Kotlin
`T : Comparable<T>` bound the projected method
requires `System.IComparable<T>`. A CLR enum satisfies only the non-generic
interface and therefore cannot be supplied through that entry. Kotlin
callers retain the Kotlin constraint.

C# performs normal overload resolution, including type inference. For
example, with both `pick(object)` and `pick<T>(T)`, `pick(42)` selects the
generic overload. Write `pick((object)42)` to select the non-generic one.

## Passing a callback from C#

For `fun visit(block: (String?) -> Unit)`, call
`ApiKt.visit(text => Console.WriteLine(text ?? "empty"))`.
The C# parameter is `Action<string?>`; a nullable callback is
`Action<string?>?`. A callback such as `(Int) -> Int` uses `Func<int, int>`.

This entry requires representable scalar callback slots and no signature
collision. It covers non-generic static and final methods on non-generic
owners. A final instance method on a generic class can expose a typed
delegate when the callback itself does not use the class type parameters.
For example, `Box<T>.update(value: T, notify: (Int) -> Unit): T` can take
an `Action<int>` and still accept and return `T`. A `suspend () -> Int`
callback becomes a `Func<Task<int>>`.
An array passed or returned alongside the callback keeps its
existing CLR signature. Arrays and nested functions within the callback
are not projected. Types
without a single CLR representation, such as Kotlin `CharSequence`,
can still require `object`. Conversion can wrap a delegate; do not rely on
reference equality after passing it across the boundary.

## `value class` is a real class

No inline-class erasure, no mangled names: `value class Money(val amount: Int)` emits
an ordinary class with structural equality. Simpler interop; the identityless-ness is not
CLR-enforced. The JVM-specific `@JvmInline` annotation is not required.

## Enums have two shapes

A **basic** enum (constants only) becomes a **real CLR enum** — usable in C# `switch`. A **rich**
enum (constructor params, methods, per-entry bodies) becomes a class with one singleton per entry
(`name`/`ordinal`/`values()` still work from Kotlin).

## Default arguments: constants travel, expressions mostly do too

A primitive/String/null constant default is native .NET metadata — **C# callers get it for
free**. Non-constant defaults (and String defaults on interface-typed params) are carried as
Kotlin metadata: Kotlin callers can omit the argument; C# callers must pass it explicitly.

## Public CLR classes can hide implementation interfaces

C# permits a public class to implement an `internal` interface and to satisfy a public interface member through a
private explicit implementation. Kotlin consumers see only the accessible public supertypes, but inherited members
remain concrete: subclassing such a .NET class does not create an “unimplemented abstract member” obligation. For an
explicitly implemented event, subscribing through the projected class member reaches the original C# add/remove
accessors and backing delegate; DotKt does not create a second event store.

## Context parameters are ordinary leading parameters on the CLR

`context(s: Scale) fun scaled(a: Int)` emits `scaled(Scale, int)` — a context parameter is a plain
positional parameter, placed **after** an extension receiver's `__self` and **before** the regular
parameters. That is the whole physical story: a C# caller passes it like any other argument, and a
Kotlin consumer of the emitted dll keeps writing `with(scale) { scaled(5) }` because the slot carries a
context-parameter role that dll2klib restores as a real context parameter in the reference KLIB.

Context parameters need no compiler flag at language version 2.4 — they are on by default, and passing
`-Xcontext-parameters` produces `warning: the argument '-Xcontext-parameters' is redundant for the
current language version 2.4.` Functions, properties, members, extensions,
`suspend`, `inline`, defaults that read a context parameter, and context function types
(`context(A) (B) -> C`) all work.

## Quote Kotlin expressions for CLR APIs

```kotlin
import kotlin.clr.expr

val adults = expr { person: Person -> person.Age >= 18 }
```

This creates an ordinary CLR `Expression<Func<Person, bool>>`. It does not
run the lambda or call a getter during construction. Pass the result to APIs
that take expression trees, such as LINQ. Ordinary Kotlin lambdas are not
implicitly converted to expression trees.

The lambda must be a literal with one parameter and one expression.
Supported forms include constants, local captures, public CLR calls and
non-indexed property reads, same-type numeric addition, subtraction,
multiplication and comparisons, and Boolean `&&` and `||`. Captured `var`
locals remain live: changes are visible when the returned tree runs. Slots
need concrete CLR reference or primitive types. Structs such as
`DateTime` and `decimal`, enums, nullable value types, star projections,
boxing conversions, custom operators, casts other than ordinary implicit
reference upcasts, default arguments, and arbitrary control flow are not
supported. LINQ providers still decide which valid tree nodes they
can translate.

## Kotlin friend access across assemblies

To use the `internal` Kotlin declarations of a directly referenced Kotlin project, opt in
on the **consumer project**:

```xml
<ItemGroup>
  <ProjectReference Include="../Library/Library.ktproj" KotlinFriend="true" />
</ItemGroup>
```

The SDK selects the corresponding projected KLIB automatically. The opt-in
does not extend to transitive references and is not supported on
`PackageReference`. When invoking `kotc` directly, use `-Xfriend-paths`.

The consumer opt-in alone is enough for ordinary cases, such as a reference
like `::PublicRestricted` to an internal constructor of a public, non-generic
class. It does not change CLR visibility or grant CLR access. To call an
internal base constructor (`class Derived : Base()`), take an unbound internal
method reference (`MethodOwner::internalMethod`), or fix a generic access that
reports `DOTKTFRIEND001`, keep `KotlinFriend` and also grant access to the
**consumer assembly name** in the **library project**. For `FriendClient.dll`:

```xml
<ItemGroup>
  <InternalsVisibleTo Include="FriendClient" />
</ItemGroup>
```

The CLR grant gives that assembly ordinary access to the library's internal
members, so only name an assembly you trust. It does not opt the consumer into
Kotlin friend access.

## Not supported (current, honest list)

- **Kotlinx libraries without a CLR port** require separate porting and validation. The
  `dotktx.coroutines` and `dotktx.atomicfu` ports are available as separate libraries; see
  [external kotlinx libraries](supported-features.md#external-kotlinx-libraries).
