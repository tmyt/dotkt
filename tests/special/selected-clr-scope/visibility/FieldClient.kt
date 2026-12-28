package scope.friendfields

fun main() {
    check(initial == 41)
    mutable += initial
    check(mutable == 42)

    val read = ::initial
    val write = ::mutable
    check(read.get() == 41)
    write.set(read() + 2)
    check(write.get() == 43 && mutable == 43)
}
