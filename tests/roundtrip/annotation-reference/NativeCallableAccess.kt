package roundtrip.nativecallableaccess

import kotlin.clr.ClrField

open class NativeCallableAccess protected constructor() {
    private fun implementation(): Int = 3
    @ClrField protected val field: Int = 5
    protected val property: Int get() = implementation()
    protected suspend fun asynchronous(): Int = property
}
