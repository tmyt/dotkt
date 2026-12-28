package scope.friendowner

fun main() {
    check(HiddenOwner(42).value == 42)
    check(makeHiddenOwner().read() == 42)
    check(HiddenOwner.Nested(42).value == 42)
    check(PublicOwner(42).value == 42)
    val hidden = HiddenOwner(0)
    hidden.field = 42
    check(hidden.field == 42)
    check(HiddenObject.read() == 42)
    check(HiddenOwner.readCompanion() == 42)
    check(makeJoinedCall().joinedRead() == 42)

    var raised = 0
    val subscription = hidden.changed.subscribe(System.Action { raised++ })
    hidden.fire()
    subscription.close()
    hidden.fire()
    check(raised == 1)
}
