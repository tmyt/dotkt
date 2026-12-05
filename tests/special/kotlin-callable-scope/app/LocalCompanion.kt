package callableScope

class CompanionTwin { companion object }

fun localCompanion(): Any = CompanionTwin.Companion
