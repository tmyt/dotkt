fun independentStatement(input: Int): Int {
    // The following line lies in the other method's combined numeric range,
    // but not in its range in this document.
    val independent = input + 1
    return independent
}

fun readSecondaryDocument(): Int {
    val seed = 1
    val result = documentWitness { input ->
        input + seed
    }
    return result
}
