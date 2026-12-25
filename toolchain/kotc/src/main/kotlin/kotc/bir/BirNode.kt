package kotc.bir

// Kotlin vocabulary only. Physical CLR decisions belong to bir2cir.
sealed interface BirValue {
    fun writeJson(output: StringBuilder)
    fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) = writeJson(output)
}

sealed class BirNode : BirValue {
    fun toJson(): String = buildString { writeJson(this) }
}

sealed class BirStatement : BirNode()
sealed class BirExpression : BirNode()
sealed interface BirBranch : BirValue
sealed interface BirTypeDeclaration : BirValue

internal fun BirStaticTarget.validateSelection() {
    require((owner === BirField.Absent) == (ownerType != null))
    require(calleeOwner == null || owner === BirField.Null)
    require(declarationId != "" && nativeMethodKey != "" && awaitProtocol != "")
    require(anySlot != false && externalMember?.iteratorProtocol == null)
}

// Run from each generated alternative, including data-class copies. A
// projection's spelling is not evidence of a selected protocol or member.
internal fun BirInstanceTarget.validateSelection() {
    when (this) {
        is BirInstanceTarget.Kotlin -> require(declarationId.isNotEmpty() && externalMember?.iteratorProtocol == null)
        is BirInstanceTarget.Native -> require(nativeMethodKey.isNotEmpty() && externalMember?.iteratorProtocol == null)
        is BirInstanceTarget.Iterator -> require(!externalMember.iteratorProtocol.isNullOrEmpty())
        is BirInstanceTarget.Await -> require(awaitProtocol.isNotEmpty() && externalMember?.iteratorProtocol == null)
        is BirInstanceTarget.ObjectSlot -> require(anySlot)
        is BirInstanceTarget.Inherited -> require(overrides.any { edge ->
            edge.declarationId != null || edge.nativeMethodKey != null ||
                edge.inheritedTargets.orEmpty().any { it.declarationId != null || it.nativeMethodKey != null }
        }) { "Instance call on $ownerType has no selected inherited edge" }
    }
}
