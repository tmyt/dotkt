package roundtrip.sourceowner

import NUnit.Framework.TestAttribute
import kotlin.coroutines.Continuation
import kotlin.coroutines.EmptyCoroutineContext
import kotlin.coroutines.startCoroutine

private class Key<T>(val value: T)
private interface Pinger { fun ping(): String }
private class Receiver(key: Key<String>) : ForwardMiddle<Key<String>>(key), Pinger
private class ConsumerLeaf : Leaf<String> {
    override val item = Cell<String?>("consumer")
    override fun echo(value: String): String = "$value/${item.value}"
}
private class ConsumerSuspendLeaf : SuspendLeaf<Int?> {
    override suspend fun echo(value: Int?): Int? = value?.plus(1)
}
private fun <T> readDerived(value: Derived<Int, T>): T? = value.cell.value
private fun <T> readContract(value: ContractDerived<Int, T>): T? = value.box.value

class SourceInheritedOwnerTests {
    @TestAttribute
    fun liftedAndSuspendImplementationsFillInheritedSlots() {
        val mapper = InheritedMapper<String> { "<$it>" }
        check(mapInherited(mapper, "leaf") == "<leaf>")
        val base: MapperBase<String> = mapper
        check(base.map("base") == "<base>")

        val consumer = ConsumerSuspendLeaf()
        val ancestor: SuspendRoot<Int?> = consumer
        val body: suspend () -> Unit = {
            check(echoSuspendLeaf(consumer, 41) == 42)
            check(ancestor.echo(null) == null)
        }
        var completed = false
        body.startCoroutine(object : Continuation<Unit> {
            override val context = EmptyCoroutineContext
            override fun resumeWith(result: Result<Unit>) {
                result.getOrThrow()
                completed = true
            }
        })
        check(completed)
    }

    @TestAttribute
    fun inheritedOwnersPreserveSourceArguments() {
        check(Derived<String, Int>("tag", 17).cell.value == 17)
        check(Derived<Int, String>(1, "value").cell.value == "value")
        check(NullableDerived(null).cell.value == null)
        check(NullableDerived(23).cell.value == 23)
        val nullable = NullableLayer<Int?>(41)
        val empty = NullableLayer<Int?>(null)
        val reference = NullableLayer<String?>("nullable")
        check(nullable.cell.value == 41)
        check(empty.cell.value == null)
        check(reference.cell.value == "nullable")
    }

    @TestAttribute
    fun genericReceiversPreserveInheritedClassAndInterfaceArguments() {
        val pinger: Pinger = Receiver(Key("key"))
        check(pinger.ping() == "ping")
        val leaf: Leaf<Int?> = LeafImpl(43)
        check(leaf.item.value == 43)
        check(echoLeaf(leaf, null) == null)
        val consumer = ConsumerLeaf()
        check(echoLeaf(consumer, "leaf") == "leaf/consumer")
        val ancestor: Root<String> = consumer
        check(ancestor.echo("root") == "root/consumer")
        val defaultLeaf: DefaultLeaf = DefaultLeafImpl()
        check(defaultLeaf.answer == 47)
        check(readDerived(Derived<Int, String>(1, "generic")) == "generic")
        check(readDerived(Derived<Int, Int>(1, 31)) == 31)
        check(readContract(ContractDerived<Int, String>(1, "interface")) == "interface")
        check(readContract(ContractDerived<Int, Int>(1, 37)) == 37)
    }
}
