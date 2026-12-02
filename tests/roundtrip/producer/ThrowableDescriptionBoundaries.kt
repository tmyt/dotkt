package roundtrip.throwabledescription

class ProducerDefaultDescription : IllegalStateException("producer-default")

class ProducerObservableDescription(private val text: String, private val failure: Throwable?) :
    RuntimeException("kotlin-message", RuntimeException("kotlin-cause")) {
    var calls = 0
        private set

    override fun toString(): String {
        calls++
        failure?.let { throw it }
        return text
    }
}

fun sourceThrowableDescription(value: Throwable): String = value.toString()
fun sourceAnyDescription(value: Any): String = value.toString()
fun <T> sourceGenericDescription(value: T): String = value.toString()
fun nativeThrowableDescription(value: Throwable): String = (value as System.Exception).ToString()
fun detailedThrowableDescription(value: Throwable): String = value.stackTraceToString()
fun wrapCauseOnly(value: Throwable): Throwable = RuntimeException(value)
fun causeOnlyMessage(value: Throwable): String? = wrapCauseOnly(value).message
