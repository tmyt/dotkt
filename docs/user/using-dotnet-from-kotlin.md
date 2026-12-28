# Using .NET from Kotlin

DotKt projects referenced assemblies into Kotlin declarations. You call real .NET types directly,
without generating or maintaining a wrapper library.

## 1. `import` a .NET type — that's the whole mechanism

Import the projected name of an accessible type from a referenced .NET assembly (the BCL, a
NuGet package, or a C# `<ProjectReference>`). No façade generation step or binding file:

```kotlin
import System.Text.StringBuilder

fun main() {
    val sb = StringBuilder()
    sb.Append("hello").Append(", ").Append("dotnet")
    println(sb.ToString())   // hello, dotnet
    println(sb.Length)       // 13
}
```

- Members generally keep their **.NET names** (`Append`, `Length`, `ToString`); Kotlin
  resolves the projected overloads.
- Constructors, instance methods, properties, indexers, and chaining use normal Kotlin syntax.
- **Import aliases** work: `import System.Text.StringBuilder as SB`.

Projection is based on the resolved reference assemblies, not on the source's imports.
Types appearing in projected signatures can therefore resolve without import-seeded discovery:

```kotlin
import TX.Panel
import TX.Widget

fun main() {
    val panel = Panel()
    val w = Widget("w1")
    panel.Children.Add(w)                // IList<Widget> — real constructed generic
    println(panel.Children[0].Name)
    println(w.Make().Core().Size)        // Gadget and Sprocket were never imported
}
```

## 2. Static members

A .NET class's statics remain static members of that class in the reference KLIB. Call them directly as
`Type.member`; CLR statics do not synthesize a Kotlin companion type or singleton value:

```kotlin
import Kfc.App

fun main() {
    App.start { p -> println("p=$p") }   // static method (lambda → .NET delegate)
    println(App.Count)                   // static property
    println(App.Answer)                  // static field
}
```

The DotKt compiler enables the required Kotlin analysis feature automatically. Editors must analyze the project with
DotKt's CLR target configuration; a generic Kotlin LSP does not know the `.ktproj` reference KLIBs or CLR language
settings and can therefore report false diagnostics for this interop surface.

## 3. Lambdas, delegates, and events

A Kotlin lambda converts to the required .NET delegate type — including BCL `Func<>`/`Action`
**and custom generic delegates**:

```kotlin
println(p.Apply({ x -> x + 5 }, 10))     // Func<int,int>
println(GenDel().Run({ v -> v * 3 }, 2)) // delegate T Mapper<T>(T)
```

.NET **events** are projected as read-only event properties. Subscribe through the property and
keep the returned closeable subscription:

```kotlin
import System.Collections.ObjectModel.ObservableCollection

fun main() {
    val c = ObservableCollection<Int>()
    val subscription = c.CollectionChanged.subscribe { _, _ -> println("changed") }
    c.Add(1)                     // changed
    subscription.close()         // removes the exact handler that was added
    subscription.close()         // safe to close more than once
    c.Add(2)                     // this subscription no longer fires

    c.CollectionChanged.subscribe { _, _ -> println("scoped") }.use {
        c.Add(3)                 // scoped; automatically unsubscribed at the end of use
    }
}
```

Stored handlers use the same form: `val subscription = c.CollectionChanged.subscribe(handler)`.
Close that subscription to unsubscribe; retaining the original lambda is unnecessary. Static and
interface events use the same subscription API. The underlying CLR add/remove accessors are bound
by the compiler; they are not Kotlin methods to call directly.

## 4. `out` / `ref` parameters — `byref(...)`

`kotlin.clr.byref` marks an argument as a .NET `out`/`ref` parameter (both unify to one form):

```kotlin
import P.Calc
import kotlin.clr.byref

var q = -1
val ok = c.TryDivide(10, 2, byref(q))   // out int → writes q = 5
c.Swap(byref(x), byref(y))              // ref int, ref int → swapped in place
```

A smart cast changes what you can read from a local, not what type its storage can hold.
For example, after `if (x is String)`, a local declared as `Any` is still not a writable
`ref string`. Pass that local as `ref object` if the API accepts it, or declare a separate
`String` variable and pass that variable by reference.
Widening is unsafe for the same reason: a `Number` local cannot be passed as
`byref<Any>(number)`, because the callee could write a string into it.

If a CLR `ref` parameter permits writing `null`, pass a nullable Kotlin variable.
A `[NotNull]` postcondition applies on normal return; it does not prevent a null
write during the call. For example:

```kotlin
var names: Array<String>? = arrayOf("first")
System.Array.Resize(byref(names), 4)
val resized = checkNotNull(names)
```

An ordinary call to a method returning `ref T` reads the value at the call site, including
when the method is generic. Use `var x by byref(m())` to keep a **live** reference instead.
For example, given a C# method `static ref T Element<T>(T[] a, int i) => ref a[i]`:

```kotlin
val a = arrayOf(41)
val snapshot = Values.Element<Int>(a, 0)
var live by byref(Values.Element<Int>(a, 0))
live = 99
check(a[0] == 99 && snapshot == 41)
```

For a reference type, the copy is the object reference, not a clone of the object.
The live form requires matching CLR storage, including the representation of nullable values.

You can also expose a real CLR `ref` parameter from a non-suspend Kotlin function. Read and write its live storage
through `ClrRef<T>.value`:

```kotlin
import kotlin.clr.ClrRef

fun increment(slot: ClrRef<Int>) {
    slot.value = slot.value + 1
}
```

C# sees the parameter as `ref int`. A managed reference cannot be kept in a heap field; capturing or storing a
`ClrRef<T>` parameter, using one in a `suspend` declaration, and declaring `ClrRef<T>` return types or properties are
unsupported forms with undefined behavior.

### Imported native-sized integers

Use `System.IntPtr` for a CLR `nint` and `System.UIntPtr` for a CLR `nuint`, including in Kotlin
implementations of CLR interfaces and overrides of virtual methods. These are distinct value
types, not aliases for Kotlin `Long` and `ULong`.

## 5. Native calls with `DllImportAttribute`

A top-level `external fun` annotated with the real CLR `DllImportAttribute` emits a bodyless P/Invoke method:

```kotlin
import System.Runtime.InteropServices.CallingConvention
import System.Runtime.InteropServices.DllImportAttribute

@DllImportAttribute(
    "native_math",
    EntryPoint = "add_i32",
    CallingConvention = CallingConvention.Cdecl,
    SetLastError = true,
)
external fun add(left: Int, right: Int): Int
```

"The real CLR `DllImportAttribute`" is the platform declaration selected by the C# well-known-type rule: the core
library's declaration, otherwise the single declaration among the project's references (reference packs place it in
`System.Runtime.InteropServices`). A same-named attribute declared anywhere else is an ordinary attribute, so an
`external fun` carrying only that lookalike is rejected for lacking a `DllImportAttribute` application.

The supported signature subset includes blittable primitives and enums, `IntPtr`/`UIntPtr`, and `ClrRef<T>`
of those types. A read-only, by-value `String` or `String?` parameter can use the .NET runtime's standard
null-terminated string marshalling. Use `CharSet.Unicode` for UTF-16 (for example, a Win32 `…W` entry point).
`CharSet.Ansi` uses the effective ANSI code page on Windows and UTF-8 on Unix; it is not a portable UTF-8
declaration. For a native API that explicitly takes UTF-8, annotate the parameter:

```kotlin
import System.Runtime.InteropServices.DllImportAttribute
import System.Runtime.InteropServices.MarshalAsAttribute
import System.Runtime.InteropServices.UnmanagedType

@DllImportAttribute("native_text", EntryPoint = "utf8_length", ExactSpelling = true)
external fun utf8Length(@MarshalAsAttribute(UnmanagedType.LPUTF8Str) text: String): Int
```

The supported explicit string formats are `LPStr`, `LPWStr`, `LPTStr`, and `LPUTF8Str`. A by-value `String`
is input-only: native code must not write through or retain its pointer. `[Out]` does not turn an immutable
managed string into a writable buffer.

String outputs use the standard CLR marshaller, not a DotKt allocator or custom marshaller. A `String?`
return or `ClrRef<String?>` parameter requires explicit encoding through `DllImportAttribute.CharSet`
(`Ansi`, `Unicode`, or `Auto`) or `MarshalAsAttribute` on that slot. The method CharSet is the available
Kotlin-source return encoding. Use nullable strings when the native API can produce null:

```kotlin
import System.Runtime.InteropServices.CharSet
import System.Runtime.InteropServices.OutAttribute
import kotlin.clr.ClrRef

@DllImportAttribute("native_text", CharSet = CharSet.Unicode)
external fun allocateText(): String?

@DllImportAttribute("native_text", CharSet = CharSet.Unicode)
external fun getText(@OutAttribute text: ClrRef<String?>)
// Call with: var text: String? = null; getText(byref(text))
```

`ClrRef<String?>` is the CLR `ref string` contract; `[Out]` makes it output-only, and `[In]`/`[Out]`
can explicitly request both directions. Replacement updates the caller's local, not other managed
aliases of the old immutable string. Returned/replaced allocations transfer ownership to the CLR:
they must use `CoTaskMemAlloc` on Windows or `malloc` on Unix, and the runtime releases them after
copying. When replacing an incoming ref string pointer, native code is responsible for releasing the
old marshalled allocation; an unchanged pointer must not be freed by the callee. Two output slots
must not return the same allocation for the runtime to free twice. Never declare a borrowed/static,
native-owned, or differently allocated pointer as a managed string output: keep `IntPtr`, copy using
the appropriate `Marshal.PtrToString…` adapter, and explicitly apply the API's release function only
when required. DotKt does not infer ownership from a name or native library.

A by-value `System.Text.StringBuilder` with `[Out]` (and optionally `[In]`) represents a writable,
call-scoped buffer. Its encoding must be explicit; supported overrides are `LPStr`, `LPWStr`,
`LPTStr`, and `LPUTF8Str`. Allocate sufficient
`Capacity` before calling and pass the native API's own size/count arguments correctly; there is no
special parameter-name convention. The marshaller includes a terminator beyond `Capacity`, while
native APIs may count it in their size argument. `Capacity` counts managed characters, not encoded
bytes: match the API's count units and choose a bound that fits the runtime's encoded buffer. Native
code must write a defined null-terminated result even on failure whenever the CLR copies the buffer
back; a failure status or returned count does not suppress copy-back. Native code must not exceed that allocation, replace
its pointer, free it, or retain it after the call. `ClrRef<StringBuilder>` and other writable buffer
shapes are outside this supported subset; `IntPtr` adapters remain available for other contracts.

These ownership rules follow [.NET memory management](https://learn.microsoft.com/en-us/dotnet/framework/interop/default-marshalling-behavior#memory-management-with-the-interop-marshaller)
and [string marshalling](https://learn.microsoft.com/en-us/dotnet/framework/interop/default-marshalling-for-strings).
Custom marshalling, booleans, and generic or instance imports remain unsupported. Native library
packaging and runtime lookup follow ordinary .NET platform rules and remain the application's responsibility.

## 6. Nullable value types, .NET enums, operators, extension methods

- `int?` / `double?` ⇔ Kotlin `Int?` / `Double?` in both directions (passing a plain `Int` or
  `null` into an `int?` parameter both work).
- A .NET **enum** imports as an object of enum-typed values: read, pass, `==`, and `when` over it
  (a `when` needs an `else` — .NET enums are open). An enum carrying the exact CLR `[Flags]` attribute also exposes
  typed `or`, `and`, `xor`, `inv`, and `in` operations without leaving its enum type.
- C# **operator overloads** (`op_Addition`, …) surface as Kotlin operators: `a + b`, `-a`, etc.
- Kotlin `==` and `!=` can select the corresponding imported Boolean CLR
  operator from either operand's static type, considered non-null. Each
  operator is selected independently by overload resolution: `a != b` need not
  mean `!(a == b)`. Equally applicable declarations are ambiguous. A native
  comparison is not a type test and cannot smart-cast the other operand.
  Nullable and platform operands are evaluated once, left to right. If either
  is null, two nulls compare equal and a single null compares unequal; no CLR
  operator runs. A null literal is always an ordinary Kotlin null check. With
  no applicable native operator, Kotlin equality is unchanged. Static types matter: two
  operands widened to `Any` or to an unconstrained `T` use ordinary equality.
  A non-null type parameter's upper bound can supply an operator, as can a base
  CLR class for a Kotlin subclass. A value branch in `when (a) { b -> … }`
  compares the subject with `b` using the same rule as `a == b`; the subject is
  evaluated once and later conditions are skipped after a match. Explicit
  `equals`, identity (`===`), hashing and collection lookup are unaffected.
- Import the declaring CLR namespace (for example, `import MyLibrary.*`) to use
  logical negation (`!x`), ones' complement (`x.inv()`), and the infix
  `and`, `or`, `xor`, `shl`, `shr` and `ushr` views of native operators.
  The same namespace import brings the comparison adapters below into scope.
  These are low-priority extensions: a Kotlin member keeps its usual precedence,
  and `left and right` works even if only the right-hand type declares the CLR operator.
- A real `compareTo` (including CLR `IComparable<T>`) takes precedence. Otherwise
  an imported Boolean `<` / `>` pair supplies `compareTo`: test `<` first, then
  `>` if needed. If only the `<=` / `>=` pair applies, both are tested once in
  that order. The adapter returns −1, 0 or 1; two equal Boolean results in the
  non-strict pair yield 0, as does an unordered strict result. Both direct
  `compareTo` and Kotlin relational syntax use this ordering. It does not add
  `Comparable<T>` conformance or preserve every individual native predicate.
  A C# `in T` operand is a Kotlin value in this adapter: both operands are
  evaluated once, left to right, and the predicates borrow those values.
  Among pairs of the same kind with the same Kotlin signature, prefer the
  one requiring no additional borrows. Incomparable passing modes do not
  supply a unique pair. Writable `ref`/`out` operands are not value views.
  An explicit call to the native operator method retains its CLR parameter signature.
- A non-conversion CLR operator is also callable by its exact method name. For example,
  `SqlInt32.op_Equality(a, b)` returns a `SqlBoolean`, including SQL null. Call static
  operators on the declaring type and mutating instance operators on the receiver.
  For a generic declaring type, Kotlin can infer its arguments from the operands:
  `ArraySegment.op_Equality(a, b)`. Interface operators requiring a static dispatch
  witness and signatures whose CLR array rank is lost in Kotlin are not imported
  as direct calls. Calling `op_True` or `op_False` does not make a receiver a Kotlin Boolean.
- C#-defined **extension methods** surface as Kotlin extension functions.
- C# 15 **extension indexers** surface as Kotlin `get` and `set` operators.
  Import the extension's CLR namespace (for example, `import MyLibrary.*`),
  then use `value[index]` or `value[index] = newValue` as permitted by its
  accessors. A CLR `ref` or `in` receiver projects as `ClrRef<T>`, not as an
  extension on the ordinary value type `T`. Reference and implementation
  assemblies expose the same syntax.

### CLR conversion operators

Call a conversion explicitly on the type that **declares** it and supply its
target type with `kotlin.clr.conversionTarget<T>()`:

```kotlin
import kotlin.clr.conversionTarget

val words = Source.op_Implicit(value, conversionTarget<System.Collections.Generic.List<String>>())
val numbers = Source.op_Implicit(value, conversionTarget<System.Collections.Generic.List<Int>>())
val target = Target.op_Explicit(value, conversionTarget<Target>())
val checked = Source.op_CheckedExplicit(value, conversionTarget<Int>())
```

The invariant selector distinguishes full constructed types, including targets
with the same simple name in different namespaces, nested types, and arrays.
For a generic declaring type, its arguments are inferred from the source and
selector. If a conversion is declared on the target rather than the source,
qualify that target declaration as in the third line. Ordinary and checked
operators are separate functions; Kotlin does not choose a checked operator
from surrounding arithmetic context. The source and selector expressions are
evaluated once, in the order written at the call site, before invoking the
selected conversion. The invariant selector includes nullability: a conversion
returning `Target?` takes `conversionTarget<Target?>()`.

If another native member already uses an operator name, or distinct physical
targets project to the same Kotlin signature (including generic signatures
that can coincide when the owner is closed), completion exposes distinct
explicit names instead of an ambiguous or shadowed overload. These have the
form `op_ExplicitTo_<physical-target>_From_<physical-source>` (and corresponding
implicit/checked names). For example, `Type_System_Ns_Int32` denotes
`System.Int32`; `_Nested_` separates nested types, `_Arity_1` denotes a generic
definition, and `_Of_..._And_..._End` encloses constructed arguments.
`Vector_Of_..._End` denotes an SZ array. Literal non-alphanumeric identifier
characters are escaped as `_Uhhhh_`, apart from the named separators. A final
`_DeclarationN` disambiguates otherwise occupied names deterministically.
These are explainable type spellings, not hashes or metadata row numbers.
Only colliding groups need these additional spellings; normal groups expose
only the selector-based operator name. The selector is still supplied.

An operator whose target cannot be a CLR generic argument (for example a
pointer or a stack-only `ReadOnlySpan<T>`) instead exposes only its type-spelled
explicit name and takes just the native source argument, without a selector.
The same applies to an open target parameter whose native declaration admits
stack-only types. No native conversion declaration is dropped for this reason.

These calls do **not** enable implicit assignment/argument conversions or
change Kotlin `as`/`is`. Existing ordinary conversion methods and primitive
`toInt()`-style operations are unchanged. As for other direct CLR operators,
static interface dispatch requiring a witness and unsupported array-rank
projections are not new callable forms.

### Kotlin arrays as `System.Array`

Starting with 0.9.20, Kotlin's primitive, unsigned and generic arrays can be passed directly to a
CLR API expecting `System.Array`. The base view does not copy the array or change its runtime element type.
Inherited CLR members such as `Length`, `Rank` and `Clone()` are available alongside Kotlin
array operations; a native member takes precedence over a same-named extension.

For an unsigned array such as `UIntArray`, the CLR API gets the backing array.
Kotlin still sees an unsigned collection when the value passes through `Any`
or a generic parameter. The two views share storage: a change to an element
through the CLR array is visible through the Kotlin view.

```kotlin
val numbers = intArrayOf(7, 8)
val native: System.Array = numbers
check(native.Length == 2)
System.Array.Clear(native, 0, 1)
check(numbers[0] == 0)
```

## 7. One CLR type, two views — imported type vs. stdlib alias

Some BCL types are *also* what a Kotlin stdlib type is bound to (`kotlin.text.StringBuilder` IS
`System.Text.StringBuilder`; Kotlin's `List`/`Map` ARE the BCL collection interfaces). If you
`import System.Text.StringBuilder`, you get the **raw .NET view** (`Append`, `Length`) as a
*separate* Kotlin type from the stdlib view (`append`, `length`):

- Use either view; both work and both are the same CLR type at runtime.
- **Mixing them in one expression is a type error** — the intended diagnostic, not a bug.
- Escape hatch: an explicit cast crosses views (`net as kotlin.text.StringBuilder`); the runtime
  cast is free because the CLR type is literally the same.

## 8. Consuming your Kotlin from C#

A DotKt assembly is plain public IL. A C# project can `<ProjectReference>` a `.ktproj`; Kotlin
classes, properties, `suspend` functions (as `Task` or `Task<T>`), and nullability annotations (`String?`
→ NRT) all surface naturally. Top-level functions live on the `<FileName>Kt` static class.

For the full mapping rules and deliberate deviations, see
[Kotlin on the CLR — what's different](kotlin-on-clr-differences.md) and the canonical
[`docs/dotkt-semantics.md`](../dotkt-semantics.md).
