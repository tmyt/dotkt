package scope.consumer

import ScopeCase.Factory
import ScopeCase.ArrayNamesake
import ScopeCase.Authored
import ScopeCase.IValue
import ScopeCase.IBound
import ScopeCase.IConstrained
import ScopeCase.IOwnerConstrained
import ScopeCase.IProjectedDefault
import ScopeCase.ISelectedDefault
import ScopeCase.ISource
import ScopeCase.Mode
import ScopeCase.Node
import ScopeCase.NodeSource
import ScopeCase.SelectedSingleton
import ScopeCase.Slot
import ScopeCase.Transform
import ScopeCase.Witness
import ScopeCase.increment
import ScopeCase.authored
import ScopeCase.authoredCompanion
import ScopeCase.inlineAuthoredCompanion
import ScopeCase.defaultSingleton
import ScopeCase.producerSingleton
import ScopeCase.readDefault
import ScopeCase.readPayload
import ScopeCase.scopeSelection
import System.Runtime.CompilerServices.IteratorStateMachineAttribute
import kotlin.clr.ClrPointer
import kotlin.reflect.KClassifier
import kotlin.reflect.KType
import kotlin.reflect.typeOf
import scope.overrideowner.PlainReader
import scope.overrideowner.SelectedBound
import scope.overrideowner.SelectedReader

fun selectedRegex(): Regex = Regex("a+").also {
    check(it.matches("aa") && !it.matches("ab"))
}

private fun <T> captureWitness(input: Witness<T>): Any = input

fun readCapturedWitness(input: Witness<*>): Any = captureWitness(input)

class Inherited : Node(), IValue {
    override fun Read(): Int = 42
}

private open class ScopedOverrideValue : SelectedBound()
private class ScopedOverrideReader : SelectedReader<ScopedOverrideValue> {
    override fun <A : ScopedOverrideValue> read(item: A): A = item
}

private class ScopedPlainReader : PlainReader {
    override fun <T> read(item: T): T = item
}

private fun checkScopedOverride() {
    val value = ScopedOverrideValue()
    val reader: SelectedReader<ScopedOverrideValue> = ScopedOverrideReader()
    check(reader.read(value) === value)
    val plain: PlainReader = ScopedPlainReader()
    check(plain.read(value) === value)
}

interface TextReader {
    fun ReadText(value: String): String
    fun ReadValue(value: String): String
}
class InheritedText : Node(), TextReader

private interface LocalSuspendSink<T> {
    suspend fun load(value: T): T
}

private interface LocalTextSink : LocalSuspendSink<String>

private open class LocalSuspendBody<T> : LocalSuspendSink<T> {
    override suspend fun load(value: T): T = value
    suspend fun load(value: String?): String = "other:$value"
}

private class LocalInheritedSink : LocalSuspendBody<String>(), LocalTextSink

open class DefaultWithCollision : ISelectedDefault {
    @kotlin.clr.ClrName("ReadDefault") fun ordinaryMethod(): Int = -1
    fun get_Value(): Int = -2
    open val Collision: Int get() = -3
    open val ClosedCollision: Int get() = -4
}

open class ProjectedDefaultWithCollision : IProjectedDefault<Int?> {
    open fun get_Value(): Int = -5
}

class OwnerConstrained : IOwnerConstrained<Node> {
    override fun <U> ReadOwner(): Int where U : Node, U : IBound = 6
}

class GenericInherited : Slot<String>()

interface VarianceRelay<out T> : ISource<T> {
    @kotlin.clr.ClrName("Produce")
    fun nearby(): Int = -7
}
class StringRelay : VarianceRelay<String> {
    override fun Produce(): String = "selected"
}
fun readProjectedRelay(receiver: VarianceRelay<*>): Any? = receiver.Produce()
fun <T : ISource<String>> keepNativeSource(value: T): T = value
fun <T : Witness<String>> listOfWitness(value: T): System.Collections.Generic.List<T> =
    System.Collections.Generic.List<T>().apply { Add(value) }

class Source : NodeSource() {
    override val Current: Node get() = Node()
}

class Constrained : IConstrained {
    override fun <T : IBound> Read(): Nothing = error("selected override")
}

fun wrapFunction(f: (Node) -> Node): Transform = Transform(f)

class AuthoredInherited : Authored<String>("override") {
    override fun read(): String = "derived"
}

class Tokens {
    @IteratorStateMachineAttribute(Node::class)
    fun token(): kotlin.reflect.KClass<*> = Node::class
}

fun nodeTypeTest(value: Any): Boolean = value is Node
fun nodeCast(value: Any): Any? = value as? Node
@Suppress("UNCHECKED_CAST")
fun <T : Node> castNodes(value: Any): Array<T>? = value as? Array<T>
fun forward(): Node = Factory.Make()
fun star(value: Slot<*>): Any = value
fun starTest(value: Any): Boolean = value is Slot<*>
fun <S : Slot<*>> constrainedTag(value: S): String = value.ReadTag()
fun <S : Slot<*>> constrainedProperty(value: S): String = value.Tag
fun readSlot(values: Array<Slot<String>>): Slot<String> = values[0]
fun writeSlot(values: Array<Slot<String>>, value: Slot<String>) { values[0] = value }

fun selectedStdlibRange(first: Int): IntRange = first..(first + 1)
fun selectedRangeNamesake() = Factory.MakeRangeNamesake()
fun selectedArrayNamesake(): Int = ArrayNamesake.Read(ArrayNamesake.Create())

@Target(AnnotationTarget.FUNCTION)
annotation class SelectedMarker

@SelectedMarker
fun selectedClassifier(type: KType): KClassifier? = type.classifier
fun keepPointer(pointer: ClrPointer<Int>): ClrPointer<Int> = pointer

// A suspend main drains through the core Task<T> even though ScopeShadow defines Task namesakes.
suspend fun main() {
    check(LocalInheritedSink().load("drained") == "drained")
    scope.callbacks.checkSharedCallbacks()
    check(listOf(selectedStdlibRange(41))[0].first == 41)
    check(selectedRangeNamesake().Read() == -14)
    check(selectedArrayNamesake() == 17)
    check(selectedClassifier(typeOf<String>()) == String::class)
    val value = forward()
    check(Factory.MakeParcel().ReadParcel() == "public parcel")
    check(Factory.IsNodeType(Tokens().token()))
    check(Factory.IsNodeAttribute(Tokens::class, "token"))
    check(nodeTypeTest(value) && nodeCast(value) === value)
    val nodes = arrayOf(value)
    check(castNodes<Node>(nodes) === nodes && castNodes<Node>(arrayOf("other")) == null)
    val witness = Witness<String>()
    check(listOfWitness(witness)[0] === witness)
    check(readCapturedWitness(witness) === witness)
    val construct = Factory::Make
    check(nodeTypeTest(construct()) && nodeTypeTest(Node()))
    check(Factory.Invoke { it + 1 } == 42)
    check(Factory.Verify(Source(), wrapFunction { it }, Constrained()))
    check(Factory.ReadMode() == 42)
    check(Factory.ReadMode(Mode.Default.inv()) == -43)
    check(Factory.Field == 42)
    Factory.Field = 7
    check(Factory.Field == 7)
    val child: IValue = Inherited()
    check(child.Read() == 42)
    val relay = StringRelay()
    check(relay.nearby() == -7 && readProjectedRelay(relay) == "selected")
    val inheritedText: TextReader = InheritedText()
    check(inheritedText.ReadText("chosen") == "public:chosen")
    check(inheritedText.ReadValue("constructed") == "constructed")
    val default = DefaultWithCollision()
    check(Factory.VerifyDefault(default) && default.ordinaryMethod() == -1 && default.get_Value() == -2)
    check(default.Collision == -3 && default.ClosedCollision == -4)
    val projectedDefault = ProjectedDefaultWithCollision()
    check(Factory.VerifyProjectedDefault(projectedDefault) && projectedDefault.get_Value() == -5)
    check(Factory.ReadOwner(OwnerConstrained()) == 6)
    val generic: Slot<String> = GenericInherited()
    check(star(generic) === generic)
    check(starTest(generic) && !starTest("other"))
    check(constrainedTag(generic) == "public slot" && constrainedProperty(generic) == "public property")
    val slots = arrayOf(generic)
    check(readSlot(slots) === generic)
    val replacement = Slot<String>()
    writeSlot(slots, replacement)
    check(readSlot(slots) === replacement)
    check(increment(41) == 42)
    check(increment("abc") == 3)
    val fromLibrary = authored()
    check(fromLibrary.value == "library" && Authored("use").read() == "use")
    check(Authored.Companion === authoredCompanion() && Authored.Companion.tag() == "companion")
    check(Authored.Companion === inlineAuthoredCompanion())
    check(readDefault() == "default")
    check(readPayload() == 41)
    check(SelectedSingleton === producerSingleton() && SelectedSingleton.INSTANCE == 73)
    check(SelectedSingleton === defaultSingleton())
    check(scopeSelection().select("selected") == "selected")
    checkScopedOverride()
    check(ScopeCase.Payload("local").value == "local")
    val authoredBase: Authored<String> = AuthoredInherited()
    check(authoredBase.value == "override" && authoredBase.read() == "derived")
    check((fromLibrary as Any) is Authored<*>)
    verifySuspendReceiverScope()
    checkNativeTag()
    checkDelegateScope()
}
