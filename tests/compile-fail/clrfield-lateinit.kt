import kotlin.clr.ClrField

class ExplicitLateinit<T : Any> {
    @ClrField lateinit var value: T
}

class Host
@ClrField companion var Host.delegated: Int by kotlin.properties.Delegates.notNull<Int>()
