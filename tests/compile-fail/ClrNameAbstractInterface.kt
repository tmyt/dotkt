interface ClrNameAbstractInterface {
    @get:kotlin.clr.ClrName("ReadMember")
    val member: Int
}

class ClrNameAbstractInterfaceImpl : ClrNameAbstractInterface {
    @Suppress("INAPPLICABLE_JVM_NAME")
    @get:kotlin.jvm.JvmName("ReadMember")
    @set:kotlin.clr.ClrName("WriteMember")
    override var member: Int = 1
}

interface AnnotatedAnySlot {
    @kotlin.clr.ClrName("Describe")
    override fun toString(): String
}
