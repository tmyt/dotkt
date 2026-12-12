import NUnit.Framework.TestAttribute
import starmemberrefs.*

class StarMemberReferenceTests {
    @TestAttribute
    fun starProjectedUnboundReferencesKeepTheSelectedOverload() {
        val read: (StarRefBox<*>) -> Any? = StarRefBox<*>::read
        val readAt: (StarRefBox<*>, Int) -> Any? = StarRefBox<*>::read
        val describe: (StarRefBox<*>) -> String = StarRefBox<*>::describe
        check(read(StarRefBox("value")) == "value")
        check(readAt(StarRefBox("value"), 3) == "read(3)")
        check(describe(StarRefBox(1)) == "box")
        val sourceRead: (StarRefSource<*>) -> Any? = StarRefSource<*>::read
        val sourceReadAt: (StarRefSource<*>, Int) -> Int = StarRefSource<*>::read
        check(sourceRead(StarRefIntSource()) == 7)
        check(sourceReadAt(StarRefIntSource(), 5) == 10)
        val pairRead: (StarRefPair<*, *>) -> Any? = StarRefPair<*, *>::read
        check(pairRead(StarRefPair<String, Int>("first")) == "first")
    }
}
