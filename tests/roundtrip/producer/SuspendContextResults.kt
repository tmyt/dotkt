package roundtrip.ctxparams

suspend fun makeSuspendCtxFn(): context(Scale) () -> Int = { contextOf<Scale>().factor }
