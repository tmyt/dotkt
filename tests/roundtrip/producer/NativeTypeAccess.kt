package roundtrip.nativetypeaccess

internal class TopLevel

class Host {
    internal class Nested
    private class Hidden
    @PublishedApi internal class Published
}

class GenericHost<T> {
    internal class InternalFromStaticCarrier
    private class HiddenFromStaticCarrier
    fun usePrivateType(): Any = HiddenFromStaticCarrier()
}
