package kotc.bir

import java.util.IdentityHashMap

/** An executable-graph occurrence, not a display name or a physical local slot. */
class BirLocalBinding

/** One context per standalone output. Nested executable bodies share it. */
class BirLocalBindingOrdinals internal constructor() {
    private var ordinals: IdentityHashMap<BirLocalBinding, Int>? = null

    internal fun ordinal(binding: BirLocalBinding): Int {
        val current = ordinals ?: IdentityHashMap<BirLocalBinding, Int>().also { ordinals = it }
        return current.getOrPut(binding) { current.size }
    }
}
