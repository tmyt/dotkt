import abi.baseline.Combine
import abi.baseline.Step
import abi.baseline.route

fun main() {
    val step: Step = ClrStep()
    val combine: Combine = ClrCombine()
    println("override=${step.step(4)}")
    println("interface=${combine.mix(5, 9)}")
    println("routed=${route(step, combine, 4)}")
}
