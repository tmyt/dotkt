fun verifySuppression() {
    val cause = RuntimeException("original-cause")
    val failure = RuntimeException("original-failure", cause)
    val first = RuntimeException("first-suppressed")
    val second = RuntimeException("second-suppressed")

    failure.addSuppressed(first)
    val snapshot = failure.suppressedExceptions
    failure.addSuppressed(second)
    check(snapshot.single() === first)
    check(failure.suppressedExceptions[1] === second)
    check(failure.cause === cause)

    val details = failure.stackTraceToString()
    check("original-failure" in details && "original-cause" in details)
    check(details.indexOf("first-suppressed") in 0 until details.indexOf("second-suppressed"))
}
