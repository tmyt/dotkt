package service.fixture

private class InlineConsumer constructor() {
    val result: Int

    init { result = sessionInline(5) { it } }
}
