import BidirectionalInterop.NativePropertyBase
import BidirectionalInterop.ICaptionMethod
import BidirectionalInterop.CaptionBase

class ExportedNativeProperties : NativePropertyBase(), ICaptionMethod {
    override var Item: System.IComparable = System.Version(1, 0) as System.IComparable
    override val Caption: String get() = "override"
    override fun get_Caption(): String = "ordinary function"
    fun get_Caption(index: Int): Int = index
    protected override val ProtectedValue: Int get() = 42
}

fun callOrdinaryCaption(instance: ExportedNativeProperties): String = instance.get_Caption()

class IndependentCaption : CaptionBase() {
    fun get_Caption(): String = "not an override"
}

private var staticPropertyStorage: Int = 17
var exportedStaticProperty: Int
    get() = staticPropertyStorage
    set(value) { staticPropertyStorage = value }
