// C#-producer roundtrip consumer battery — consumes the producer's public .NET API FAÇADE-FREE (dll2klib
// re-imported the plain C# dll's types from `import <Ns>.<Type>`) and asserts each migrated CLR-interop case's
// golden values 1:1. NONE of the producer's source is in this compilation — every symbol resolves from the built
// InteropProducer.dll (the DLL-not-source invariant; the producer is C# in a SIBLING dir, so `**/*.kt` can't
// capture it). Each C# runtime.cs was given its OWN namespace so the colliding simple names (Item/Bag) coexist.
//
// First migrated batch (6 `cases/il-*` runtime.cs-inject cases -> 6 @TestAttribute methods; golden values from
// the former per-case compiler runner preserved 1:1 as `// <expected>` trailing comments, per design D1 value asserts):
//   clrasm   <- il-clrasm    List<Item> assignable to every generic interface (IEnumerable/ICollection/IList)
//   clriface <- il-clriface  a property typed as a generic INTERFACE (IList<Item>); .Add via inherited ICollection<T>
//   clrimpl  <- il-clrimpl   a C# class implementing a C# interface is assignable to the interface-typed param
//   geninj   <- il-geninj    a constructed-generic member (List<Item>) resolves to projected open List<T> over Item
//   genim    <- il-genim     a generic method declared ON an interface; the impl class assignable to the interface
//   inherit  <- il-inherit   subclass a C# base + override its PROTECTED VIRTUAL; subtype assignability
import NUnit.Framework.TestAttribute
import NUnit.Framework.Legacy.ClassicAssert.AreEqual as assertEquals

// il-clrasm: colliding `Item`/`Bag` disambiguated per-namespace via aliased imports (the scan resolves the FQN).
import ClrAsm.Bag as ClrAsmBag
import ClrAsm.Item as ClrAsmItem
import ClrAsm.Sink as ClrAsmSink
// il-clriface
import ClrIface.Doc as ClrIfaceDoc
import ClrIface.Item as ClrIfaceItem
// il-clrimpl
import ClrImpl.IShape
import ClrImpl.Circle
import ClrImpl.Square
import ClrImpl.Drawer
// il-geninj
import GenInj.Bag as GenInjBag
import GenInj.Item as GenInjItem
// il-genim
import GenIm.Conv
import GenIm.IConv
import GenIm.ArityOverload
import GenIm.IArityOverload
import Cbk.GenericCallbacks
import Cbk.IMarker
import Cbk.Marker
import Cbk.Constrained
import Cbk.IBox
import Cbk.StringBox
// CLR default interface implementations: only the genuinely abstract member is an implementation obligation.
import DefaultIface.IDefaultArithmetic
import DefaultIface.DefaultValueCaller
import DefaultIface.StringDefault
// #205: generic interface deriving a member-bearing non-generic base interface
import IfaceBaseGen.Source as IfaceBaseSource
import IfaceBaseGen.IPingable as IfaceBasePingable
// il-inherit
import Inherit.Base
import Inherit.Widget
import Mlcmethod.Derived
import Inherit.Button
import Inherit.Host
// ktproj-extlib (forward C#-library interop): Ext.Widget from an oblivious C# assembly. Its simple name DELIBERATELY
// collides with Inherit.Widget (same producer, different namespace) — the #199-② regression. Aliased here because
// Inherit.Widget is also used unqualified below; dll2klib's namespace-qualified references keep the two distinct so
// a subclass of Inherit.Widget must not bind to the same-named Ext.Widget.
import Ext.Widget as ExtWidget

// il-inherit top-level helper: subclass a projected .NET class and override its PROTECTED VIRTUAL (the WinUI
// App.OnLaunched pattern). Unique name so it can't collide with another battery's top-level decl.
class InheritMyApp : Base() {
    override fun Tag(): String = "derived"
}

// il-genim top-level helper: call the generic interface method through the IConv interface TYPE.
fun genimViaIface(c: IConv): String = c.Convert<String>("hello")

// The implementation side is the important half of the generic-interface case: ilemit must wire the generic
// MethodImpl from the exact reference on its descriptor, not enumerate the external interface and select by name.
private class KotlinConv : LocalConv {
    override fun <U> Convert(o: Any?): U = o as U
}

private fun <T : IArityOverload> genericArity(value: T): String =
    value.Pick<String>(7)

private class KotlinCallbackEngine : LocalCallbackEngine
private class KotlinGenericCallbackEngine<T> : LocalGenericCallbackEngine<T>
private class KotlinConstrainedCallback<T> : LocalConstrainedCallback<T>

private fun inheritedDelegateCall(engine: LocalCallbackEngine): String =
    engine.Apply(21) { value -> "v" + (value * 2) }

private fun inheritedDelegateReference(engine: LocalCallbackEngine): String {
    val describe = engine::Describe
    return describe(22)
}

private fun genericInheritedDelegateReference(engine: LocalGenericCallbackEngine<Int>): String {
    val describe = engine::Describe
    return describe(23)
}

private fun <T : LocalConstrainedCallback<Int>> localConstrainedDelegateCall(engine: T): String =
    engine.Apply(24) { value -> "v" + value }

private fun <T> openGenericCustomDelegate(value: T): String =
    GenericCallbacks.Use<T>({ _: T -> "generic" }, value)

private fun <T> openGenericUnitResultDelegate(value: T): Any? =
    GenericCallbacks.UseResult<T>({ _: T -> Unit }, value)

private fun <T : IMarker> constrainedOpenGenericUnitResultDelegate(value: Constrained<T>): Any? =
    GenericCallbacks.UseConstrained<T>({ _: Constrained<T> -> Unit }, value)

private fun <T : IBox<U>, U> dependentConstraintUnitResultDelegate(value: T): Any? =
    GenericCallbacks.UseDependent<T, U>({ _: T -> Unit }, value)

private class ReplaceStringDefault : StringDefault() { override fun Read(): Int = 3 }

class DefaultArithmetic : IDefaultArithmetic {
    override fun Required(value: Int): Int = value * 2
}

class DefaultArithmeticWithAccessorFunction : IDefaultArithmetic {
    override fun Required(value: Int): Int = value * 3
    fun get_Offset(): Int = 99
}

// #205 helper: reach the inherited non-generic-base member through the base interface TYPE.
fun ifaceBaseViaBase(p: IfaceBasePingable): String = p.Ping()

class MetadataLoadContextInteropTests {
    @TestAttribute
    fun metadataLoadContextGenericOverrideFallback() {
        assertEquals(42, Derived().Ping())
        assertEquals("7", Derived().Describe(7))
    }

}

class CSharpInterfaceAndGenericTests {
    @TestAttribute
    fun clrasm() {
        val b = ClrAsmBag(); b.Items.Add(ClrAsmItem("a")); b.Items.Add(ClrAsmItem("b"))
        val s = ClrAsmSink()
        assertEquals(2, s.CountE(b.Items))   // 2 — as IEnumerable<Item>
        assertEquals(2, s.CountC(b.Items))   // 2 — as ICollection<Item>
        assertEquals(2, s.CountL(b.Items))   // 2 — as IList<Item>
    }

    @TestAttribute
    fun clriface() {
        val d = ClrIfaceDoc()
        d.Items.Add(ClrIfaceItem("a"))        // Add inherited from ICollection<Item> via IList<Item> supertype chain
        d.Items.Add(ClrIfaceItem("b"))
        assertEquals(2, d.Items.Count)        // 2 — Count (property) from ICollection<Item>
        assertEquals("a", d.Items.get(0).Name) // a — indexer get(Int): Item from IList<Item>
    }

    @TestAttribute
    fun clrimpl() {
        val d = Drawer()
        assertEquals("draw:circle", d.Draw(Circle()))  // draw:circle
        assertEquals("draw:square", d.Draw(Square()))  // draw:square
        val s: IShape = Circle()                       // upcast to the interface type
        assertEquals("circle", s.Describe())           // circle
    }

    @TestAttribute
    fun geninj() {
        val bag = GenInjBag()
        bag.Items.Add(GenInjItem("a"))
        bag.Items.Add(GenInjItem("b"))
        assertEquals(2, bag.Items.Count)           // 2 — ICollection-style Count through List<Item>
        assertEquals("a", bag.Items.get(0).Name)   // a — indexer get(Int): Item, then Item.Name
    }

    @TestAttribute
    fun genim() {
        val c = Conv()
        assertEquals("hello", genimViaIface(c))         // hello — through interface type
        assertEquals("world", c.Convert<String>("world")) // world — Conv assignable to IConv usage
    }

    @TestAttribute
    fun genericExternalInterfaceSlotIsNamed() {
        val c: IConv = KotlinConv()
        assertEquals("named", c.Convert<String>("named"))
    }

    @TestAttribute
    fun genericCallUsesMethodGenericArity() {
        assertEquals("String:7", genericArity(ArityOverload()))
    }

    @TestAttribute
    fun crossFileLocalInterfaceCarriesExternalSlotAndDelegateTarget() {
        assertEquals("default:v42", inheritedDelegateCall(KotlinCallbackEngine()))
        assertEquals("default-ref:22", inheritedDelegateReference(KotlinCallbackEngine()))
        assertEquals("generic-ref:23", genericInheritedDelegateReference(KotlinGenericCallbackEngine<Int>()))
        assertEquals("local:v24", localConstrainedDelegateCall(KotlinConstrainedCallback<Int>()))
        assertEquals("generic", openGenericCustomDelegate(7))
        assertEquals(Unit, openGenericUnitResultDelegate(8))
        assertEquals(Unit, constrainedOpenGenericUnitResultDelegate(Constrained<Marker>(Marker())))
        assertEquals(Unit, dependentConstraintUnitResultDelegate<StringBox, String>(StringBox()))
    }

    @TestAttribute
    fun defaultInterfaceImplementations() {
        val x: IDefaultArithmetic = DefaultArithmetic()
        assertEquals(10, x.Offset)                       // default interface property getter
        assertEquals(15, x.Add(5))                       // default interface method calling that getter
        assertEquals("echo", x.Echo<String>("echo"))     // generic default interface method
        assertEquals(14, x.Required(7))                  // genuinely abstract slot implemented by Kotlin

        // The ordinary function's CLR spelling is also the external property's accessor spelling. Frontend-selected
        // DIM identity must win for property dispatch; bir2cir supplies an exact MethodImpl instead of guessing from
        // the inherited interface body.
        val collision = DefaultArithmeticWithAccessorFunction()
        val collisionAsInterface: IDefaultArithmetic = collision
        assertEquals(10, collisionAsInterface.Offset)
        assertEquals(99, collision.get_Offset())
        assertEquals(21, collisionAsInterface.Required(7))
        val replacement = ReplaceStringDefault()
        assertEquals(3, replacement.Read())
        assertEquals(3, DefaultValueCaller.Read(replacement))
    }

    // #205: a generic interface (IReader<Doc>) deriving a member-bearing non-generic base interface (IPingable).
    // Ping is inherited from the NON-generic base; IReader<Doc> is assignable to IPingable — both require dll2klib
    // to emit the non-generic super edge on the projected generic interface (InterfaceSuperTypes).
    @TestAttribute
    fun ifacebasegen() {
        val r = IfaceBaseSource().Reader
        assertEquals("hi", r.Read().Text)             // hi   — own generic member IReader<Doc>.Read
        assertEquals("pong", r.Ping())                // pong — inherited from the non-generic base IPingable
        val p: IfaceBasePingable = r                  // IReader<Doc> assignable to the non-generic base interface
        assertEquals("pong", ifaceBaseViaBase(p))     // pong — through the base interface type
    }

}

class CSharpInheritanceTests {
    @TestAttribute
    fun inherit() {
        assertEquals("run:derived", InheritMyApp().Run())  // run:derived — Base.Run() dispatches to the override
        val host = Host()
        assertEquals("show:button", host.Show(Button()))   // show:button — Button assignable to the Widget param
        val w: Widget = Button()                           // upcast holds at the type level
        assertEquals("button", w.Name())                   // button — virtual dispatch through the projected hierarchy
    }

    // ktproj-extlib: forward interop with a plain C# type from an oblivious (NON-NRT) referenced assembly, consumed
    // façade-free — a .NET method, a reference-type property surfaced as the PLATFORM type String! (usable without
    // null ceremony), a nullable VALUE-type property (bool? == Nullable<bool>, dll2klib maps Nullable<X> -> X?), and
    // a real .NET `event` subscribed with a Kotlin lambda via a closeable ClrEvent<T> subscription. Golden (was printed
    // stdout: "Add(2,3) = 5 / name: gadget (len 6) / enabled: True / changed: 5 / changed: 9").
}

class CSharpLibrarySurfaceTests {
    @TestAttribute
    fun extlib() {
        val w = ExtWidget("gadget")
        assertEquals(5, w.Add(2, 3))                       // 5   a plain .NET instance method
        val name: String = w.Name                          // reference type from an oblivious assembly -> String!
        assertEquals("gadget", name)                       // gadget
        assertEquals(6, name.length)                       // 6
        w.Enabled = true                                   // assign a plain Boolean to a .NET `bool?` (Nullable<bool>)
        assertEquals(true, w.Enabled)                      // True
        val received = mutableListOf<Int>()
        val subscription = w.Changed.subscribe { n -> received.add(n) }
        w.Fire(5)
        w.Fire(9)
        assertEquals(2, received.size)                     // both handler invocations fired
        assertEquals(5, received[0])                       // changed: 5
        assertEquals(9, received[1])                       // changed: 9
        subscription.close()
    }
}
