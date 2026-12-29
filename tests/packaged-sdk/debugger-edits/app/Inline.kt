inline fun documentWitness(body: (Int) -> Int): Int {
    val seed = 40
    val result = body(seed)
    return result + 1
}
