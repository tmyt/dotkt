import roundtrip.dataidentity.*

var reads = 0
fun nextPoint(): Point { reads++; return Point(8) }
fun inheritedValue(box: AccessorChild<*>): Any? = box.value

fun main() {
    val interval = Interval(2, 5)
    check(argumentOrder == "52")
    (val end, val start) = interval
    check(start == 2 && end == 5 && interval.toString() == "Interval(start=2, end=5)")
    val same: Any = Interval(2, 5)
    check(interval == same && interval.hashCode() == same.hashCode() && interval != Interval(2, 6))
    val base: OrderedInterval<Int> = interval
    check(base == same)
    try {
        Interval(5, 2)
        error("base initializer was skipped")
    } catch (_: IllegalArgumentException) {}
    check(Scalar(3).n == 3 && missing() == Missing)
    val point = Point()
    point.bodyState = 99
    val changed = point.copy(label = "changed")
    check(changed.x == 3 && changed.label == "changed" && changed.bodyState == 17)
    val (x, label) = changed
    check(x == 3 && label == "changed")
    check(Point("four") == Point(4, "four"))
    check(point.copy("x") == 7)
    check(nextPoint().copy(label = "once").x == 8 && reads == 1)
    val generic = Box(23).copy(tag = "changed")
    check(generic.value == 23 && generic.tag == "changed")
    check(Hidden.make(6).copy().value == 6)
    check(Secret(12).copy().reveal() == 12)
    check(FieldData(14).copy().value == 14)
    check(Named(16).copy().value == 16)
    check(Virtual(18).copy().value == 18)
    check(inheritedValue(AccessorChild("selected", "sibling")) == "selected")
    val star: Box<*> = Box("star")
    check(star.copy().value == "star")
    check(Box<Int?>(null).copy().value == null)
    check(Box<Int?>(24).copy().value == 24)
    check(Container.Nested(5).copy().value == 5)
    check(Token.toString() == "Token")
    check(Ordinary(9).copy().component1() == 9)
    check(Pair(4, "x").copy(second = "y") == Pair(4, "y"))
    println("data identity roundtrip: OK")
}
