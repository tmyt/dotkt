open class ClrNameOpenBase {
    @kotlin.clr.ClrName("renamed")
    open fun member(): Int = 1
}

class ClrNameOpenOverride : ClrNameOpenBase() {
    @kotlin.clr.ClrName("renamed")
    override fun member(): Int = 2
}
