import ScopedRoles.Factory
import ScopedRoles.OrdinaryClass
import System.IComparable1
import System.Object as NominalObject

class NominalOrder : Comparable<NominalObject> {
    override fun compareTo(other: NominalObject): Int = other.Read()
}

class CoreOrder : Comparable<Any?> {
    override fun compareTo(other: Any?): Int = if (other == null) 1 else 2
}

class OtherOrder(val order: Int)

class KotlinFirstOrder : Comparable<String>, IComparable1<OtherOrder> {
    override fun compareTo(other: String): Int = other.length
    override fun CompareTo(other: OtherOrder?): Int = other?.order ?: 0
}

class NativeFirstOrder : IComparable1<OtherOrder>, Comparable<String> {
    override fun compareTo(other: String): Int = other.length
    override fun CompareTo(other: OtherOrder?): Int = other?.order ?: 0
}

class NativeObjectOrder : IComparable1<Any>, Comparable<String> {
    override fun compareTo(other: String): Int = other.length
    override fun CompareTo(other: Any?): Int = 11
}

fun main() {
    check(Factory.MakeCoreObject() is String)
    Factory.CompleteCoreVoid()
    check(Factory.MakeObject().Read() == 87)
    check(Factory.MakeVoid().Read() == 63)
    check(OrdinaryClass().Read() == 29)
    check(Factory.NativeLength(intArrayOf(1)) == 1)
    check(Factory.NominalRead(Factory.MakeArray()) == 37)
    val value = Factory.MakeObject()
    val nominal: Comparable<NominalObject> = NominalOrder()
    check(nominal.compareTo(value) == 87)
    check(Factory.CompareErased(nominal, value) == 87)
    val core: Comparable<Any?> = CoreOrder()
    check(core.compareTo(null) == 1)
    check(Factory.CompareErased(core, null) == 1)
    val kotlinFirst = KotlinFirstOrder()
    val nativeFirst = NativeFirstOrder()
    check(kotlinFirst.CompareTo(OtherOrder(7)) == 7 && nativeFirst.CompareTo(OtherOrder(9)) == 9)
    check(Factory.CompareErased(kotlinFirst, "abc") == 3 && Factory.CompareErased(nativeFirst, "abc") == 3)
    val nativeObject = NativeObjectOrder()
    check(nativeObject.CompareTo("abc") == 11 && Factory.CompareErased(nativeObject, "abc") == 3)
    println("scoped framework roles: OK")
}
