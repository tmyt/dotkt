package kotc.backend

import kotc.bir.*
import org.msgpack.core.MessagePack
import kotlin.test.*

class InstanceTargetTest {
    private val owner = TypeNode.Fqn("Parent", listOf(TypeNode.Fqn("Item")), kotlinAssembly = "Producer")
    private val edge = BirOverride(owner, "read", "method", 0, declarationId = "base")

    @Test
    fun kotlinSelectionRetainsTheWitnessAndLineageInBothWriters() {
        val target = instanceTarget(owner, "entry", "physical", listOf(edge), null)
        assertIs<BirInstanceTarget.Kotlin>(target)
        val call = BirCallInstance(target, BirLocal(BirLocalBinding()), "read", emptyList()).copy(virtual = true)
        val json = call.toJson()
        val bytes = MessagePack.newDefaultBufferPacker().use {
            BirMessagePack.write(call, it)
            it.toByteArray()
        }
        val packed = MessagePack.newDefaultUnpacker(bytes).use { it.unpackValue().toJson() }
        for (encoded in listOf(json, packed)) {
            assertContains(encoded, "\"target\":{\"kind\":\"kotlin\",\"ownerType\":")
            assertContains(encoded, "\"declarationId\":\"entry\"")
            assertContains(encoded, "\"nativeMethodKey\":\"physical\"")
            assertContains(encoded, "\"declarationId\":\"base\"")
            assertContains(encoded, "\"kotlinAssembly\":\"Producer\"")
        }
    }

    @Test
    fun protocolsAndInheritedViewsRequireSelections() {
        val nativeOwner = TypeNode.Fqn("Sequence", assembly = "Library")
        val spelling = BirExternalMemberBinding("Sequence", "iterator")
        val inherited = assertIs<BirInstanceTarget.Inherited>(instanceTarget(owner, null, null, listOf(edge), null))
        assertFailsWith<IllegalArgumentException> { inherited.copy(overrides = emptyList()) }
        assertFailsWith<IllegalArgumentException> { BirInstanceTarget.Iterator(nativeOwner, spelling) }
        assertFailsWith<IllegalArgumentException> { BirInstanceTarget.ObjectSlot(owner, false) }
        assertIs<BirInstanceTarget.Iterator>(instanceTarget(nativeOwner, null, null, null,
            spelling.copy(iteratorProtocol = "steps")))
        assertFailsWith<IllegalArgumentException> { instanceTarget(nativeOwner, null, null, null, spelling) }
        assertFailsWith<IllegalArgumentException> {
            instanceTarget(owner, null, null, listOf(edge.copy(declarationId = null)), null)
        }
        assertFailsWith<IllegalArgumentException> {
            instanceTarget(nativeOwner, null, "method", null, null, suspension = SourceCallSuspension(true, "steps", owner))
        }
    }
}
