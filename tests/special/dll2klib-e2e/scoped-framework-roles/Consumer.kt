import ScopedRoles.Factory
import ScopedRoles.OrdinaryClass
import System.Object as NominalObject

class NominalOrder : Comparable<NominalObject> {
    override fun compareTo(other: NominalObject): Int = other.Read()
}

class CoreOrder : Comparable<Any?> {
    override fun compareTo(other: Any?): Int = if (other == null) 1 else 2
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
    println("scoped framework roles: OK")
}
