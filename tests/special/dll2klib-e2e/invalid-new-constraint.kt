import Probe.FreshConstraintBox

class LocalNeedsArgument(val value: Int)

fun invalidNewConstraint() {
    FreshConstraintBox<LocalNeedsArgument>()
}
