package scope.friendowner

fun main() {
    check(HiddenOwner(42).value == 42)
    check(makeHiddenOwner().read() == 42)
    check(HiddenOwner.Nested(42).value == 42)
    check(PublicOwner(42).value == 42)
}
