import NUnit.Framework.TestAttribute
import roundtrip.versions.Mode
import roundtrip.versions.Versioned
import roundtrip.versions.previous

class VersionOverloadTests {
    @TestAttribute
    fun oldBinaryEntriesForwardWithoutChangingSourceDefaults() {
        // No expected types: additional source candidates would make both references ambiguous.
        val create = ::Versioned
        val total = Versioned::total
        check(total(create(2, 3), 4, 5, 6, 7) == 24)
        check(previous("first") == "first")
        val current = Versioned(2)
        check(current.total(4) == 30)
        val type = Versioned::class as System.Type
        val oldStatic = type.GetMethods().single { it.Name == "sum" && it.GetParameters().size == 1 }
        check(Versioned.add(3) == 3 && oldStatic.Invoke(null, arrayOf<Any?>(3)) == 4)
        val oldEnum = (Mode::class as System.Type).GetMethods().single { it.Name == "plus" && it.GetParameters().size == 1 }
        check(oldEnum.Invoke(Mode.Only, arrayOf<Any?>(3)) == 4)
        val facade = type.Assembly.GetType("roundtrip.versions.VersionOverloadsKt")!!
        val oldGeneric = facade.GetMethods().single { it.Name == "previous" && it.GetParameters().size == 1 }
        val fullGeneric = facade.GetMethods().single { it.Name == "previous" && it.GetParameters().size == 2 }
        check(oldGeneric.GetGenericArguments().size == fullGeneric.GetGenericArguments().size)
        val stringType = String::class as System.Type
        check(oldGeneric.MakeGenericMethod(*Array(oldGeneric.GetGenericArguments().size) { stringType })
            .Invoke(null, arrayOf<Any?>("old")) == "old")
        val old = type.GetConstructors().single { it.GetParameters().size == 1 }
            .Invoke(arrayOf<Any?>(2)) as Versioned
        val methods = type.GetMethods().filter { it.Name == "total" }
        check(methods.map { it.GetParameters().size }.sorted() == listOf(1, 3, 4))
        check(methods.single { it.GetParameters().size == 1 }.Invoke(old, arrayOf<Any?>(4)) == 30)
        check(methods.single { it.GetParameters().size == 3 }.Invoke(old, arrayOf<Any?>(4, 5, 6)) == 24)
    }
}
