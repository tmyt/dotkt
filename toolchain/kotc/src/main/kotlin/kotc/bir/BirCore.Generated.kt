// Generated from docs/bir-cir.schema.json; run scripts/generate-ir-model.py.
package kotc.bir

data class BirInheritedEventGetter(
    val kind: String,
    val selection: String? = null
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"kind\":")
        TypeNodeJson.writeString(kind, output)
        selection?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"selection\":")
            TypeNodeJson.writeString(value, output)
        }
        output.append('}')
    }
}

data class BirFileDeclaration(
    val fileClass: String,
    val fields: List<BirFieldDeclaration>,
    val methods: List<BirFunctionDeclaration>,
    val properties: List<BirPropertyDeclaration>,
    val types: List<BirTypeDeclaration>,
    val refTypes: List<BirRefTypeDeclaration>,
    val kotlinMetadata: String? = null,
    val declarationAssembly: String? = null
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"fileClass\":")
        TypeNodeJson.writeString(fileClass, output)
        if (hasField) output.append(','); hasField = true; output.append("\"fields\":")
        output.append('[')
        fields.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        if (hasField) output.append(','); hasField = true; output.append("\"methods\":")
        output.append('[')
        methods.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        if (hasField) output.append(','); hasField = true; output.append("\"properties\":")
        output.append('[')
        properties.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        if (hasField) output.append(','); hasField = true; output.append("\"types\":")
        output.append('[')
        types.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        if (hasField) output.append(','); hasField = true; output.append("\"refTypes\":")
        output.append('[')
        refTypes.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        kotlinMetadata?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"kotlinMetadata\":")
            TypeNodeJson.writeString(value, output)
        }
        declarationAssembly?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"declarationAssembly\":")
            TypeNodeJson.writeString(value, output)
        }
        output.append('}')
    }
}

data class BirExpressionQuote(
    val type: TypeNode,
    val input: TypeNode,
    val result: TypeNode,
    val parameterName: String,
    val tree: BirQuotedOperation,
    val captures: List<BirQuoteCapture>,
    val span: BirSourceSpan? = null
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"expressionQuote\"")
        output.append(",\"type\":")
        type.writeJson(output, localOrdinals)
        output.append(",\"input\":")
        input.writeJson(output, localOrdinals)
        output.append(",\"result\":")
        result.writeJson(output, localOrdinals)
        output.append(",\"parameterName\":")
        TypeNodeJson.writeString(parameterName, output)
        output.append(",\"tree\":")
        tree.writeJson(output, localOrdinals)
        output.append(",\"captures\":")
        output.append('[')
        captures.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        span?.let { value ->
            output.append(",\"span\":")
            value.writeJson(output, localOrdinals)
        }
        output.append('}')
    }
}

data class BirQuoteCapture(
    val value: BirExpression,
    val type: TypeNode,
    val cell: Boolean? = null
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"value\":")
        value.writeJson(output, localOrdinals)
        if (hasField) output.append(','); hasField = true; output.append("\"type\":")
        type.writeJson(output, localOrdinals)
        cell?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"cell\":")
            output.append(value)
        }
        output.append('}')
    }
}

data class BirQuotedOperation(
    val type: TypeNode,
    val span: BirSourceSpan? = null,
    val parameter: Boolean? = null,
    val constant: BirLiteral? = null,
    val capture: Int? = null,
    val call: BirQuotedCall? = null,
    val binary: BirQuotedBinary? = null,
    val upcast: BirQuotedOperation? = null
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"type\":")
        type.writeJson(output, localOrdinals)
        span?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"span\":")
            value.writeJson(output, localOrdinals)
        }
        parameter?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"parameter\":")
            output.append(value)
        }
        constant?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"constant\":")
            value.writeJson(output, localOrdinals)
        }
        capture?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"capture\":")
            output.append(value)
        }
        call?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"call\":")
            value.writeJson(output, localOrdinals)
        }
        binary?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"binary\":")
            value.writeJson(output, localOrdinals)
        }
        upcast?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"upcast\":")
            value.writeJson(output, localOrdinals)
        }
        output.append('}')
    }
}

data class BirQuotedCall(
    val owner: TypeNode,
    val name: String,
    val methodTypeArgs: List<TypeNode>,
    val arguments: List<BirQuotedOperation>,
    val property: Boolean? = null,
    val methodKey: String? = null,
    val declarationId: String? = null,
    val externalMember: BirExternalMemberBinding? = null,
    val receiver: BirQuotedOperation? = null
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"owner\":")
        owner.writeJson(output, localOrdinals)
        if (hasField) output.append(','); hasField = true; output.append("\"name\":")
        TypeNodeJson.writeString(name, output)
        property?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"property\":")
            output.append(value)
        }
        methodKey?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"methodKey\":")
            TypeNodeJson.writeString(value, output)
        }
        declarationId?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"declarationId\":")
            TypeNodeJson.writeString(value, output)
        }
        externalMember?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"externalMember\":")
            value.writeJson(output, localOrdinals)
        }
        if (hasField) output.append(','); hasField = true; output.append("\"methodTypeArgs\":")
        output.append('[')
        methodTypeArgs.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        receiver?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"receiver\":")
            value.writeJson(output, localOrdinals)
        }
        if (hasField) output.append(','); hasField = true; output.append("\"arguments\":")
        output.append('[')
        arguments.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        output.append('}')
    }
}

data class BirQuotedBinary(
    val operator: String,
    val left: BirQuotedOperation,
    val right: BirQuotedOperation
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"operator\":")
        TypeNodeJson.writeString(operator, output)
        if (hasField) output.append(','); hasField = true; output.append("\"left\":")
        left.writeJson(output, localOrdinals)
        if (hasField) output.append(','); hasField = true; output.append("\"right\":")
        right.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirBinaryOperation(
    val op: String,
    val lhs: BirExpression,
    val rhs: BirExpression
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"binOp\"")
        output.append(",\"op\":")
        TypeNodeJson.writeString(op, output)
        output.append(",\"lhs\":")
        lhs.writeJson(output, localOrdinals)
        output.append(",\"rhs\":")
        rhs.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirCast(
    val type: TypeNode,
    val e: BirExpression,
    val reifiedTypeOperand: Boolean? = null,
    val erasedTypeOperand: TypeNode? = null
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"cast\"")
        output.append(",\"type\":")
        type.writeJson(output, localOrdinals)
        reifiedTypeOperand?.let { value ->
            output.append(",\"reifiedTypeOperand\":")
            output.append(value)
        }
        erasedTypeOperand?.let { value ->
            output.append(",\"erasedTypeOperand\":")
            value.writeJson(output, localOrdinals)
        }
        output.append(",\"e\":")
        e.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirIsInstance(
    val type: TypeNode,
    val e: BirExpression
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"isInst\"")
        output.append(",\"type\":")
        type.writeJson(output, localOrdinals)
        output.append(",\"e\":")
        e.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirInstanceOrNull(
    val type: TypeNode,
    val e: BirExpression,
    val reifiedTypeOperand: Boolean? = null,
    val erasedTypeOperand: TypeNode? = null
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"isInstRef\"")
        output.append(",\"type\":")
        type.writeJson(output, localOrdinals)
        reifiedTypeOperand?.let { value ->
            output.append(",\"reifiedTypeOperand\":")
            output.append(value)
        }
        erasedTypeOperand?.let { value ->
            output.append(",\"erasedTypeOperand\":")
            value.writeJson(output, localOrdinals)
        }
        output.append(",\"e\":")
        e.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirSafeValueCast(
    val elem: TypeNode,
    val e: BirExpression
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"safeCastValue\"")
        output.append(",\"elem\":")
        elem.writeJson(output, localOrdinals)
        output.append(",\"e\":")
        e.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirConcat(
    val parts: List<BirExpression>
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"concat\"")
        output.append(",\"parts\":")
        output.append('[')
        parts.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        output.append('}')
    }
}

data class BirRuntimeClass(
    val e: BirExpression
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"getType\"")
        output.append(",\"e\":")
        e.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirNullableWrap(
    val elem: TypeNode,
    val e: BirExpression
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"nullableWrap\"")
        output.append(",\"elem\":")
        elem.writeJson(output, localOrdinals)
        output.append(",\"e\":")
        e.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirArrayGet(
    val array: BirExpression,
    val index: BirExpression
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"arrayGet\"")
        output.append(",\"array\":")
        array.writeJson(output, localOrdinals)
        output.append(",\"index\":")
        index.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirArraySet(
    val array: BirExpression,
    val index: BirExpression,
    val value: BirExpression
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"arraySet\"")
        output.append(",\"array\":")
        array.writeJson(output, localOrdinals)
        output.append(",\"index\":")
        index.writeJson(output, localOrdinals)
        output.append(",\"value\":")
        value.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirArrayLength(
    val array: BirExpression
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"arrayLen\"")
        output.append(",\"array\":")
        array.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirNewArray(
    val elem: TypeNode,
    val elems: List<BirExpression>
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"newArray\"")
        output.append(",\"elem\":")
        elem.writeJson(output, localOrdinals)
        output.append(",\"elems\":")
        output.append('[')
        elems.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        output.append('}')
    }
}

data class BirNewArraySized(
    val elem: TypeNode,
    val size: BirExpression
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"newArraySized\"")
        output.append(",\"elem\":")
        elem.writeJson(output, localOrdinals)
        output.append(",\"size\":")
        size.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirNewArrayInit(
    val elem: TypeNode,
    val size: BirExpression,
    val init: BirExpression
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"newArrayInit\"")
        output.append(",\"elem\":")
        elem.writeJson(output, localOrdinals)
        output.append(",\"size\":")
        size.writeJson(output, localOrdinals)
        output.append(",\"init\":")
        init.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirSpreadPart(
    val spread: Boolean,
    val e: BirExpression
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"spread\":")
        output.append(spread)
        if (hasField) output.append(','); hasField = true; output.append("\"e\":")
        e.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirSpreadConcat(
    val elem: TypeNode,
    val parts: List<BirSpreadPart>
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"spreadConcat\"")
        output.append(",\"elem\":")
        elem.writeJson(output, localOrdinals)
        output.append(",\"parts\":")
        output.append('[')
        parts.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        output.append('}')
    }
}

data class BirDefaultValue(
    val type: TypeNode
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"default\"")
        output.append(",\"type\":")
        type.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirEnumName(
    val type: TypeNode,
    val e: BirExpression
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"enumName\"")
        output.append(",\"type\":")
        type.writeJson(output, localOrdinals)
        output.append(",\"e\":")
        e.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirEnumOrdinal(
    val e: BirExpression,
    val type: TypeNode
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"enumOrdinal\"")
        output.append(",\"e\":")
        e.writeJson(output, localOrdinals)
        output.append(",\"type\":")
        type.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirEnumParse(
    val type: TypeNode,
    val arg: BirExpression
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"enumParse\"")
        output.append(",\"type\":")
        type.writeJson(output, localOrdinals)
        output.append(",\"arg\":")
        arg.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirObjectMethod(
    val method: String,
    val recv: BirExpression,
    val arg: BirExpression? = null
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"objMethod\"")
        output.append(",\"method\":")
        TypeNodeJson.writeString(method, output)
        output.append(",\"recv\":")
        recv.writeJson(output, localOrdinals)
        arg?.let { value ->
            output.append(",\"arg\":")
            value.writeJson(output, localOrdinals)
        }
        output.append('}')
    }
}

data class BirExternalMemberBinding(
    val owner: String,
    val member: String,
    val pairedMethodKey: String? = null,
    val readonlyOperands: Int? = null,
    val conversionTarget: Boolean? = null,
    val iteratorProtocol: String? = null
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"owner\":")
        TypeNodeJson.writeString(owner, output)
        if (hasField) output.append(','); hasField = true; output.append("\"member\":")
        TypeNodeJson.writeString(member, output)
        pairedMethodKey?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"pairedMethodKey\":")
            TypeNodeJson.writeString(value, output)
        }
        readonlyOperands?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"readonlyOperands\":")
            output.append(value)
        }
        conversionTarget?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"conversionTarget\":")
            output.append(value)
        }
        iteratorProtocol?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"iteratorProtocol\":")
            TypeNodeJson.writeString(value, output)
        }
        output.append('}')
    }
}

data class BirCallBinding(
    val id: String,
    val phase: String,
    val kind: String,
    val stable: Boolean,
    val type: TypeNode,
    val role: String,
    val expr: BirExpression
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"id\":")
        TypeNodeJson.writeString(id, output)
        if (hasField) output.append(','); hasField = true; output.append("\"phase\":")
        TypeNodeJson.writeString(phase, output)
        if (hasField) output.append(','); hasField = true; output.append("\"kind\":")
        TypeNodeJson.writeString(kind, output)
        if (hasField) output.append(','); hasField = true; output.append("\"stable\":")
        output.append(stable)
        if (hasField) output.append(','); hasField = true; output.append("\"type\":")
        type.writeJson(output, localOrdinals)
        if (hasField) output.append(','); hasField = true; output.append("\"role\":")
        TypeNodeJson.writeString(role, output)
        if (hasField) output.append(','); hasField = true; output.append("\"expr\":")
        expr.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirCallEvaluation(
    val type: TypeNode,
    val bindings: List<BirCallBinding>,
    val expr: BirExpression,
    val semanticOwner: String? = null
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"callEval\"")
        output.append(",\"type\":")
        type.writeJson(output, localOrdinals)
        semanticOwner?.let { value ->
            output.append(",\"semanticOwner\":")
            TypeNodeJson.writeString(value, output)
        }
        output.append(",\"bindings\":")
        output.append('[')
        bindings.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        output.append(",\"expr\":")
        expr.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirDefaultArgument(
    val declarationId: String? = null,
    val ownerType: TypeNode? = null,
    val nativeMethodKey: String? = null
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"defaultArg\"")
        declarationId?.let { value ->
            output.append(",\"declarationId\":")
            TypeNodeJson.writeString(value, output)
        }
        ownerType?.let { value ->
            output.append(",\"ownerType\":")
            value.writeJson(output, localOrdinals)
        }
        nativeMethodKey?.let { value ->
            output.append(",\"nativeMethodKey\":")
            TypeNodeJson.writeString(value, output)
        }
        output.append('}')
    }
}

data class BirInheritedOverrideTarget(
    val owner: TypeNode,
    val declarationId: String? = null,
    val nativeMethodKey: String? = null,
    val projectedDeclaringOwner: String? = null,
    val iteratorProtocol: String? = null,
    val awaitBridge: Boolean? = null,
    val nativeEvent: BirNativeEventBinding? = null,
    val indirect: Boolean? = null
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"owner\":")
        owner.writeJson(output, localOrdinals)
        declarationId?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"declarationId\":")
            TypeNodeJson.writeString(value, output)
        }
        nativeMethodKey?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"nativeMethodKey\":")
            TypeNodeJson.writeString(value, output)
        }
        projectedDeclaringOwner?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"projectedDeclaringOwner\":")
            TypeNodeJson.writeString(value, output)
        }
        iteratorProtocol?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"iteratorProtocol\":")
            TypeNodeJson.writeString(value, output)
        }
        awaitBridge?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"awaitBridge\":")
            output.append(value)
        }
        nativeEvent?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"nativeEvent\":")
            value.writeJson(output, localOrdinals)
        }
        indirect?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"indirect\":")
            output.append(value)
        }
        output.append('}')
    }
}

data class BirOverride(
    val owner: TypeNode,
    val member: String,
    val kind: String,
    val arity: Int,
    val declarationId: String? = null,
    val inheritedTargets: List<BirInheritedOverrideTarget>? = null,
    val nativeMethodKey: String? = null,
    val projectedDeclaringOwner: String? = null,
    val finalClassImplementation: Boolean? = null,
    val selectedPublicDeclaration: Boolean? = null,
    val nativeClassEventOverride: Boolean? = null,
    val nativeEvent: BirNativeEventBinding? = null,
    val eventDeclarationId: String? = null,
    val nativeFieldKey: String? = null,
    val awaitBridge: Boolean? = null,
    val iteratorProtocol: String? = null
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"owner\":")
        owner.writeJson(output, localOrdinals)
        if (hasField) output.append(','); hasField = true; output.append("\"member\":")
        TypeNodeJson.writeString(member, output)
        if (hasField) output.append(','); hasField = true; output.append("\"kind\":")
        TypeNodeJson.writeString(kind, output)
        if (hasField) output.append(','); hasField = true; output.append("\"arity\":")
        output.append(arity)
        declarationId?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"declarationId\":")
            TypeNodeJson.writeString(value, output)
        }
        inheritedTargets?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"inheritedTargets\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        nativeMethodKey?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"nativeMethodKey\":")
            TypeNodeJson.writeString(value, output)
        }
        projectedDeclaringOwner?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"projectedDeclaringOwner\":")
            TypeNodeJson.writeString(value, output)
        }
        finalClassImplementation?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"finalClassImplementation\":")
            output.append(value)
        }
        selectedPublicDeclaration?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"selectedPublicDeclaration\":")
            output.append(value)
        }
        nativeClassEventOverride?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"nativeClassEventOverride\":")
            output.append(value)
        }
        nativeEvent?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"nativeEvent\":")
            value.writeJson(output, localOrdinals)
        }
        eventDeclarationId?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"eventDeclarationId\":")
            TypeNodeJson.writeString(value, output)
        }
        nativeFieldKey?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"nativeFieldKey\":")
            TypeNodeJson.writeString(value, output)
        }
        awaitBridge?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"awaitBridge\":")
            output.append(value)
        }
        iteratorProtocol?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"iteratorProtocol\":")
            TypeNodeJson.writeString(value, output)
        }
        output.append('}')
    }
}

sealed interface BirStaticTarget : BirValue {
    val kind: String
    val owner: BirField<TypeNode> get() = BirField.Absent
    val ownerType: TypeNode? get() = null
    val calleeOwner: TypeNode? get() = null
    val declarationId: String? get() = null
    val nativeMethodKey: String? get() = null
    val externalMember: BirExternalMemberBinding? get() = null
    val awaitProtocol: String? get() = null
    val awaitResult: TypeNode? get() = null
    val anySlot: Boolean? get() = null
    data class Kotlin(
        override val declarationId: String,
        override val owner: BirField<TypeNode> = BirField.Absent,
        override val ownerType: TypeNode? = null,
        override val calleeOwner: TypeNode? = null,
        override val nativeMethodKey: String? = null,
        override val externalMember: BirExternalMemberBinding? = null,
        override val anySlot: Boolean? = null,
    ) : BirStaticTarget {
        override val kind get() = "kotlin"
        init { validateSelection() }
    }
    data class Native(
        override val nativeMethodKey: String,
        override val owner: BirField<TypeNode> = BirField.Absent,
        override val ownerType: TypeNode? = null,
        override val calleeOwner: TypeNode? = null,
        override val externalMember: BirExternalMemberBinding? = null,
        override val anySlot: Boolean? = null,
    ) : BirStaticTarget {
        override val kind get() = "native"
        init { validateSelection() }
    }
    data class Await(
        override val awaitProtocol: String,
        override val awaitResult: TypeNode,
        override val owner: BirField<TypeNode> = BirField.Absent,
        override val ownerType: TypeNode? = null,
        override val calleeOwner: TypeNode? = null,
        override val declarationId: String? = null,
    ) : BirStaticTarget {
        override val kind get() = "await"
        init { validateSelection() }
    }
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"kind\":")
        TypeNodeJson.writeString(kind, output)
        when (val present = owner) {
            BirField.Absent -> {}
            BirField.Null -> {
                if (hasField) output.append(','); hasField = true; output.append("\"owner\":")
                output.append("null")
            }
            is BirField.Value -> {
                if (hasField) output.append(','); hasField = true; output.append("\"owner\":")
                present.value.writeJson(output, localOrdinals)
            }
        }
        ownerType?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"ownerType\":")
            value.writeJson(output, localOrdinals)
        }
        calleeOwner?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"calleeOwner\":")
            value.writeJson(output, localOrdinals)
        }
        declarationId?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"declarationId\":")
            TypeNodeJson.writeString(value, output)
        }
        nativeMethodKey?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"nativeMethodKey\":")
            TypeNodeJson.writeString(value, output)
        }
        externalMember?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"externalMember\":")
            value.writeJson(output, localOrdinals)
        }
        awaitProtocol?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"awaitProtocol\":")
            TypeNodeJson.writeString(value, output)
        }
        awaitResult?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"awaitResult\":")
            value.writeJson(output, localOrdinals)
        }
        anySlot?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"anySlot\":")
            output.append(value)
        }
        output.append('}')
    }
}

data class BirCallStatic(
    val target: BirStaticTarget,
    val method: String,
    val args: List<BirExpression>,
    val companionCall: Boolean? = null,
    val prop: String? = null,
    val sig: List<TypeNode>? = null,
    val typeArgs: List<TypeNode>? = null,
    val shapeTypes: List<TypeNode>? = null,
    val argTypes: List<TypeNode>? = null,
    val ret: TypeNode? = null,
    val suspendCall: Boolean? = null,
    val collectionReceiverView: TypeNode? = null,
    val companionReceiver: TypeNode? = null,
    val sty: TypeNode? = null,
    val memberVisibility: String? = null,
    val memberOwnerTypeParams: List<TypeParameterDeclaration>? = null,
    val memberMethodTypeParams: List<TypeParameterDeclaration>? = null,
    val memberSignature: List<TypeNode>? = null,
    val memberReturnType: TypeNode? = null
) : BirExpression() {
    val owner get() = target.owner
    val ownerType get() = target.ownerType
    val calleeOwner get() = target.calleeOwner
    val declarationId get() = target.declarationId
    val nativeMethodKey get() = target.nativeMethodKey
    val externalMember get() = target.externalMember
    val awaitProtocol get() = target.awaitProtocol
    val awaitResult get() = target.awaitResult
    val anySlot get() = target.anySlot
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"callStatic\"")
        output.append(",\"target\":")
        target.writeJson(output, localOrdinals)
        companionCall?.let { value ->
            output.append(",\"companionCall\":")
            output.append(value)
        }
        output.append(",\"method\":")
        TypeNodeJson.writeString(method, output)
        prop?.let { value ->
            output.append(",\"prop\":")
            TypeNodeJson.writeString(value, output)
        }
        sig?.let { value ->
            output.append(",\"sig\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        typeArgs?.let { value ->
            output.append(",\"typeArgs\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        shapeTypes?.let { value ->
            output.append(",\"shapeTypes\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        argTypes?.let { value ->
            output.append(",\"argTypes\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        ret?.let { value ->
            output.append(",\"ret\":")
            value.writeJson(output, localOrdinals)
        }
        output.append(",\"args\":")
        output.append('[')
        args.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        suspendCall?.let { value ->
            output.append(",\"suspendCall\":")
            output.append(value)
        }
        collectionReceiverView?.let { value ->
            output.append(",\"collectionReceiverView\":")
            value.writeJson(output, localOrdinals)
        }
        companionReceiver?.let { value ->
            output.append(",\"companionReceiver\":")
            TypeNodeJson.writeString(value.toJson(), output)
        }
        sty?.let { value ->
            output.append(",\"sty\":")
            value.writeJson(output, localOrdinals)
        }
        memberVisibility?.let { value ->
            output.append(",\"memberVisibility\":")
            TypeNodeJson.writeString(value, output)
        }
        memberOwnerTypeParams?.let { value ->
            output.append(",\"memberOwnerTypeParams\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        memberMethodTypeParams?.let { value ->
            output.append(",\"memberMethodTypeParams\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        memberSignature?.let { value ->
            output.append(",\"memberSignature\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        memberReturnType?.let { value ->
            output.append(",\"memberReturnType\":")
            value.writeJson(output, localOrdinals)
        }
        output.append('}')
    }
}

sealed interface BirInstanceTarget : BirValue {
    val kind: String
    val ownerType: TypeNode
    val declarationId: String? get() = null
    val nativeMethodKey: String? get() = null
    val overrides: List<BirOverride>? get() = null
    val externalMember: BirExternalMemberBinding? get() = null
    val awaitProtocol: String? get() = null
    val awaitResult: TypeNode? get() = null
    val anySlot: Boolean? get() = null
    data class Kotlin(
        override val ownerType: TypeNode,
        override val declarationId: String,
        override val nativeMethodKey: String? = null,
        override val overrides: List<BirOverride>? = null,
        override val externalMember: BirExternalMemberBinding? = null,
        override val anySlot: Boolean? = null,
    ) : BirInstanceTarget {
        override val kind get() = "kotlin"
        init { validateSelection() }
    }
    data class Native(
        override val ownerType: TypeNode,
        override val nativeMethodKey: String,
        override val overrides: List<BirOverride>? = null,
        override val externalMember: BirExternalMemberBinding? = null,
        override val anySlot: Boolean? = null,
    ) : BirInstanceTarget {
        override val kind get() = "native"
        init { validateSelection() }
    }
    data class Inherited(
        override val ownerType: TypeNode,
        override val overrides: List<BirOverride>,
        override val anySlot: Boolean? = null,
    ) : BirInstanceTarget {
        override val kind get() = "inherited"
        init { validateSelection() }
    }
    data class Await(
        override val ownerType: TypeNode,
        override val awaitProtocol: String,
        override val awaitResult: TypeNode,
        override val overrides: List<BirOverride>? = null,
        override val externalMember: BirExternalMemberBinding? = null,
    ) : BirInstanceTarget {
        override val kind get() = "await"
        init { validateSelection() }
    }
    data class Iterator(
        override val ownerType: TypeNode,
        override val externalMember: BirExternalMemberBinding,
        override val overrides: List<BirOverride>? = null,
    ) : BirInstanceTarget {
        override val kind get() = "iterator"
        init { validateSelection() }
    }
    data class ObjectSlot(
        override val ownerType: TypeNode,
        override val anySlot: Boolean,
        override val overrides: List<BirOverride>? = null,
    ) : BirInstanceTarget {
        override val kind get() = "objectSlot"
        init { validateSelection() }
    }
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"kind\":")
        TypeNodeJson.writeString(kind, output)
        if (hasField) output.append(','); hasField = true; output.append("\"ownerType\":")
        ownerType.writeJson(output, localOrdinals)
        declarationId?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"declarationId\":")
            TypeNodeJson.writeString(value, output)
        }
        nativeMethodKey?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"nativeMethodKey\":")
            TypeNodeJson.writeString(value, output)
        }
        overrides?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"overrides\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        externalMember?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"externalMember\":")
            value.writeJson(output, localOrdinals)
        }
        awaitProtocol?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"awaitProtocol\":")
            TypeNodeJson.writeString(value, output)
        }
        awaitResult?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"awaitResult\":")
            value.writeJson(output, localOrdinals)
        }
        anySlot?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"anySlot\":")
            output.append(value)
        }
        output.append('}')
    }
}

data class BirCallInstance(
    val target: BirInstanceTarget,
    val recv: BirExpression,
    val method: String,
    val args: List<BirExpression>,
    val companionCall: Boolean? = null,
    val virtual: Boolean? = null,
    val prop: String? = null,
    val sig: List<TypeNode>? = null,
    val typeArgs: List<TypeNode>? = null,
    val shapeTypes: List<TypeNode>? = null,
    val argTypes: List<TypeNode>? = null,
    val dynRet: TypeNode? = null,
    val ret: TypeNode? = null,
    val suspendCall: Boolean? = null,
    val superCall: Boolean? = null,
    val companionReceiver: TypeNode? = null,
    val sty: TypeNode? = null,
    val memberVisibility: String? = null,
    val memberOwnerTypeParams: List<TypeParameterDeclaration>? = null,
    val memberMethodTypeParams: List<TypeParameterDeclaration>? = null,
    val memberSignature: List<TypeNode>? = null,
    val memberReturnType: TypeNode? = null,
    val superQualifier: TypeNode? = null
) : BirExpression() {
    val ownerType get() = target.ownerType
    val declarationId get() = target.declarationId
    val nativeMethodKey get() = target.nativeMethodKey
    val overrides get() = target.overrides
    val externalMember get() = target.externalMember
    val awaitProtocol get() = target.awaitProtocol
    val awaitResult get() = target.awaitResult
    val anySlot get() = target.anySlot
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"callInstance\"")
        output.append(",\"target\":")
        target.writeJson(output, localOrdinals)
        companionCall?.let { value ->
            output.append(",\"companionCall\":")
            output.append(value)
        }
        virtual?.let { value ->
            output.append(",\"virtual\":")
            output.append(value)
        }
        output.append(",\"recv\":")
        recv.writeJson(output, localOrdinals)
        output.append(",\"method\":")
        TypeNodeJson.writeString(method, output)
        prop?.let { value ->
            output.append(",\"prop\":")
            TypeNodeJson.writeString(value, output)
        }
        sig?.let { value ->
            output.append(",\"sig\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        typeArgs?.let { value ->
            output.append(",\"typeArgs\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        shapeTypes?.let { value ->
            output.append(",\"shapeTypes\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        argTypes?.let { value ->
            output.append(",\"argTypes\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        dynRet?.let { value ->
            output.append(",\"dynRet\":")
            value.writeJson(output, localOrdinals)
        }
        ret?.let { value ->
            output.append(",\"ret\":")
            value.writeJson(output, localOrdinals)
        }
        output.append(",\"args\":")
        output.append('[')
        args.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        suspendCall?.let { value ->
            output.append(",\"suspendCall\":")
            output.append(value)
        }
        superCall?.let { value ->
            output.append(",\"super\":")
            output.append(value)
        }
        companionReceiver?.let { value ->
            output.append(",\"companionReceiver\":")
            TypeNodeJson.writeString(value.toJson(), output)
        }
        sty?.let { value ->
            output.append(",\"sty\":")
            value.writeJson(output, localOrdinals)
        }
        memberVisibility?.let { value ->
            output.append(",\"memberVisibility\":")
            TypeNodeJson.writeString(value, output)
        }
        memberOwnerTypeParams?.let { value ->
            output.append(",\"memberOwnerTypeParams\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        memberMethodTypeParams?.let { value ->
            output.append(",\"memberMethodTypeParams\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        memberSignature?.let { value ->
            output.append(",\"memberSignature\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        memberReturnType?.let { value ->
            output.append(",\"memberReturnType\":")
            value.writeJson(output, localOrdinals)
        }
        superQualifier?.let { value ->
            output.append(",\"superQualifier\":")
            value.writeJson(output, localOrdinals)
        }
        output.append('}')
    }
}

data class BirIrOperation(
    val op: String,
    val args: List<BirExpression>,
    val sty: TypeNode? = null
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"irOperation\"")
        output.append(",\"op\":")
        TypeNodeJson.writeString(op, output)
        output.append(",\"args\":")
        output.append('[')
        args.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        sty?.let { value ->
            output.append(",\"sty\":")
            value.writeJson(output, localOrdinals)
        }
        output.append('}')
    }
}

data class BirPrimitiveOperation(
    val op: String,
    val ownerType: TypeNode,
    val recv: BirExpression,
    val args: List<BirExpression>,
    val sig: List<TypeNode>,
    val ret: TypeNode,
    val sty: TypeNode? = null
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"primitiveOperation\"")
        output.append(",\"op\":")
        TypeNodeJson.writeString(op, output)
        output.append(",\"ownerType\":")
        ownerType.writeJson(output, localOrdinals)
        output.append(",\"recv\":")
        recv.writeJson(output, localOrdinals)
        output.append(",\"args\":")
        output.append('[')
        args.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        output.append(",\"sig\":")
        output.append('[')
        sig.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        output.append(",\"ret\":")
        ret.writeJson(output, localOrdinals)
        sty?.let { value ->
            output.append(",\"sty\":")
            value.writeJson(output, localOrdinals)
        }
        output.append('}')
    }
}

data class BirFlagsOperation(
    val op: String,
    val ownerType: TypeNode,
    val recv: BirExpression,
    val args: List<BirExpression>,
    val argTypes: List<TypeNode>,
    val ret: TypeNode,
    val sty: TypeNode? = null
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"flagsOperation\"")
        output.append(",\"op\":")
        TypeNodeJson.writeString(op, output)
        output.append(",\"ownerType\":")
        ownerType.writeJson(output, localOrdinals)
        output.append(",\"recv\":")
        recv.writeJson(output, localOrdinals)
        output.append(",\"args\":")
        output.append('[')
        args.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        output.append(",\"argTypes\":")
        output.append('[')
        argTypes.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        output.append(",\"ret\":")
        ret.writeJson(output, localOrdinals)
        sty?.let { value ->
            output.append(",\"sty\":")
            value.writeJson(output, localOrdinals)
        }
        output.append('}')
    }
}

data class BirFunctionInvoke(
    val invokedType: TypeNode,
    val recv: BirExpression,
    val args: List<BirExpression>,
    val sty: TypeNode? = null
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"functionInvoke\"")
        output.append(",\"invokedType\":")
        invokedType.writeJson(output, localOrdinals)
        output.append(",\"recv\":")
        recv.writeJson(output, localOrdinals)
        output.append(",\"args\":")
        output.append('[')
        args.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        sty?.let { value ->
            output.append(",\"sty\":")
            value.writeJson(output, localOrdinals)
        }
        output.append('}')
    }
}

data class BirCallLocal(
    val id: String,
    val args: List<BirExpression>,
    val sig: List<TypeNode>? = null,
    val typeArgs: List<TypeNode>? = null,
    val ret: TypeNode? = null,
    val sty: TypeNode? = null,
    val suspendCall: Boolean? = null
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"callLocal\"")
        output.append(",\"id\":")
        TypeNodeJson.writeString(id, output)
        sig?.let { value ->
            output.append(",\"sig\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        output.append(",\"args\":")
        output.append('[')
        args.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        typeArgs?.let { value ->
            output.append(",\"typeArgs\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        ret?.let { value ->
            output.append(",\"ret\":")
            value.writeJson(output, localOrdinals)
        }
        sty?.let { value ->
            output.append(",\"sty\":")
            value.writeJson(output, localOrdinals)
        }
        suspendCall?.let { value ->
            output.append(",\"suspendCall\":")
            output.append(value)
        }
        output.append('}')
    }
}

data class BirFieldGet(
    val ownerType: TypeNode,
    val recv: BirExpression,
    val name: String,
    val companionCall: Boolean? = null,
    val sourceFieldId: String? = null,
    val outer: Boolean? = null,
    val generatedEqualsFieldRead: Boolean? = null,
    val ret: TypeNode? = null,
    val sty: TypeNode? = null,
    val memberVisibility: String? = null,
    val memberOwnerTypeParams: List<TypeParameterDeclaration>? = null,
    val memberType: TypeNode? = null,
    val nativeFieldKey: String? = null
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"field\"")
        companionCall?.let { value ->
            output.append(",\"companionCall\":")
            output.append(value)
        }
        output.append(",\"ownerType\":")
        ownerType.writeJson(output, localOrdinals)
        output.append(",\"recv\":")
        recv.writeJson(output, localOrdinals)
        output.append(",\"name\":")
        TypeNodeJson.writeString(name, output)
        sourceFieldId?.let { value ->
            output.append(",\"sourceFieldId\":")
            TypeNodeJson.writeString(value, output)
        }
        outer?.let { value ->
            output.append(",\"outer\":")
            output.append(value)
        }
        generatedEqualsFieldRead?.let { value ->
            output.append(",\"generatedEqualsFieldRead\":")
            output.append(value)
        }
        ret?.let { value ->
            output.append(",\"ret\":")
            value.writeJson(output, localOrdinals)
        }
        sty?.let { value ->
            output.append(",\"sty\":")
            value.writeJson(output, localOrdinals)
        }
        memberVisibility?.let { value ->
            output.append(",\"memberVisibility\":")
            TypeNodeJson.writeString(value, output)
        }
        memberOwnerTypeParams?.let { value ->
            output.append(",\"memberOwnerTypeParams\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        memberType?.let { value ->
            output.append(",\"memberType\":")
            value.writeJson(output, localOrdinals)
        }
        nativeFieldKey?.let { value ->
            output.append(",\"nativeFieldKey\":")
            TypeNodeJson.writeString(value, output)
        }
        output.append('}')
    }
}

data class BirStaticFieldGet(
    val ownerType: TypeNode,
    val companionCall: Boolean? = null,
    val ret: TypeNode? = null,
    val name: String? = null,
    val companionReceiver: TypeNode? = null,
    val sty: TypeNode? = null,
    val sourceFieldId: String? = null,
    val objectValue: Boolean? = null,
    val memberVisibility: String? = null,
    val memberOwnerTypeParams: List<TypeParameterDeclaration>? = null,
    val memberType: TypeNode? = null,
    val nativeFieldKey: String? = null
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"staticField\"")
        companionCall?.let { value ->
            output.append(",\"companionCall\":")
            output.append(value)
        }
        ret?.let { value ->
            output.append(",\"ret\":")
            value.writeJson(output, localOrdinals)
        }
        output.append(",\"ownerType\":")
        ownerType.writeJson(output, localOrdinals)
        name?.let { value ->
            output.append(",\"name\":")
            TypeNodeJson.writeString(value, output)
        }
        companionReceiver?.let { value ->
            output.append(",\"companionReceiver\":")
            TypeNodeJson.writeString(value.toJson(), output)
        }
        sty?.let { value ->
            output.append(",\"sty\":")
            value.writeJson(output, localOrdinals)
        }
        sourceFieldId?.let { value ->
            output.append(",\"sourceFieldId\":")
            TypeNodeJson.writeString(value, output)
        }
        objectValue?.let { value ->
            output.append(",\"objectValue\":")
            output.append(value)
        }
        memberVisibility?.let { value ->
            output.append(",\"memberVisibility\":")
            TypeNodeJson.writeString(value, output)
        }
        memberOwnerTypeParams?.let { value ->
            output.append(",\"memberOwnerTypeParams\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        memberType?.let { value ->
            output.append(",\"memberType\":")
            value.writeJson(output, localOrdinals)
        }
        nativeFieldKey?.let { value ->
            output.append(",\"nativeFieldKey\":")
            TypeNodeJson.writeString(value, output)
        }
        output.append('}')
    }
}

data class BirFieldSetExpression(
    val ownerType: TypeNode,
    val recv: BirExpression,
    val name: String,
    val value: BirExpression,
    val companionCall: Boolean? = null,
    val outer: Boolean? = null,
    val sourceFieldId: String? = null,
    val memberVisibility: String? = null,
    val memberOwnerTypeParams: List<TypeParameterDeclaration>? = null,
    val memberType: TypeNode? = null,
    val nativeFieldKey: String? = null
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"setFieldExpr\"")
        companionCall?.let { value ->
            output.append(",\"companionCall\":")
            output.append(value)
        }
        output.append(",\"ownerType\":")
        ownerType.writeJson(output, localOrdinals)
        output.append(",\"recv\":")
        recv.writeJson(output, localOrdinals)
        output.append(",\"name\":")
        TypeNodeJson.writeString(name, output)
        output.append(",\"value\":")
        value.writeJson(output, localOrdinals)
        outer?.let { value ->
            output.append(",\"outer\":")
            output.append(value)
        }
        sourceFieldId?.let { value ->
            output.append(",\"sourceFieldId\":")
            TypeNodeJson.writeString(value, output)
        }
        memberVisibility?.let { value ->
            output.append(",\"memberVisibility\":")
            TypeNodeJson.writeString(value, output)
        }
        memberOwnerTypeParams?.let { value ->
            output.append(",\"memberOwnerTypeParams\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        memberType?.let { value ->
            output.append(",\"memberType\":")
            value.writeJson(output, localOrdinals)
        }
        nativeFieldKey?.let { value ->
            output.append(",\"nativeFieldKey\":")
            TypeNodeJson.writeString(value, output)
        }
        output.append('}')
    }
}

data class BirStaticFieldSet(
    val ownerType: TypeNode,
    val name: String,
    val value: BirExpression,
    val companionCall: Boolean? = null,
    val companionReceiver: TypeNode? = null,
    val sourceFieldId: String? = null,
    val memberVisibility: String? = null,
    val memberOwnerTypeParams: List<TypeParameterDeclaration>? = null,
    val memberType: TypeNode? = null,
    val nativeFieldKey: String? = null
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"staticFieldSet\"")
        companionCall?.let { value ->
            output.append(",\"companionCall\":")
            output.append(value)
        }
        output.append(",\"ownerType\":")
        ownerType.writeJson(output, localOrdinals)
        output.append(",\"name\":")
        TypeNodeJson.writeString(name, output)
        output.append(",\"value\":")
        value.writeJson(output, localOrdinals)
        companionReceiver?.let { value ->
            output.append(",\"companionReceiver\":")
            TypeNodeJson.writeString(value.toJson(), output)
        }
        sourceFieldId?.let { value ->
            output.append(",\"sourceFieldId\":")
            TypeNodeJson.writeString(value, output)
        }
        memberVisibility?.let { value ->
            output.append(",\"memberVisibility\":")
            TypeNodeJson.writeString(value, output)
        }
        memberOwnerTypeParams?.let { value ->
            output.append(",\"memberOwnerTypeParams\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        memberType?.let { value ->
            output.append(",\"memberType\":")
            value.writeJson(output, localOrdinals)
        }
        nativeFieldKey?.let { value ->
            output.append(",\"nativeFieldKey\":")
            TypeNodeJson.writeString(value, output)
        }
        output.append('}')
    }
}

data class BirLateinitGet(
    val ownerType: TypeNode,
    val name: String,
    val static: Boolean? = null,
    val recv: BirExpression? = null,
    val companionReceiver: TypeNode? = null,
    val sty: TypeNode? = null,
    val sourceFieldId: String? = null,
    val memberVisibility: String? = null,
    val memberOwnerTypeParams: List<TypeParameterDeclaration>? = null,
    val memberType: TypeNode? = null
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"lateinitGet\"")
        output.append(",\"ownerType\":")
        ownerType.writeJson(output, localOrdinals)
        static?.let { value ->
            output.append(",\"static\":")
            output.append(value)
        }
        recv?.let { value ->
            output.append(",\"recv\":")
            value.writeJson(output, localOrdinals)
        }
        output.append(",\"name\":")
        TypeNodeJson.writeString(name, output)
        companionReceiver?.let { value ->
            output.append(",\"companionReceiver\":")
            TypeNodeJson.writeString(value.toJson(), output)
        }
        sty?.let { value ->
            output.append(",\"sty\":")
            value.writeJson(output, localOrdinals)
        }
        sourceFieldId?.let { value ->
            output.append(",\"sourceFieldId\":")
            TypeNodeJson.writeString(value, output)
        }
        memberVisibility?.let { value ->
            output.append(",\"memberVisibility\":")
            TypeNodeJson.writeString(value, output)
        }
        memberOwnerTypeParams?.let { value ->
            output.append(",\"memberOwnerTypeParams\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        memberType?.let { value ->
            output.append(",\"memberType\":")
            value.writeJson(output, localOrdinals)
        }
        output.append('}')
    }
}

data class BirLateinitIsInitialized(
    val lateinitDeclarationId: String,
    val ownerType: TypeNode? = null,
    val recv: BirExpression? = null
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"lateinitIsInitialized\"")
        output.append(",\"lateinitDeclarationId\":")
        TypeNodeJson.writeString(lateinitDeclarationId, output)
        ownerType?.let { value ->
            output.append(",\"ownerType\":")
            value.writeJson(output, localOrdinals)
        }
        recv?.let { value ->
            output.append(",\"recv\":")
            value.writeJson(output, localOrdinals)
        }
        output.append('}')
    }
}

data class BirModifiers(
    val isInline: Boolean? = null,
    val isInfix: Boolean? = null,
    val isOperator: Boolean? = null,
    val isTailrec: Boolean? = null,
    val isExternal: Boolean? = null,
    val isExtension: Boolean? = null,
    val isOverride: Boolean? = null,
    val isAbstract: Boolean? = null,
    val isOpen: Boolean? = null,
    val isSuspend: Boolean? = null,
    val isInlineOnly: Boolean? = null,
    val isVararg: Boolean? = null,
    val isNoinline: Boolean? = null,
    val isCrossinline: Boolean? = null,
    val isContext: Boolean? = null,
    val isExtensionReceiver: Boolean? = null,
    val isAnnotation: Boolean? = null,
    val isFun: Boolean? = null,
    val isSealed: Boolean? = null,
    val isValue: Boolean? = null,
    val isObject: Boolean? = null,
    val isInner: Boolean? = null,
    val isData: Boolean? = null
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        isInline?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"inline\":")
            output.append(value)
        }
        isInfix?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"infix\":")
            output.append(value)
        }
        isOperator?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"operator\":")
            output.append(value)
        }
        isTailrec?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"tailrec\":")
            output.append(value)
        }
        isExternal?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"external\":")
            output.append(value)
        }
        isExtension?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"ext\":")
            output.append(value)
        }
        isOverride?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"override\":")
            output.append(value)
        }
        isAbstract?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"abstract\":")
            output.append(value)
        }
        isOpen?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"open\":")
            output.append(value)
        }
        isSuspend?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"suspend\":")
            output.append(value)
        }
        isInlineOnly?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"inlineOnly\":")
            output.append(value)
        }
        isVararg?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"vararg\":")
            output.append(value)
        }
        isNoinline?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"noinline\":")
            output.append(value)
        }
        isCrossinline?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"crossinline\":")
            output.append(value)
        }
        isContext?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"context\":")
            output.append(value)
        }
        isExtensionReceiver?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"extensionReceiver\":")
            output.append(value)
        }
        isAnnotation?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"annotation\":")
            output.append(value)
        }
        isFun?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"fun\":")
            output.append(value)
        }
        isSealed?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"sealed\":")
            output.append(value)
        }
        isValue?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"value\":")
            output.append(value)
        }
        isObject?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"object\":")
            output.append(value)
        }
        isInner?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"inner\":")
            output.append(value)
        }
        isData?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"data\":")
            output.append(value)
        }
        output.append('}')
    }
}

data class BirDefaultBody(
    val index: Int,
    val body: BirExpression,
    val declarationOwned: Boolean? = null
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"index\":")
        output.append(index)
        if (hasField) output.append(','); hasField = true; output.append("\"body\":")
        body.writeJson(output, localOrdinals)
        declarationOwned?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"declarationOwned\":")
            output.append(value)
        }
        output.append('}')
    }
}

data class BirAttributeNamedArgument(
    val kind: String,
    val name: String,
    val type: TypeNode,
    val value: BirExpression
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"kind\":")
        TypeNodeJson.writeString(kind, output)
        if (hasField) output.append(','); hasField = true; output.append("\"name\":")
        TypeNodeJson.writeString(name, output)
        if (hasField) output.append(','); hasField = true; output.append("\"type\":")
        type.writeJson(output, localOrdinals)
        if (hasField) output.append(','); hasField = true; output.append("\"value\":")
        value.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirAttribute(
    val attr: TypeNode,
    val argTypes: List<TypeNode>,
    val args: List<BirExpression>,
    val attrClr: Boolean? = null,
    val namedArgs: List<BirAttributeNamedArgument>? = null,
    val constructorDeclarationId: String? = null,
    val constructorNativeKey: String? = null
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"attr\":")
        attr.writeJson(output, localOrdinals)
        attrClr?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"attrClr\":")
            output.append(value)
        }
        if (hasField) output.append(','); hasField = true; output.append("\"argTypes\":")
        output.append('[')
        argTypes.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        if (hasField) output.append(','); hasField = true; output.append("\"args\":")
        output.append('[')
        args.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        namedArgs?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"namedArgs\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        constructorDeclarationId?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"constructorDeclarationId\":")
            TypeNodeJson.writeString(value, output)
        }
        constructorNativeKey?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"constructorNativeKey\":")
            TypeNodeJson.writeString(value, output)
        }
        output.append('}')
    }
}

data class BirParameter(
    val name: String,
    val binding: BirLocalBinding,
    val type: TypeNode,
    val outer: Boolean? = null,
    val mods: BirModifiers? = null,
    val defaultValue: BirExpression? = null,
    val defaultBir: BirDefaultBody? = null,
    val ctxFnType: Int? = null,
    val sharedCellType: TypeNode? = null,
    val attrs: List<BirAttribute>? = null
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"name\":")
        TypeNodeJson.writeString(name, output)
        if (hasField) output.append(','); hasField = true; output.append("\"binding\":")
        output.append(localOrdinals.ordinal(binding))
        if (hasField) output.append(','); hasField = true; output.append("\"type\":")
        type.writeJson(output, localOrdinals)
        outer?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"outer\":")
            output.append(value)
        }
        mods?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"mods\":")
            value.writeJson(output, localOrdinals)
        }
        defaultValue?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"default\":")
            value.writeJson(output, localOrdinals)
        }
        defaultBir?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"defaultBir\":")
            value.writeJson(output, localOrdinals)
        }
        ctxFnType?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"ctxFnType\":")
            output.append(value)
        }
        sharedCellType?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"sharedCellType\":")
            value.writeJson(output, localOrdinals)
        }
        attrs?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"attrs\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        output.append('}')
    }
}

data class BirDefaultCarrier(
    val expr: BirExpression,
    val lifted: List<BirFunctionDeclaration>
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"defaultCarrier\"")
        output.append(",\"expr\":")
        expr.writeJson(output, localOrdinals)
        output.append(",\"lifted\":")
        output.append('[')
        lifted.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        output.append('}')
    }
}

data class BirLocalFunction(
    val id: String,
    val decl: BirFunctionDeclaration,
    val binders: List<BirLexicalBinder>? = null
) : BirStatement() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"localFun\"")
        output.append(",\"id\":")
        TypeNodeJson.writeString(id, output)
        output.append(",\"decl\":")
        decl.writeJson(output, localOrdinals)
        binders?.let { value ->
            output.append(",\"binders\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        output.append('}')
    }
}

data class BirInheritedImplementation(
    val owner: TypeNode,
    val member: String,
    val kind: String,
    val arity: Int,
    val typeParams: List<TypeParameterDeclaration>,
    val sig: List<TypeNode>? = null,
    val declarationId: String? = null,
    val nativeMethodKey: String? = null,
    val awaitProtocol: String? = null,
    val awaitResult: TypeNode? = null,
    val nativeEvent: BirNativeEventBinding? = null
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"owner\":")
        owner.writeJson(output, localOrdinals)
        if (hasField) output.append(','); hasField = true; output.append("\"member\":")
        TypeNodeJson.writeString(member, output)
        if (hasField) output.append(','); hasField = true; output.append("\"kind\":")
        TypeNodeJson.writeString(kind, output)
        if (hasField) output.append(','); hasField = true; output.append("\"arity\":")
        output.append(arity)
        if (hasField) output.append(','); hasField = true; output.append("\"typeParams\":")
        output.append('[')
        typeParams.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        sig?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"sig\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        declarationId?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"declarationId\":")
            TypeNodeJson.writeString(value, output)
        }
        nativeMethodKey?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"nativeMethodKey\":")
            TypeNodeJson.writeString(value, output)
        }
        awaitProtocol?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"awaitProtocol\":")
            TypeNodeJson.writeString(value, output)
        }
        awaitResult?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"awaitResult\":")
            value.writeJson(output, localOrdinals)
        }
        nativeEvent?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"nativeEvent\":")
            value.writeJson(output, localOrdinals)
        }
        output.append('}')
    }
}

data class BirDeclarationPosition(
    val f: String,
    val l: Int? = null,
    val c: Int? = null
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"f\":")
        TypeNodeJson.writeString(f, output)
        l?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"l\":")
            output.append(value)
        }
        c?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"c\":")
            output.append(value)
        }
        output.append('}')
    }
}

data class BirFunctionDeclaration(
    val params: List<BirParameter>,
    val ret: TypeNode,
    val body: List<BirStatement>,
    val name: String? = null,
    val sourceName: String? = null,
    val isStatic: Boolean? = null,
    val isOverride: Boolean? = null,
    val isVirtual: Boolean? = null,
    val generated: Boolean? = null,
    val typeParams: List<TypeParameterDeclaration>? = null,
    val semanticOwner: String? = null,
    val declarationId: String? = null,
    val mods: BirModifiers? = null,
    val suspendRet: TypeNode? = null,
    val overrides: List<BirOverride>? = null,
    val explicitClrName: String? = null,
    val kotlinStatic: Boolean? = null,
    val isAbstract: Boolean? = null,
    val objectOverride: Boolean? = null,
    val vis: String? = null,
    val companionReceiver: TypeNode? = null,
    val companionMemberKind: String? = null,
    val companionSourceName: String? = null,
    val retCtxFnType: Int? = null,
    val attrs: List<BirAttribute>? = null,
    val pos: BirDeclarationPosition? = null,
    val propertyName: String? = null,
    val propertyAccessor: String? = null,
    val propertyAssociation: String? = null,
    val entryPoint: Boolean? = null,
    val inheritedEventGetter: BirInheritedEventGetter? = null,
    val fakeOverride: Boolean? = null,
    val inheritedImplementation: BirInheritedImplementation? = null,
    val syntheticTypeArgs: List<TypeNode>? = null,
    val payloadLift: Boolean? = null,
    val versionOverload: String? = null,
    val collectionReceiverView: Boolean? = null,
    val stdlibFactory: String? = null,
    val compilerSuppliedBody: Boolean? = null
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        name?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"name\":")
            TypeNodeJson.writeString(value, output)
        }
        sourceName?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"sourceName\":")
            TypeNodeJson.writeString(value, output)
        }
        isStatic?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"static\":")
            output.append(value)
        }
        isOverride?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"override\":")
            output.append(value)
        }
        isVirtual?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"virtual\":")
            output.append(value)
        }
        generated?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"generated\":")
            output.append(value)
        }
        if (hasField) output.append(','); hasField = true; output.append("\"params\":")
        output.append('[')
        params.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        if (hasField) output.append(','); hasField = true; output.append("\"ret\":")
        ret.writeJson(output, localOrdinals)
        if (hasField) output.append(','); hasField = true; output.append("\"body\":")
        output.append('[')
        body.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        typeParams?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"typeParams\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        semanticOwner?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"semanticOwner\":")
            TypeNodeJson.writeString(value, output)
        }
        declarationId?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"declarationId\":")
            TypeNodeJson.writeString(value, output)
        }
        mods?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"mods\":")
            value.writeJson(output, localOrdinals)
        }
        suspendRet?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"suspendRet\":")
            value.writeJson(output, localOrdinals)
        }
        overrides?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"overrides\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        explicitClrName?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"explicitClrName\":")
            TypeNodeJson.writeString(value, output)
        }
        kotlinStatic?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"kotlinStatic\":")
            output.append(value)
        }
        isAbstract?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"abstract\":")
            output.append(value)
        }
        objectOverride?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"objectOverride\":")
            output.append(value)
        }
        vis?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"vis\":")
            TypeNodeJson.writeString(value, output)
        }
        companionReceiver?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"companionReceiver\":")
            TypeNodeJson.writeString(value.toJson(), output)
        }
        companionMemberKind?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"companionMemberKind\":")
            TypeNodeJson.writeString(value, output)
        }
        companionSourceName?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"companionSourceName\":")
            TypeNodeJson.writeString(value, output)
        }
        retCtxFnType?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"retCtxFnType\":")
            output.append(value)
        }
        attrs?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"attrs\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        pos?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"pos\":")
            value.writeJson(output, localOrdinals)
        }
        propertyName?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"propertyName\":")
            TypeNodeJson.writeString(value, output)
        }
        propertyAccessor?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"propertyAccessor\":")
            TypeNodeJson.writeString(value, output)
        }
        propertyAssociation?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"propertyAssociation\":")
            TypeNodeJson.writeString(value, output)
        }
        entryPoint?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"entryPoint\":")
            output.append(value)
        }
        inheritedEventGetter?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"inheritedEventGetter\":")
            value.writeJson(output, localOrdinals)
        }
        fakeOverride?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"fakeOverride\":")
            output.append(value)
        }
        inheritedImplementation?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"inheritedImplementation\":")
            value.writeJson(output, localOrdinals)
        }
        syntheticTypeArgs?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"_syntheticTypeArgs\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        payloadLift?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"payloadLift\":")
            output.append(value)
        }
        versionOverload?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"versionOverload\":")
            TypeNodeJson.writeString(value, output)
        }
        collectionReceiverView?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"collectionReceiverView\":")
            output.append(value)
        }
        stdlibFactory?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"stdlibFactory\":")
            TypeNodeJson.writeString(value, output)
        }
        compilerSuppliedBody?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"compilerSuppliedBody\":")
            output.append(value)
        }
        output.append('}')
    }
}

data class BirConstructor(
    val params: List<BirParameter>,
    val baseArgs: List<BirExpression>?,
    val body: List<BirStatement>,
    val delegationSig: List<TypeNode>? = null,
    val thisArgs: BirField<List<BirExpression>> = BirField.Absent,
    val delegationBindings: List<BirCallBinding>? = null,
    val delegationOuterSlot: Int? = null,
    val delegationDeclarationId: String? = null,
    val delegationNativeKey: String? = null,
    val declarationId: String? = null,
    val declarationSourceName: String? = null,
    val vis: String? = null,
    val attrs: List<BirAttribute>? = null,
    val primary: Boolean? = null,
    val versionOverload: String? = null,
    val preStmts: List<BirStatement>? = null
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"params\":")
        output.append('[')
        params.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        if (hasField) output.append(','); hasField = true; output.append("\"baseArgs\":")
        if (baseArgs == null) output.append("null")
        else {
            output.append('[')
            baseArgs.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        delegationSig?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"delegationSig\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        when (val present = thisArgs) {
            BirField.Absent -> {}
            BirField.Null -> {
                if (hasField) output.append(','); hasField = true; output.append("\"thisArgs\":")
                output.append("null")
            }
            is BirField.Value -> {
                if (hasField) output.append(','); hasField = true; output.append("\"thisArgs\":")
                output.append('[')
                present.value.forEachIndexed { index0, item0 ->
                    if (index0 > 0) output.append(',')
                    item0.writeJson(output, localOrdinals)
                }
                output.append(']')
            }
        }
        delegationBindings?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"delegationBindings\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        delegationOuterSlot?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"delegationOuterSlot\":")
            output.append(value)
        }
        delegationDeclarationId?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"delegationDeclarationId\":")
            TypeNodeJson.writeString(value, output)
        }
        delegationNativeKey?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"delegationNativeKey\":")
            TypeNodeJson.writeString(value, output)
        }
        declarationId?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"declarationId\":")
            TypeNodeJson.writeString(value, output)
        }
        declarationSourceName?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"declarationSourceName\":")
            TypeNodeJson.writeString(value, output)
        }
        vis?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"vis\":")
            TypeNodeJson.writeString(value, output)
        }
        attrs?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"attrs\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        if (hasField) output.append(','); hasField = true; output.append("\"body\":")
        output.append('[')
        body.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        primary?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"primary\":")
            output.append(value)
        }
        versionOverload?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"versionOverload\":")
            TypeNodeJson.writeString(value, output)
        }
        preStmts?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"preStmts\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        output.append('}')
    }
}

data class BirFieldDeclaration(
    val name: String,
    val type: TypeNode,
    val isStatic: Boolean? = null,
    val declarationId: String? = null,
    val sourceFieldId: String? = null,
    val objectSingleton: Boolean? = null,
    val init: BirField<BirExpression> = BirField.Absent,
    val vis: String? = null,
    val readOnly: Boolean? = null,
    val initOnly: Boolean? = null,
    val isConst: Boolean? = null,
    val kotlinStatic: Boolean? = null,
    val outer: Boolean? = null,
    val isLateinit: Boolean? = null,
    val lateinitDeclarationId: String? = null,
    val isVolatile: Boolean? = null,
    val attrs: List<BirAttribute>? = null,
    val companionReceiver: TypeNode? = null,
    val companionMemberKind: String? = null,
    val companionSourceName: String? = null,
    val propertyAssociation: String? = null,
    val companionPropertyMutable: Boolean? = null,
    val companionStorageReadOnly: Boolean? = null,
    val companionSetterVisibility: String? = null,
    val companionGetterExplicitClrName: String? = null,
    val companionSetterExplicitClrName: String? = null,
    val companionGetterDeclarationId: String? = null,
    val companionSetterDeclarationId: String? = null,
    val companionPropertyAttrs: List<BirAttribute>? = null,
    val annotationBackingGetter: String? = null,
    val annotationBackingRole: String? = null,
    val ctxFnType: Int? = null,
    val executableFieldId: String? = null,
    val valueClassStorage: String? = null
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"name\":")
        TypeNodeJson.writeString(name, output)
        if (hasField) output.append(','); hasField = true; output.append("\"type\":")
        type.writeJson(output, localOrdinals)
        isStatic?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"static\":")
            output.append(value)
        }
        declarationId?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"declarationId\":")
            TypeNodeJson.writeString(value, output)
        }
        sourceFieldId?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"sourceFieldId\":")
            TypeNodeJson.writeString(value, output)
        }
        objectSingleton?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"objectSingleton\":")
            output.append(value)
        }
        when (val present = init) {
            BirField.Absent -> {}
            BirField.Null -> {
                if (hasField) output.append(','); hasField = true; output.append("\"init\":")
                output.append("null")
            }
            is BirField.Value -> {
                if (hasField) output.append(','); hasField = true; output.append("\"init\":")
                present.value.writeJson(output, localOrdinals)
            }
        }
        vis?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"vis\":")
            TypeNodeJson.writeString(value, output)
        }
        readOnly?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"readOnly\":")
            output.append(value)
        }
        initOnly?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"initOnly\":")
            output.append(value)
        }
        isConst?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"const\":")
            output.append(value)
        }
        kotlinStatic?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"kotlinStatic\":")
            output.append(value)
        }
        outer?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"outer\":")
            output.append(value)
        }
        isLateinit?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"lateinit\":")
            output.append(value)
        }
        lateinitDeclarationId?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"lateinitDeclarationId\":")
            TypeNodeJson.writeString(value, output)
        }
        isVolatile?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"volatile\":")
            output.append(value)
        }
        attrs?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"attrs\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        companionReceiver?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"companionReceiver\":")
            TypeNodeJson.writeString(value.toJson(), output)
        }
        companionMemberKind?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"companionMemberKind\":")
            TypeNodeJson.writeString(value, output)
        }
        companionSourceName?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"companionSourceName\":")
            TypeNodeJson.writeString(value, output)
        }
        propertyAssociation?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"propertyAssociation\":")
            TypeNodeJson.writeString(value, output)
        }
        companionPropertyMutable?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"companionPropertyMutable\":")
            output.append(value)
        }
        companionStorageReadOnly?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"companionStorageReadOnly\":")
            output.append(value)
        }
        companionSetterVisibility?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"companionSetterVisibility\":")
            TypeNodeJson.writeString(value, output)
        }
        companionGetterExplicitClrName?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"companionGetterExplicitClrName\":")
            TypeNodeJson.writeString(value, output)
        }
        companionSetterExplicitClrName?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"companionSetterExplicitClrName\":")
            TypeNodeJson.writeString(value, output)
        }
        companionGetterDeclarationId?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"companionGetterDeclarationId\":")
            TypeNodeJson.writeString(value, output)
        }
        companionSetterDeclarationId?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"companionSetterDeclarationId\":")
            TypeNodeJson.writeString(value, output)
        }
        companionPropertyAttrs?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"companionPropertyAttrs\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        annotationBackingGetter?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"annotationBackingGetter\":")
            TypeNodeJson.writeString(value, output)
        }
        annotationBackingRole?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"annotationBackingRole\":")
            TypeNodeJson.writeString(value, output)
        }
        ctxFnType?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"ctxFnType\":")
            output.append(value)
        }
        executableFieldId?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"executableFieldId\":")
            TypeNodeJson.writeString(value, output)
        }
        valueClassStorage?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"valueClassStorage\":")
            TypeNodeJson.writeString(value, output)
        }
        output.append('}')
    }
}

data class BirRefTypeDeclaration(
    val name: String,
    val elem: TypeNode,
    val typeParams: List<TypeParameterDeclaration>,
    val sourceFieldId: String? = null
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"name\":")
        TypeNodeJson.writeString(name, output)
        if (hasField) output.append(','); hasField = true; output.append("\"elem\":")
        elem.writeJson(output, localOrdinals)
        if (hasField) output.append(','); hasField = true; output.append("\"typeParams\":")
        output.append('[')
        typeParams.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        sourceFieldId?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"sourceFieldId\":")
            TypeNodeJson.writeString(value, output)
        }
        output.append('}')
    }
}

data class BirPropertyDeclaration(
    val name: String,
    val type: TypeNode,
    val kotlinAccessors: List<String>,
    val propertyAssociation: String,
    val kotlinStatic: Boolean? = null,
    val overrides: List<BirOverride>? = null,
    val attrs: List<BirAttribute>? = null
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"name\":")
        TypeNodeJson.writeString(name, output)
        if (hasField) output.append(','); hasField = true; output.append("\"type\":")
        type.writeJson(output, localOrdinals)
        if (hasField) output.append(','); hasField = true; output.append("\"kotlinAccessors\":")
        output.append('[')
        kotlinAccessors.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            TypeNodeJson.writeString(item0, output)
        }
        output.append(']')
        if (hasField) output.append(','); hasField = true; output.append("\"propertyAssociation\":")
        TypeNodeJson.writeString(propertyAssociation, output)
        kotlinStatic?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"kotlinStatic\":")
            output.append(value)
        }
        overrides?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"overrides\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        attrs?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"attrs\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        output.append('}')
    }
}

data class BirInterfaceDefinition(
    val name: String,
    val base: TypeNode?,
    val interfaces: List<TypeNode>,
    val fields: List<BirFieldDeclaration>,
    val ctors: List<BirConstructor>,
    val methods: List<BirFunctionDeclaration>,
    val properties: List<BirPropertyDeclaration>,
    val attrs: List<BirAttribute>,
    val semanticOwner: String? = null,
    val vis: String? = null,
    val mods: BirModifiers? = null,
    val typeParams: List<TypeParameterDeclaration>? = null,
    val definitionKey: String? = null,
    val stdlibType: String? = null
) : BirTypeDeclaration {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"name\":")
        TypeNodeJson.writeString(name, output)
        if (hasField) output.append(','); hasField = true; output.append("\"kind\":")
        output.append("\"interface\"")
        semanticOwner?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"semanticOwner\":")
            TypeNodeJson.writeString(value, output)
        }
        vis?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"vis\":")
            TypeNodeJson.writeString(value, output)
        }
        mods?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"mods\":")
            value.writeJson(output, localOrdinals)
        }
        typeParams?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"typeParams\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        if (hasField) output.append(','); hasField = true; output.append("\"base\":")
        if (base == null) output.append("null")
        else {
            base.writeJson(output, localOrdinals)
        }
        if (hasField) output.append(','); hasField = true; output.append("\"interfaces\":")
        output.append('[')
        interfaces.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        if (hasField) output.append(','); hasField = true; output.append("\"fields\":")
        output.append('[')
        fields.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        if (hasField) output.append(','); hasField = true; output.append("\"ctors\":")
        output.append('[')
        ctors.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        if (hasField) output.append(','); hasField = true; output.append("\"methods\":")
        output.append('[')
        methods.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        if (hasField) output.append(','); hasField = true; output.append("\"properties\":")
        output.append('[')
        properties.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        if (hasField) output.append(','); hasField = true; output.append("\"attrs\":")
        output.append('[')
        attrs.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        definitionKey?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"definitionKey\":")
            TypeNodeJson.writeString(value, output)
        }
        stdlibType?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"stdlibType\":")
            TypeNodeJson.writeString(value, output)
        }
        output.append('}')
    }
}

data class BirEnumEntryDeclaration(
    val name: String,
    val ordinal: Int,
    val value: String? = null,
    val attrs: List<BirAttribute>? = null
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"name\":")
        TypeNodeJson.writeString(name, output)
        if (hasField) output.append(','); hasField = true; output.append("\"ordinal\":")
        output.append(ordinal)
        value?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"value\":")
            TypeNodeJson.writeString(value, output)
        }
        attrs?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"attrs\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        output.append('}')
    }
}

data class BirClrEnumDeclaration(
    val underlying: TypeNode
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"underlying\":")
        underlying.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirEnumDefinition(
    val name: String,
    val entries: List<BirEnumEntryDeclaration>,
    val attrs: List<BirAttribute>,
    val semanticOwner: String? = null,
    val vis: String? = null,
    val clrEnum: BirClrEnumDeclaration? = null,
    val pos: BirDeclarationPosition? = null,
    val definitionKey: String? = null
) : BirTypeDeclaration {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"name\":")
        TypeNodeJson.writeString(name, output)
        if (hasField) output.append(','); hasField = true; output.append("\"kind\":")
        output.append("\"enum\"")
        semanticOwner?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"semanticOwner\":")
            TypeNodeJson.writeString(value, output)
        }
        vis?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"vis\":")
            TypeNodeJson.writeString(value, output)
        }
        clrEnum?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"clrEnum\":")
            value.writeJson(output, localOrdinals)
        }
        if (hasField) output.append(','); hasField = true; output.append("\"entries\":")
        output.append('[')
        entries.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        if (hasField) output.append(','); hasField = true; output.append("\"attrs\":")
        output.append('[')
        attrs.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        pos?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"pos\":")
            value.writeJson(output, localOrdinals)
        }
        definitionKey?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"definitionKey\":")
            TypeNodeJson.writeString(value, output)
        }
        output.append('}')
    }
}

data class BirClassDefinition(
    val name: String,
    val base: TypeNode?,
    val interfaces: List<TypeNode>,
    val fields: List<BirFieldDeclaration>,
    val ctors: List<BirConstructor>,
    val methods: List<BirFunctionDeclaration>,
    val generated: Boolean? = null,
    val localClassifierName: String? = null,
    val companionCaptureOwner: TypeNode? = null,
    val typeParams: List<TypeParameterDeclaration>? = null,
    val semanticOwner: String? = null,
    val isAbstract: Boolean? = null,
    val vis: String? = null,
    val mods: BirModifiers? = null,
    val properties: List<BirPropertyDeclaration>? = null,
    val attrs: List<BirAttribute>? = null,
    val pos: BirDeclarationPosition? = null,
    val staticSemanticOwner: String? = null,
    val outerTypeParamCount: Int? = null,
    val outerTypeParamOffset: Int? = null,
    val kotlinCompanion: BirKotlinCompanion? = null,
    val inheritedDefaultAccessors: List<BirInheritedDefaultAccessor>? = null,
    val inheritedDefaultMethods: List<BirInheritedDefaultMethod>? = null,
    val inheritedClassMethods: List<BirInheritedClassMethod>? = null,
    val iteratorImplementation: BirInheritedImplementation? = null,
    val clrEvents: List<BirClrEventBacking>? = null,
    val clrEventForwarders: List<BirClrEventForwarder>? = null,
    val enumRich: Boolean? = null,
    val richEnum: BirRichEnumDeclaration? = null,
    val clrClassAbi: Boolean? = null,
    val definitionKey: String? = null,
    val stdlibType: String? = null,
    val declaredTypeParameterCount: Int? = null
) : BirTypeDeclaration {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"name\":")
        TypeNodeJson.writeString(name, output)
        if (hasField) output.append(','); hasField = true; output.append("\"kind\":")
        output.append("\"class\"")
        generated?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"generated\":")
            output.append(value)
        }
        if (hasField) output.append(','); hasField = true; output.append("\"base\":")
        if (base == null) output.append("null")
        else {
            base.writeJson(output, localOrdinals)
        }
        localClassifierName?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"localClassifierName\":")
            TypeNodeJson.writeString(value, output)
        }
        companionCaptureOwner?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"companionCaptureOwner\":")
            value.writeJson(output, localOrdinals)
        }
        typeParams?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"typeParams\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        semanticOwner?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"semanticOwner\":")
            TypeNodeJson.writeString(value, output)
        }
        if (hasField) output.append(','); hasField = true; output.append("\"interfaces\":")
        output.append('[')
        interfaces.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        if (hasField) output.append(','); hasField = true; output.append("\"fields\":")
        output.append('[')
        fields.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        if (hasField) output.append(','); hasField = true; output.append("\"ctors\":")
        output.append('[')
        ctors.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        if (hasField) output.append(','); hasField = true; output.append("\"methods\":")
        output.append('[')
        methods.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        isAbstract?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"abstract\":")
            output.append(value)
        }
        vis?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"vis\":")
            TypeNodeJson.writeString(value, output)
        }
        mods?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"mods\":")
            value.writeJson(output, localOrdinals)
        }
        properties?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"properties\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        attrs?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"attrs\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        pos?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"pos\":")
            value.writeJson(output, localOrdinals)
        }
        staticSemanticOwner?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"staticSemanticOwner\":")
            TypeNodeJson.writeString(value, output)
        }
        outerTypeParamCount?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"outerTypeParamCount\":")
            output.append(value)
        }
        outerTypeParamOffset?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"outerTypeParamOffset\":")
            output.append(value)
        }
        kotlinCompanion?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"kotlinCompanion\":")
            value.writeJson(output, localOrdinals)
        }
        inheritedDefaultAccessors?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"inheritedDefaultAccessors\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        inheritedDefaultMethods?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"inheritedDefaultMethods\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        inheritedClassMethods?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"inheritedClassMethods\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        iteratorImplementation?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"iteratorImplementation\":")
            value.writeJson(output, localOrdinals)
        }
        clrEvents?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"clrEvents\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        clrEventForwarders?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"clrEventForwarders\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        enumRich?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"enumRich\":")
            output.append(value)
        }
        richEnum?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"richEnum\":")
            value.writeJson(output, localOrdinals)
        }
        clrClassAbi?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"clrClassAbi\":")
            output.append(value)
        }
        definitionKey?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"definitionKey\":")
            TypeNodeJson.writeString(value, output)
        }
        stdlibType?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"stdlibType\":")
            TypeNodeJson.writeString(value, output)
        }
        declaredTypeParameterCount?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"declaredTypeParameterCount\":")
            output.append(value)
        }
        output.append('}')
    }
}

data class BirKotlinCompanion(
    val owner: String,
    val name: String,
    val visibility: String
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"owner\":")
        TypeNodeJson.writeString(owner, output)
        if (hasField) output.append(','); hasField = true; output.append("\"name\":")
        TypeNodeJson.writeString(name, output)
        if (hasField) output.append(','); hasField = true; output.append("\"visibility\":")
        TypeNodeJson.writeString(visibility, output)
        output.append('}')
    }
}

data class BirRichEnumEntry(
    val name: String,
    val field: String
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"name\":")
        TypeNodeJson.writeString(name, output)
        if (hasField) output.append(','); hasField = true; output.append("\"field\":")
        TypeNodeJson.writeString(field, output)
        output.append('}')
    }
}

data class BirRichEnumDeclaration(
    val entries: List<BirRichEnumEntry>,
    val name: String,
    val ordinal: String,
    val values: String,
    val valueOf: String
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"entries\":")
        output.append('[')
        entries.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        if (hasField) output.append(','); hasField = true; output.append("\"name\":")
        TypeNodeJson.writeString(name, output)
        if (hasField) output.append(','); hasField = true; output.append("\"ordinal\":")
        TypeNodeJson.writeString(ordinal, output)
        if (hasField) output.append(','); hasField = true; output.append("\"values\":")
        TypeNodeJson.writeString(values, output)
        if (hasField) output.append(','); hasField = true; output.append("\"valueOf\":")
        TypeNodeJson.writeString(valueOf, output)
        output.append('}')
    }
}

data class BirInheritedDefaultAccessor(
    val propertyName: String,
    val propertyAccessor: String,
    val params: List<TypeNode>,
    val ret: TypeNode,
    val implementation: BirInheritedImplementation,
    val overrides: List<BirOverride>? = null
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"propertyName\":")
        TypeNodeJson.writeString(propertyName, output)
        if (hasField) output.append(','); hasField = true; output.append("\"propertyAccessor\":")
        TypeNodeJson.writeString(propertyAccessor, output)
        if (hasField) output.append(','); hasField = true; output.append("\"params\":")
        output.append('[')
        params.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        if (hasField) output.append(','); hasField = true; output.append("\"ret\":")
        ret.writeJson(output, localOrdinals)
        overrides?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"overrides\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        if (hasField) output.append(','); hasField = true; output.append("\"implementation\":")
        implementation.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirInheritedDefaultMethod(
    val member: String,
    val params: List<TypeNode>,
    val ret: TypeNode,
    val implementation: BirInheritedImplementation,
    val overrides: List<BirOverride>? = null
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"member\":")
        TypeNodeJson.writeString(member, output)
        if (hasField) output.append(','); hasField = true; output.append("\"params\":")
        output.append('[')
        params.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        if (hasField) output.append(','); hasField = true; output.append("\"ret\":")
        ret.writeJson(output, localOrdinals)
        overrides?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"overrides\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        if (hasField) output.append(','); hasField = true; output.append("\"implementation\":")
        implementation.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirInheritedClassMethod(
    val member: String,
    val params: List<BirParameter>,
    val ret: TypeNode,
    val inheritedImplementation: BirInheritedImplementation,
    val propertyName: String? = null,
    val propertyAccessor: String? = null,
    val propertyAssociation: String? = null,
    val typeParams: List<TypeParameterDeclaration>? = null,
    val mods: BirModifiers? = null,
    val overrides: List<BirOverride>? = null
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"member\":")
        TypeNodeJson.writeString(member, output)
        if (hasField) output.append(','); hasField = true; output.append("\"params\":")
        output.append('[')
        params.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        if (hasField) output.append(','); hasField = true; output.append("\"ret\":")
        ret.writeJson(output, localOrdinals)
        propertyName?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"propertyName\":")
            TypeNodeJson.writeString(value, output)
        }
        propertyAccessor?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"propertyAccessor\":")
            TypeNodeJson.writeString(value, output)
        }
        propertyAssociation?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"propertyAssociation\":")
            TypeNodeJson.writeString(value, output)
        }
        typeParams?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"typeParams\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        mods?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"mods\":")
            value.writeJson(output, localOrdinals)
        }
        overrides?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"overrides\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        if (hasField) output.append(','); hasField = true; output.append("\"inheritedImplementation\":")
        inheritedImplementation.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirClrEventBacking(
    val name: String,
    val isStatic: Boolean,
    val propertyAssociation: String,
    val eventDeclarationId: String,
    val handlerType: TypeNode,
    val modality: String,
    val classOverrideEventDeclarationId: String? = null,
    val classOverrideOwner: TypeNode? = null,
    val policyField: String? = null
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"k\":")
        output.append("\"clrEventBacking\"")
        if (hasField) output.append(','); hasField = true; output.append("\"name\":")
        TypeNodeJson.writeString(name, output)
        if (hasField) output.append(','); hasField = true; output.append("\"static\":")
        output.append(isStatic)
        if (hasField) output.append(','); hasField = true; output.append("\"propertyAssociation\":")
        TypeNodeJson.writeString(propertyAssociation, output)
        if (hasField) output.append(','); hasField = true; output.append("\"eventDeclarationId\":")
        TypeNodeJson.writeString(eventDeclarationId, output)
        if (hasField) output.append(','); hasField = true; output.append("\"handlerType\":")
        handlerType.writeJson(output, localOrdinals)
        if (hasField) output.append(','); hasField = true; output.append("\"modality\":")
        TypeNodeJson.writeString(modality, output)
        classOverrideEventDeclarationId?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"classOverrideEventDeclarationId\":")
            TypeNodeJson.writeString(value, output)
        }
        classOverrideOwner?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"classOverrideOwner\":")
            value.writeJson(output, localOrdinals)
        }
        policyField?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"policyField\":")
            TypeNodeJson.writeString(value, output)
        }
        output.append('}')
    }
}

data class BirClrEventForwarder(
    val name: String,
    val propertyAssociation: String,
    val eventDeclarationId: String,
    val ownerType: TypeNode,
    val recv: BirExpression,
    val targetEventDeclarationId: String? = null,
    val nativeEvent: BirNativeEventBinding? = null
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"name\":")
        TypeNodeJson.writeString(name, output)
        if (hasField) output.append(','); hasField = true; output.append("\"propertyAssociation\":")
        TypeNodeJson.writeString(propertyAssociation, output)
        if (hasField) output.append(','); hasField = true; output.append("\"eventDeclarationId\":")
        TypeNodeJson.writeString(eventDeclarationId, output)
        targetEventDeclarationId?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"targetEventDeclarationId\":")
            TypeNodeJson.writeString(value, output)
        }
        if (hasField) output.append(','); hasField = true; output.append("\"ownerType\":")
        ownerType.writeJson(output, localOrdinals)
        if (hasField) output.append(','); hasField = true; output.append("\"recv\":")
        recv.writeJson(output, localOrdinals)
        nativeEvent?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"nativeEvent\":")
            value.writeJson(output, localOrdinals)
        }
        output.append('}')
    }
}

data class BirClrEventAccessor(
    val kind: String,
    val eventDeclarationId: String
) : BirStatement() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"clrEventAccessor\"")
        output.append(",\"kind\":")
        TypeNodeJson.writeString(kind, output)
        output.append(",\"eventDeclarationId\":")
        TypeNodeJson.writeString(eventDeclarationId, output)
        output.append('}')
    }
}

data class BirNewSam(
    val samType: TypeNode,
    val captures: List<BirExpression>,
    val synthClass: BirClassDefinition,
    val typeArgs: List<TypeNode>? = null
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"newSam\"")
        output.append(",\"samType\":")
        samType.writeJson(output, localOrdinals)
        output.append(",\"captures\":")
        output.append('[')
        captures.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        typeArgs?.let { value ->
            output.append(",\"typeArgs\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        output.append(",\"synthClass\":")
        synthClass.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirSamConversion(
    val type: TypeNode,
    val funcType: TypeNode,
    val e: BirExpression
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"samConvert\"")
        output.append(",\"type\":")
        type.writeJson(output, localOrdinals)
        output.append(",\"funcType\":")
        funcType.writeJson(output, localOrdinals)
        output.append(",\"e\":")
        e.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirCaptureDescriptor(
    val name: String,
    val type: TypeNode,
    val binding: BirLocalBinding? = null,
    val outer: Boolean? = null,
    val sourceFieldId: String? = null
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"name\":")
        TypeNodeJson.writeString(name, output)
        if (hasField) output.append(','); hasField = true; output.append("\"type\":")
        type.writeJson(output, localOrdinals)
        binding?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"binding\":")
            output.append(localOrdinals.ordinal(value))
        }
        outer?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"outer\":")
            output.append(value)
        }
        sourceFieldId?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"sourceFieldId\":")
            TypeNodeJson.writeString(value, output)
        }
        output.append('}')
    }
}

data class BirClosureDefinition(
    val name: String,
    val fields: List<BirCaptureDescriptor>,
    val params: List<BirLambdaParameter>,
    val ret: TypeNode,
    val body: List<BirStatement>,
    val typeParams: List<TypeParameterDeclaration>? = null,
    val semanticOwner: String? = null
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"name\":")
        TypeNodeJson.writeString(name, output)
        if (hasField) output.append(','); hasField = true; output.append("\"fields\":")
        output.append('[')
        fields.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        if (hasField) output.append(','); hasField = true; output.append("\"params\":")
        output.append('[')
        params.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        if (hasField) output.append(','); hasField = true; output.append("\"ret\":")
        ret.writeJson(output, localOrdinals)
        if (hasField) output.append(','); hasField = true; output.append("\"body\":")
        output.append('[')
        body.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        typeParams?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"typeParams\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        semanticOwner?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"semanticOwner\":")
            TypeNodeJson.writeString(value, output)
        }
        output.append('}')
    }
}

data class BirNewClosure(
    val closureType: TypeNode,
    val captures: List<BirExpression>,
    val method: String,
    val funcType: TypeNode,
    val synthClass: BirClosureDefinition,
    val typeArgs: List<TypeNode>? = null
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"newClosure\"")
        output.append(",\"closureType\":")
        closureType.writeJson(output, localOrdinals)
        output.append(",\"captures\":")
        output.append('[')
        captures.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        output.append(",\"method\":")
        TypeNodeJson.writeString(method, output)
        output.append(",\"funcType\":")
        funcType.writeJson(output, localOrdinals)
        typeArgs?.let { value ->
            output.append(",\"typeArgs\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        output.append(",\"synthClass\":")
        synthClass.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirNewDelegate(
    val method: String,
    val funcType: TypeNode,
    val sig: List<TypeNode>? = null,
    val typeArgs: List<TypeNode>? = null,
    val calleeOwner: TypeNode? = null,
    val companionReceiver: TypeNode? = null,
    val declarationId: String? = null
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"newDelegate\"")
        output.append(",\"method\":")
        TypeNodeJson.writeString(method, output)
        output.append(",\"funcType\":")
        funcType.writeJson(output, localOrdinals)
        sig?.let { value ->
            output.append(",\"sig\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        typeArgs?.let { value ->
            output.append(",\"typeArgs\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        calleeOwner?.let { value ->
            output.append(",\"calleeOwner\":")
            value.writeJson(output, localOrdinals)
        }
        companionReceiver?.let { value ->
            output.append(",\"companionReceiver\":")
            TypeNodeJson.writeString(value.toJson(), output)
        }
        declarationId?.let { value ->
            output.append(",\"declarationId\":")
            TypeNodeJson.writeString(value, output)
        }
        output.append('}')
    }
}

data class BirNewSuspendLambda(
    val arity: Int,
    val captures: List<BirCaptureDescriptor>,
    val capValues: List<BirExpression>,
    val params: List<BirLambdaParameter>,
    val suspendRet: TypeNode,
    val typeParams: List<TypeParameterDeclaration>,
    val body: List<BirStatement>,
    val funcType: TypeNode,
    val typeArgs: List<TypeNode>? = null,
    val externalCompanionOwner: TypeNode? = null,
    val companionCaptureOwner: TypeNode? = null,
    val restrictedSuspension: Boolean? = null
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"newSuspendLambda\"")
        output.append(",\"arity\":")
        output.append(arity)
        output.append(",\"captures\":")
        output.append('[')
        captures.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        output.append(",\"capValues\":")
        output.append('[')
        capValues.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        output.append(",\"params\":")
        output.append('[')
        params.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        output.append(",\"suspendRet\":")
        suspendRet.writeJson(output, localOrdinals)
        output.append(",\"typeParams\":")
        output.append('[')
        typeParams.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        typeArgs?.let { value ->
            output.append(",\"typeArgs\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        output.append(",\"body\":")
        output.append('[')
        body.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        output.append(",\"funcType\":")
        funcType.writeJson(output, localOrdinals)
        externalCompanionOwner?.let { value ->
            output.append(",\"externalCompanionOwner\":")
            value.writeJson(output, localOrdinals)
        }
        companionCaptureOwner?.let { value ->
            output.append(",\"companionCaptureOwner\":")
            value.writeJson(output, localOrdinals)
        }
        restrictedSuspension?.let { value ->
            output.append(",\"restrictedSuspension\":")
            output.append(value)
        }
        output.append('}')
    }
}

data class BirNativeEventBinding(
    val addKey: String,
    val removeKey: String,
    val raiseKey: String? = null,
    val declaringOwner: String? = null
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"addKey\":")
        TypeNodeJson.writeString(addKey, output)
        if (hasField) output.append(','); hasField = true; output.append("\"removeKey\":")
        TypeNodeJson.writeString(removeKey, output)
        raiseKey?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"raiseKey\":")
            TypeNodeJson.writeString(value, output)
        }
        declaringOwner?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"declaringOwner\":")
            TypeNodeJson.writeString(value, output)
        }
        output.append('}')
    }
}

data class BirEventGet(
    val type: TypeNode,
    val name: String,
    val isStatic: Boolean,
    val eventDeclarationId: String? = null,
    val nativeEvent: BirNativeEventBinding? = null,
    val companionCall: Boolean? = null,
    val recv: BirField<BirExpression> = BirField.Absent,
    val sty: TypeNode? = null,
    val memberVisibility: String? = null,
    val overrides: List<BirOverride>? = null,
    val companionReceiver: TypeNode? = null
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"clrEventGet\"")
        eventDeclarationId?.let { value ->
            output.append(",\"eventDeclarationId\":")
            TypeNodeJson.writeString(value, output)
        }
        nativeEvent?.let { value ->
            output.append(",\"nativeEvent\":")
            value.writeJson(output, localOrdinals)
        }
        companionCall?.let { value ->
            output.append(",\"companionCall\":")
            output.append(value)
        }
        output.append(",\"type\":")
        type.writeJson(output, localOrdinals)
        output.append(",\"name\":")
        TypeNodeJson.writeString(name, output)
        output.append(",\"static\":")
        output.append(isStatic)
        when (val present = recv) {
            BirField.Absent -> {}
            BirField.Null -> {
                output.append(",\"recv\":")
                output.append("null")
            }
            is BirField.Value -> {
                output.append(",\"recv\":")
                present.value.writeJson(output, localOrdinals)
            }
        }
        sty?.let { value ->
            output.append(",\"sty\":")
            value.writeJson(output, localOrdinals)
        }
        memberVisibility?.let { value ->
            output.append(",\"memberVisibility\":")
            TypeNodeJson.writeString(value, output)
        }
        overrides?.let { value ->
            output.append(",\"overrides\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        companionReceiver?.let { value ->
            output.append(",\"companionReceiver\":")
            TypeNodeJson.writeString(value.toJson(), output)
        }
        output.append('}')
    }
}

data class BirEventRaise(
    val type: TypeNode,
    val event: String,
    val isStatic: Boolean,
    val superCall: Boolean,
    val eventDeclarationId: String? = null,
    val nativeEvent: BirNativeEventBinding? = null,
    val recv: BirExpression? = null,
    val args: List<BirExpression>? = null,
    val packedArgs: BirExpression? = null
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"clrEventRaise\"")
        output.append(",\"type\":")
        type.writeJson(output, localOrdinals)
        output.append(",\"event\":")
        TypeNodeJson.writeString(event, output)
        eventDeclarationId?.let { value ->
            output.append(",\"eventDeclarationId\":")
            TypeNodeJson.writeString(value, output)
        }
        nativeEvent?.let { value ->
            output.append(",\"nativeEvent\":")
            value.writeJson(output, localOrdinals)
        }
        output.append(",\"static\":")
        output.append(isStatic)
        output.append(",\"super\":")
        output.append(superCall)
        recv?.let { value ->
            output.append(",\"recv\":")
            value.writeJson(output, localOrdinals)
        }
        args?.let { value ->
            output.append(",\"args\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        packedArgs?.let { value ->
            output.append(",\"packedArgs\":")
            value.writeJson(output, localOrdinals)
        }
        output.append('}')
    }
}

data class BirLambdaParameter(
    val name: String,
    val binding: BirLocalBinding,
    val type: TypeNode
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"name\":")
        TypeNodeJson.writeString(name, output)
        if (hasField) output.append(','); hasField = true; output.append("\"binding\":")
        output.append(localOrdinals.ordinal(binding))
        if (hasField) output.append(','); hasField = true; output.append("\"type\":")
        type.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirInlineCapture(
    val mode: String,
    val type: TypeNode,
    val value: BirExpression,
    val binding: BirLocalBinding? = null,
    val name: String? = null,
    val sharedCellType: TypeNode? = null,
    val sharedCellTypeParams: List<TypeParameterDeclaration>? = null,
    val sharedCellStorageId: String? = null,
    val sharedCellConstructorId: String? = null
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"mode\":")
        TypeNodeJson.writeString(mode, output)
        binding?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"binding\":")
            output.append(localOrdinals.ordinal(value))
        }
        name?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"name\":")
            TypeNodeJson.writeString(value, output)
        }
        if (hasField) output.append(','); hasField = true; output.append("\"type\":")
        type.writeJson(output, localOrdinals)
        if (hasField) output.append(','); hasField = true; output.append("\"value\":")
        value.writeJson(output, localOrdinals)
        sharedCellType?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"sharedCellType\":")
            value.writeJson(output, localOrdinals)
        }
        sharedCellTypeParams?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"sharedCellTypeParams\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        sharedCellStorageId?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"sharedCellStorageId\":")
            TypeNodeJson.writeString(value, output)
        }
        sharedCellConstructorId?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"sharedCellConstructorId\":")
            TypeNodeJson.writeString(value, output)
        }
        output.append('}')
    }
}

data class BirInlineLambda(
    val params: List<BirLambdaParameter>,
    val captures: List<BirInlineCapture>,
    val body: List<BirStatement>,
    val result: BirExpression
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"inlineLambda\"")
        output.append(",\"params\":")
        output.append('[')
        params.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        output.append(",\"captures\":")
        output.append('[')
        captures.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        output.append(",\"body\":")
        output.append('[')
        body.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        output.append(",\"result\":")
        result.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirStackAllocation(
    val count: BirExpression,
    val elem: TypeNode
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"stackAlloc\"")
        output.append(",\"count\":")
        count.writeJson(output, localOrdinals)
        output.append(",\"elem\":")
        elem.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirStackGet(
    val ptr: BirExpression,
    val len: BirExpression,
    val index: BirExpression,
    val elem: TypeNode
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"stackGet\"")
        output.append(",\"ptr\":")
        ptr.writeJson(output, localOrdinals)
        output.append(",\"len\":")
        len.writeJson(output, localOrdinals)
        output.append(",\"index\":")
        index.writeJson(output, localOrdinals)
        output.append(",\"elem\":")
        elem.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirStackSet(
    val ptr: BirExpression,
    val len: BirExpression,
    val index: BirExpression,
    val elem: TypeNode,
    val value: BirExpression
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"stackSet\"")
        output.append(",\"ptr\":")
        ptr.writeJson(output, localOrdinals)
        output.append(",\"len\":")
        len.writeJson(output, localOrdinals)
        output.append(",\"index\":")
        index.writeJson(output, localOrdinals)
        output.append(",\"elem\":")
        elem.writeJson(output, localOrdinals)
        output.append(",\"value\":")
        value.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirStackAsSpan(
    val ptr: BirExpression,
    val len: BirExpression,
    val elem: TypeNode
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"stackAsSpan\"")
        output.append(",\"ptr\":")
        ptr.writeJson(output, localOrdinals)
        output.append(",\"len\":")
        len.writeJson(output, localOrdinals)
        output.append(",\"elem\":")
        elem.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirInlineReceivers(
    val extension: BirExpression? = null,
    val dispatch: BirExpression? = null,
    val dispatchTypeArgs: List<TypeNode>? = null
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        extension?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"extension\":")
            value.writeJson(output, localOrdinals)
        }
        dispatch?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"dispatch\":")
            value.writeJson(output, localOrdinals)
        }
        dispatchTypeArgs?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"dispatchTypeArgs\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        output.append('}')
    }
}

data class BirCallInline(
    val callee: String,
    val owner: TypeNode?,
    val pc: Int,
    val ga: Int,
    val typeArgs: List<TypeNode>,
    val recvs: BirInlineReceivers,
    val args: List<BirExpression?>,
    val retType: TypeNode,
    val declarationId: String,
    val semanticOwner: String? = null,
    val collectionReceiverView: TypeNode? = null,
    val companionReceiver: TypeNode? = null
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"callInline\"")
        output.append(",\"callee\":")
        TypeNodeJson.writeString(callee, output)
        output.append(",\"owner\":")
        if (owner == null) output.append("null")
        else {
            owner.writeJson(output, localOrdinals)
        }
        output.append(",\"pc\":")
        output.append(pc)
        output.append(",\"ga\":")
        output.append(ga)
        output.append(",\"typeArgs\":")
        output.append('[')
        typeArgs.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        output.append(",\"recvs\":")
        recvs.writeJson(output, localOrdinals)
        output.append(",\"args\":")
        output.append('[')
        args.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            if (item0 == null) output.append("null")
            else {
                item0.writeJson(output, localOrdinals)
            }
        }
        output.append(']')
        output.append(",\"retType\":")
        retType.writeJson(output, localOrdinals)
        semanticOwner?.let { value ->
            output.append(",\"semanticOwner\":")
            TypeNodeJson.writeString(value, output)
        }
        collectionReceiverView?.let { value ->
            output.append(",\"collectionReceiverView\":")
            value.writeJson(output, localOrdinals)
        }
        companionReceiver?.let { value ->
            output.append(",\"companionReceiver\":")
            TypeNodeJson.writeString(value.toJson(), output)
        }
        output.append(",\"declarationId\":")
        TypeNodeJson.writeString(declarationId, output)
        output.append('}')
    }
}

data class BirNewBoundDelegate(
    val ownerType: TypeNode,
    val method: String,
    val recv: BirExpression,
    val funcType: TypeNode,
    val typeArgs: List<TypeNode>? = null,
    val argTypes: List<TypeNode>? = null,
    val virtual: Boolean? = null,
    val anySlot: Boolean? = null,
    val calleeOwner: TypeNode? = null,
    val companionReceiver: TypeNode? = null,
    val declarationId: String? = null,
    val memberVisibility: String? = null,
    val memberOwnerTypeParams: List<TypeParameterDeclaration>? = null,
    val memberMethodTypeParams: List<TypeParameterDeclaration>? = null,
    val memberSignature: List<TypeNode>? = null,
    val memberReturnType: TypeNode? = null
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"newBoundDelegate\"")
        output.append(",\"ownerType\":")
        ownerType.writeJson(output, localOrdinals)
        output.append(",\"method\":")
        TypeNodeJson.writeString(method, output)
        typeArgs?.let { value ->
            output.append(",\"typeArgs\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        argTypes?.let { value ->
            output.append(",\"argTypes\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        virtual?.let { value ->
            output.append(",\"virtual\":")
            output.append(value)
        }
        output.append(",\"recv\":")
        recv.writeJson(output, localOrdinals)
        output.append(",\"funcType\":")
        funcType.writeJson(output, localOrdinals)
        anySlot?.let { value ->
            output.append(",\"anySlot\":")
            output.append(value)
        }
        calleeOwner?.let { value ->
            output.append(",\"calleeOwner\":")
            value.writeJson(output, localOrdinals)
        }
        companionReceiver?.let { value ->
            output.append(",\"companionReceiver\":")
            TypeNodeJson.writeString(value.toJson(), output)
        }
        declarationId?.let { value ->
            output.append(",\"declarationId\":")
            TypeNodeJson.writeString(value, output)
        }
        memberVisibility?.let { value ->
            output.append(",\"memberVisibility\":")
            TypeNodeJson.writeString(value, output)
        }
        memberOwnerTypeParams?.let { value ->
            output.append(",\"memberOwnerTypeParams\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        memberMethodTypeParams?.let { value ->
            output.append(",\"memberMethodTypeParams\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        memberSignature?.let { value ->
            output.append(",\"memberSignature\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        memberReturnType?.let { value ->
            output.append(",\"memberReturnType\":")
            value.writeJson(output, localOrdinals)
        }
        output.append('}')
    }
}

data class BirByRefOf(
    val inner: BirExpression
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"byrefOf\"")
        output.append(",\"inner\":")
        inner.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirByRefLoad(
    val ptr: BirExpression,
    val elem: TypeNode
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"byrefLoad\"")
        output.append(",\"ptr\":")
        ptr.writeJson(output, localOrdinals)
        output.append(",\"elem\":")
        elem.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirByRefStore(
    val ptr: BirExpression,
    val elem: TypeNode,
    val value: BirExpression
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"byrefStore\"")
        output.append(",\"ptr\":")
        ptr.writeJson(output, localOrdinals)
        output.append(",\"elem\":")
        elem.writeJson(output, localOrdinals)
        output.append(",\"value\":")
        value.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirReturnExpression(
    val value: BirExpression? = null
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"returnExpr\"")
        value?.let { value ->
            output.append(",\"value\":")
            value.writeJson(output, localOrdinals)
        }
        output.append('}')
    }
}

data class BirUnsupportedExpression(
    val of: String
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"unsupportedExpr\"")
        output.append(",\"of\":")
        TypeNodeJson.writeString(of, output)
        output.append('}')
    }
}

data class BirPropertyFunction(
    val iface: TypeNode
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"iface\":")
        iface.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirConstant(
    val type: TypeNode,
    val value: BirLiteral
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"const\"")
        output.append(",\"type\":")
        type.writeJson(output, localOrdinals)
        output.append(",\"value\":")
        value.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirObjectEquals(
    val lhs: BirExpression,
    val rhs: BirExpression
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"objEq\"")
        output.append(",\"lhs\":")
        lhs.writeJson(output, localOrdinals)
        output.append(",\"rhs\":")
        rhs.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirExpressionStatement(
    val expr: BirExpression
) : BirStatement() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"exprStmt\"")
        output.append(",\"expr\":")
        expr.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirThrowExpression(
    val value: BirExpression
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"throwExpr\"")
        output.append(",\"value\":")
        value.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirUnaryOperation(
    val op: String,
    val e: BirExpression
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"unaryOp\"")
        output.append(",\"op\":")
        TypeNodeJson.writeString(op, output)
        output.append(",\"e\":")
        e.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirConditional(
    val cond: BirExpression,
    val thenValue: BirExpression,
    val elseValue: BirExpression,
    val joinNullBranch: Boolean? = null,
    val type: TypeNode? = null
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"cond\"")
        joinNullBranch?.let { value ->
            output.append(",\"joinNullBranch\":")
            output.append(value)
        }
        type?.let { value ->
            output.append(",\"type\":")
            value.writeJson(output, localOrdinals)
        }
        output.append(",\"cond\":")
        cond.writeJson(output, localOrdinals)
        output.append(",\"then\":")
        thenValue.writeJson(output, localOrdinals)
        output.append(",\"else\":")
        elseValue.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirNullableHasValue(
    val elem: TypeNode,
    val e: BirExpression
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"nullableHasValue\"")
        output.append(",\"elem\":")
        elem.writeJson(output, localOrdinals)
        output.append(",\"e\":")
        e.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirNullableValue(
    val elem: TypeNode,
    val e: BirExpression
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"nullableValue\"")
        output.append(",\"elem\":")
        elem.writeJson(output, localOrdinals)
        output.append(",\"e\":")
        e.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirEnumValue(
    val type: TypeNode,
    val entry: String,
    val ordinal: Int
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"enumValue\"")
        output.append(",\"type\":")
        type.writeJson(output, localOrdinals)
        output.append(",\"entry\":")
        TypeNodeJson.writeString(entry, output)
        output.append(",\"ordinal\":")
        output.append(ordinal)
        output.append('}')
    }
}

data class BirEnumValues(
    val type: TypeNode
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"enumValues\"")
        output.append(",\"type\":")
        type.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirEnumEntries(
    val type: TypeNode
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"enumEntries\"")
        output.append(",\"type\":")
        type.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirCompanionValue(
    val ownerType: TypeNode,
    val companionType: TypeNode,
    val name: String
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"companionValue\"")
        output.append(",\"ownerType\":")
        ownerType.writeJson(output, localOrdinals)
        output.append(",\"companionType\":")
        companionType.writeJson(output, localOrdinals)
        output.append(",\"name\":")
        TypeNodeJson.writeString(name, output)
        output.append('}')
    }
}

data class BirClassReference(
    val type: TypeNode,
    val reifiedLiteral: Boolean? = null
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"classRef\"")
        output.append(",\"type\":")
        type.writeJson(output, localOrdinals)
        reifiedLiteral?.let { value ->
            output.append(",\"reifiedLiteral\":")
            output.append(value)
        }
        output.append('}')
    }
}

data class BirReflectedType(
    val operand: TypeNode,
    val argumentShapes: List<BirReflectedProjection>? = null
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"typeOf\"")
        output.append(",\"operand\":")
        operand.writeJson(output, localOrdinals)
        argumentShapes?.let { value ->
            output.append(",\"argumentShapes\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        output.append('}')
    }
}

data class BirReflectedParameter(
    val owner: TypeNode,
    val declarationId: String,
    val index: Int,
    val name: String,
    val variance: String,
    val reified: Boolean,
    val nullable: Boolean,
    val bounds: List<BirExpression>
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"typeParameterOf\"")
        output.append(",\"owner\":")
        owner.writeJson(output, localOrdinals)
        output.append(",\"declarationId\":")
        TypeNodeJson.writeString(declarationId, output)
        output.append(",\"index\":")
        output.append(index)
        output.append(",\"name\":")
        TypeNodeJson.writeString(name, output)
        output.append(",\"variance\":")
        TypeNodeJson.writeString(variance, output)
        output.append(",\"reified\":")
        output.append(reified)
        output.append(",\"nullable\":")
        output.append(nullable)
        output.append(",\"bounds\":")
        output.append('[')
        bounds.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        output.append('}')
    }
}

data class BirReflectedProjection(
    val variance: String,
    val shape: BirExpression? = null
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"variance\":")
        TypeNodeJson.writeString(variance, output)
        shape?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"shape\":")
            value.writeJson(output, localOrdinals)
        }
        output.append('}')
    }
}

data class BirNullableNull(
    val elem: TypeNode
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"nullableNull\"")
        output.append(",\"elem\":")
        elem.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirDefaultParameter(
    val idx: Int
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"defaultArgParam\"")
        output.append(",\"idx\":")
        output.append(idx)
        output.append('}')
    }
}

data class BirDefaultReceiver(
    val kind: String
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"defaultArgReceiver\"")
        output.append(",\"kind\":")
        TypeNodeJson.writeString(kind, output)
        output.append('}')
    }
}

data class BirBindingReference(
    val id: String,
    val sty: TypeNode
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"bindRef\"")
        output.append(",\"id\":")
        TypeNodeJson.writeString(id, output)
        output.append(",\"sty\":")
        sty.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirLocalFunctionReference(
    val id: String,
    val funcType: TypeNode,
    val typeArgs: List<TypeNode>? = null
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"localFunRef\"")
        output.append(",\"id\":")
        TypeNodeJson.writeString(id, output)
        output.append(",\"funcType\":")
        funcType.writeJson(output, localOrdinals)
        typeArgs?.let { value ->
            output.append(",\"typeArgs\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        output.append('}')
    }
}

data class BirCallableReference(
    val funcType: TypeNode,
    val sourceName: String,
    val target: BirCallableReferenceTarget,
    val bound: List<BirCallableReferenceBinding>,
    val invocation: BirExpression,
    val adaptation: BirCallableReferenceAdaptation? = null,
    val hasLexicalCaptures: Boolean? = null
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"callableReference\"")
        output.append(",\"funcType\":")
        funcType.writeJson(output, localOrdinals)
        output.append(",\"sourceName\":")
        TypeNodeJson.writeString(sourceName, output)
        output.append(",\"target\":")
        target.writeJson(output, localOrdinals)
        output.append(",\"bound\":")
        output.append('[')
        bound.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        adaptation?.let { value ->
            output.append(",\"adaptation\":")
            value.writeJson(output, localOrdinals)
        }
        hasLexicalCaptures?.let { value ->
            output.append(",\"hasLexicalCaptures\":")
            output.append(value)
        }
        output.append(",\"invocation\":")
        invocation.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirCallableReferenceTarget(
    val kind: String,
    val declarationId: String? = null,
    val lexicalOrigin: String? = null,
    val nativeKey: String? = null,
    val operationRole: String? = null,
    val externalMember: BirExternalMemberBinding? = null,
    val awaitProtocol: String? = null,
    val owner: TypeNode? = null,
    val typeArgs: List<TypeNode>? = null
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"kind\":")
        TypeNodeJson.writeString(kind, output)
        declarationId?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"declarationId\":")
            TypeNodeJson.writeString(value, output)
        }
        lexicalOrigin?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"lexicalOrigin\":")
            TypeNodeJson.writeString(value, output)
        }
        nativeKey?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"nativeKey\":")
            TypeNodeJson.writeString(value, output)
        }
        operationRole?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"operationRole\":")
            TypeNodeJson.writeString(value, output)
        }
        externalMember?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"externalMember\":")
            value.writeJson(output, localOrdinals)
        }
        awaitProtocol?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"awaitProtocol\":")
            TypeNodeJson.writeString(value, output)
        }
        owner?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"owner\":")
            value.writeJson(output, localOrdinals)
        }
        typeArgs?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"typeArgs\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        output.append('}')
    }
}

data class BirCallableReferenceBinding(
    val position: Int,
    val value: BirExpression
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"position\":")
        output.append(position)
        if (hasField) output.append(','); hasField = true; output.append("\"value\":")
        value.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirCallableReferenceAdaptation(
    val arguments: List<BirCallableReferenceAdaptationArgument>,
    val discardsResult: Boolean? = null,
    val suspendConversion: Boolean? = null
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"arguments\":")
        output.append('[')
        arguments.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        discardsResult?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"discardsResult\":")
            output.append(value)
        }
        suspendConversion?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"suspendConversion\":")
            output.append(value)
        }
        output.append('}')
    }
}

data class BirCallableReferenceAdaptationArgument(
    val input: Int? = null,
    val vararg: List<BirCallableReferenceAdaptationElement>? = null
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        input?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"input\":")
            output.append(value)
        }
        vararg?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"vararg\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        output.append('}')
    }
}

data class BirCallableReferenceAdaptationElement(
    val input: Int,
    val spread: Boolean? = null
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"input\":")
        output.append(input)
        spread?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"spread\":")
            output.append(value)
        }
        output.append('}')
    }
}

data class BirValueBlock(
    val stmts: List<BirStatement>,
    val result: BirExpression,
    val joinNullBranch: Boolean? = null,
    val sourceScope: String? = null,
    val transparentScope: Boolean? = null,
    val type: TypeNode? = null
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"valueBlock\"")
        joinNullBranch?.let { value ->
            output.append(",\"joinNullBranch\":")
            output.append(value)
        }
        sourceScope?.let { value ->
            output.append(",\"sourceScope\":")
            TypeNodeJson.writeString(value, output)
        }
        transparentScope?.let { value ->
            output.append(",\"transparentScope\":")
            output.append(value)
        }
        type?.let { value ->
            output.append(",\"type\":")
            value.writeJson(output, localOrdinals)
        }
        output.append(",\"stmts\":")
        output.append('[')
        stmts.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        output.append(",\"result\":")
        result.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirNew(
    val type: TypeNode,
    val args: List<BirExpression>,
    val argTypes: List<TypeNode>? = null,
    val constructorDeclarationId: String? = null,
    val constructorNativeKey: String? = null,
    val companionCaptureOwner: TypeNode? = null,
    val propertyFunction: BirPropertyFunction? = null,
    val memberVisibility: String? = null,
    val memberOwnerTypeParams: List<TypeParameterDeclaration>? = null,
    val memberMethodTypeParams: List<TypeParameterDeclaration>? = null,
    val memberSignature: List<TypeNode>? = null,
    val memberReturnType: TypeNode? = null
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"new\"")
        output.append(",\"type\":")
        type.writeJson(output, localOrdinals)
        argTypes?.let { value ->
            output.append(",\"argTypes\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        output.append(",\"args\":")
        output.append('[')
        args.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        constructorDeclarationId?.let { value ->
            output.append(",\"constructorDeclarationId\":")
            TypeNodeJson.writeString(value, output)
        }
        constructorNativeKey?.let { value ->
            output.append(",\"constructorNativeKey\":")
            TypeNodeJson.writeString(value, output)
        }
        companionCaptureOwner?.let { value ->
            output.append(",\"companionCaptureOwner\":")
            value.writeJson(output, localOrdinals)
        }
        propertyFunction?.let { value ->
            output.append(",\"propertyFunction\":")
            value.writeJson(output, localOrdinals)
        }
        memberVisibility?.let { value ->
            output.append(",\"memberVisibility\":")
            TypeNodeJson.writeString(value, output)
        }
        memberOwnerTypeParams?.let { value ->
            output.append(",\"memberOwnerTypeParams\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        memberMethodTypeParams?.let { value ->
            output.append(",\"memberMethodTypeParams\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        memberSignature?.let { value ->
            output.append(",\"memberSignature\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        memberReturnType?.let { value ->
            output.append(",\"memberReturnType\":")
            value.writeJson(output, localOrdinals)
        }
        output.append('}')
    }
}

data class BirThrow(
    val value: BirExpression
) : BirStatement() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"throw\"")
        output.append(",\"value\":")
        value.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirIf(
    val branches: List<BirBranch>
) : BirStatement() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"if\"")
        output.append(",\"branches\":")
        output.append('[')
        branches.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        output.append('}')
    }
}

data class BirReturn(
    val value: BirExpression? = null
) : BirStatement() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"return\"")
        value?.let { value ->
            output.append(",\"value\":")
            value.writeJson(output, localOrdinals)
        }
        output.append('}')
    }
}

data class BirSetLocal(
    val binding: BirLocalBinding,
    val value: BirExpression
) : BirStatement() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"setLocal\"")
        output.append(",\"binding\":")
        output.append(localOrdinals.ordinal(binding))
        output.append(",\"value\":")
        value.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirSetField(
    val ownerType: TypeNode,
    val recv: BirExpression,
    val name: String,
    val value: BirExpression,
    val outer: Boolean? = null,
    val sourceFieldId: String? = null,
    val memberVisibility: String? = null,
    val memberOwnerTypeParams: List<TypeParameterDeclaration>? = null,
    val memberType: TypeNode? = null,
    val nativeFieldKey: String? = null
) : BirStatement() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"setField\"")
        output.append(",\"ownerType\":")
        ownerType.writeJson(output, localOrdinals)
        output.append(",\"recv\":")
        recv.writeJson(output, localOrdinals)
        output.append(",\"name\":")
        TypeNodeJson.writeString(name, output)
        output.append(",\"value\":")
        value.writeJson(output, localOrdinals)
        outer?.let { value ->
            output.append(",\"outer\":")
            output.append(value)
        }
        sourceFieldId?.let { value ->
            output.append(",\"sourceFieldId\":")
            TypeNodeJson.writeString(value, output)
        }
        memberVisibility?.let { value ->
            output.append(",\"memberVisibility\":")
            TypeNodeJson.writeString(value, output)
        }
        memberOwnerTypeParams?.let { value ->
            output.append(",\"memberOwnerTypeParams\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        memberType?.let { value ->
            output.append(",\"memberType\":")
            value.writeJson(output, localOrdinals)
        }
        nativeFieldKey?.let { value ->
            output.append(",\"nativeFieldKey\":")
            TypeNodeJson.writeString(value, output)
        }
        output.append('}')
    }
}

data class BirBlock(
    val body: List<BirStatement>
) : BirStatement() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"block\"")
        output.append(",\"body\":")
        output.append('[')
        body.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        output.append('}')
    }
}

data class BirBranchIf(
    val id: Int,
    val on: Boolean,
    val cond: BirExpression
) : BirStatement() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"brIf\"")
        output.append(",\"id\":")
        output.append(id)
        output.append(",\"on\":")
        output.append(on)
        output.append(",\"cond\":")
        cond.writeJson(output, localOrdinals)
        output.append('}')
    }
}

data class BirCatch(
    val excType: TypeNode,
    val body: List<BirStatement>,
    val binding: BirLocalBinding? = null,
    val variable: String? = null
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"excType\":")
        excType.writeJson(output, localOrdinals)
        binding?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"binding\":")
            output.append(localOrdinals.ordinal(value))
        }
        variable?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"var\":")
            TypeNodeJson.writeString(value, output)
        }
        if (hasField) output.append(','); hasField = true; output.append("\"body\":")
        output.append('[')
        body.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        output.append('}')
    }
}

data class BirTry(
    val type: TypeNode,
    val body: List<BirStatement>,
    val catches: List<BirCatch>,
    val finallyBody: List<BirStatement>? = null
) : BirStatement() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"try\"")
        output.append(",\"type\":")
        type.writeJson(output, localOrdinals)
        output.append(",\"body\":")
        output.append('[')
        body.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        output.append(",\"catches\":")
        output.append('[')
        catches.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        finallyBody?.let { value ->
            output.append(",\"finally\":")
            output.append('[')
            value.forEachIndexed { index0, item0 ->
                if (index0 > 0) output.append(',')
                item0.writeJson(output, localOrdinals)
            }
            output.append(']')
        }
        output.append('}')
    }
}

data class BirForArray(
    val label: String?,
    val binding: BirLocalBinding,
    val array: BirExpression,
    val body: List<BirStatement>,
    val variable: String? = null
) : BirStatement() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"forArray\"")
        output.append(",\"label\":")
        if (label == null) output.append("null")
        else {
            TypeNodeJson.writeString(label, output)
        }
        output.append(",\"binding\":")
        output.append(localOrdinals.ordinal(binding))
        variable?.let { value ->
            output.append(",\"var\":")
            TypeNodeJson.writeString(value, output)
        }
        output.append(",\"array\":")
        array.writeJson(output, localOrdinals)
        output.append(",\"body\":")
        output.append('[')
        body.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        output.append('}')
    }
}

data class BirForIn(
    val label: String?,
    val srcType: TypeNode,
    val iterator: BirVariable,
    val hasNext: BirExpression,
    val next: BirExpression,
    val elem: TypeNode,
    val binding: BirLocalBinding,
    val body: List<BirStatement>,
    val variable: String? = null
) : BirStatement() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"forIn\"")
        output.append(",\"label\":")
        if (label == null) output.append("null")
        else {
            TypeNodeJson.writeString(label, output)
        }
        output.append(",\"srcType\":")
        srcType.writeJson(output, localOrdinals)
        output.append(",\"iterator\":")
        iterator.writeJson(output, localOrdinals)
        output.append(",\"hasNext\":")
        hasNext.writeJson(output, localOrdinals)
        output.append(",\"next\":")
        next.writeJson(output, localOrdinals)
        output.append(",\"elem\":")
        elem.writeJson(output, localOrdinals)
        output.append(",\"binding\":")
        output.append(localOrdinals.ordinal(binding))
        variable?.let { value ->
            output.append(",\"var\":")
            TypeNodeJson.writeString(value, output)
        }
        output.append(",\"body\":")
        output.append('[')
        body.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        output.append('}')
    }
}

data class BirConditionalBranch(
    val cond: BirExpression,
    val body: List<BirStatement>
) : BirBranch {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"cond\":")
        cond.writeJson(output, localOrdinals)
        if (hasField) output.append(','); hasField = true; output.append("\"body\":")
        output.append('[')
        body.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        output.append('}')
    }
}

data class BirElseBranch(
    val body: List<BirStatement>
) : BirBranch {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"else\":")
        output.append("true")
        if (hasField) output.append(','); hasField = true; output.append("\"body\":")
        output.append('[')
        body.forEachIndexed { index0, item0 ->
            if (index0 > 0) output.append(',')
            item0.writeJson(output, localOrdinals)
        }
        output.append(']')
        output.append('}')
    }
}

data class BirVariable(
    val binding: BirLocalBinding,
    val type: TypeNode,
    val name: String? = null,
    val init: BirField<BirExpression> = BirField.Absent,
    val joinNullBranch: Boolean? = null,
    val outer: Boolean? = null,
    val sourceLocal: BirSourceLocal? = null
) : BirStatement() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"var\"")
        output.append(",\"binding\":")
        output.append(localOrdinals.ordinal(binding))
        name?.let { value ->
            output.append(",\"name\":")
            TypeNodeJson.writeString(value, output)
        }
        output.append(",\"type\":")
        type.writeJson(output, localOrdinals)
        when (val present = init) {
            BirField.Absent -> {}
            BirField.Null -> {
                output.append(",\"init\":")
                output.append("null")
            }
            is BirField.Value -> {
                output.append(",\"init\":")
                present.value.writeJson(output, localOrdinals)
            }
        }
        joinNullBranch?.let { value ->
            output.append(",\"joinNullBranch\":")
            output.append(value)
        }
        outer?.let { value ->
            output.append(",\"outer\":")
            output.append(value)
        }
        sourceLocal?.let { value ->
            output.append(",\"sourceLocal\":")
            value.writeJson(output, localOrdinals)
        }
        output.append('}')
    }
}

data class BirLocal(
    val binding: BirLocalBinding,
    val outer: Boolean? = null,
    val sty: TypeNode? = null
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"local\"")
        output.append(",\"binding\":")
        output.append(localOrdinals.ordinal(binding))
        outer?.let { value ->
            output.append(",\"outer\":")
            output.append(value)
        }
        sty?.let { value ->
            output.append(",\"sty\":")
            value.writeJson(output, localOrdinals)
        }
        output.append('}')
    }
}

data class BirThis(
    val sty: TypeNode? = null
) : BirExpression() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"this\"")
        sty?.let { value ->
            output.append(",\"sty\":")
            value.writeJson(output, localOrdinals)
        }
        output.append('}')
    }
}

data class BirSourcePoint(
    val span: BirSourceSpan? = null,
    val scope: BirSourceScope? = null
) : BirStatement() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"sourcePoint\"")
        span?.let { value ->
            output.append(",\"span\":")
            value.writeJson(output, localOrdinals)
        }
        scope?.let { value ->
            output.append(",\"scope\":")
            value.writeJson(output, localOrdinals)
        }
        output.append('}')
    }
}

data class BirBreak(
    val label: String?
) : BirStatement() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"break\"")
        output.append(",\"label\":")
        if (label == null) output.append("null")
        else {
            TypeNodeJson.writeString(label, output)
        }
        output.append('}')
    }
}

data class BirContinue(
    val label: String?
) : BirStatement() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"continue\"")
        output.append(",\"label\":")
        if (label == null) output.append("null")
        else {
            TypeNodeJson.writeString(label, output)
        }
        output.append('}')
    }
}

data class BirGoto(
    val id: Int
) : BirStatement() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"goto\"")
        output.append(",\"id\":")
        output.append(id)
        output.append('}')
    }
}

data class BirLabel(
    val id: Int
) : BirStatement() {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{\"k\":\"label\"")
        output.append(",\"id\":")
        output.append(id)
        output.append('}')
    }
}

data class BirSourceLocal(
    val id: String,
    val sourceName: String,
    val scopeId: String? = null
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"id\":")
        TypeNodeJson.writeString(id, output)
        if (hasField) output.append(','); hasField = true; output.append("\"sourceName\":")
        TypeNodeJson.writeString(sourceName, output)
        scopeId?.let { value ->
            if (hasField) output.append(','); hasField = true; output.append("\"scopeId\":")
            TypeNodeJson.writeString(value, output)
        }
        output.append('}')
    }
}

data class BirSourceScope(
    val id: String,
    val enter: Boolean
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"id\":")
        TypeNodeJson.writeString(id, output)
        if (hasField) output.append(','); hasField = true; output.append("\"enter\":")
        output.append(enter)
        output.append('}')
    }
}

data class BirSourceSpan(
    val f: String,
    val l: Int,
    val c: Int,
    val el: Int,
    val ec: Int
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"f\":")
        TypeNodeJson.writeString(f, output)
        if (hasField) output.append(','); hasField = true; output.append("\"l\":")
        output.append(l)
        if (hasField) output.append(','); hasField = true; output.append("\"c\":")
        output.append(c)
        if (hasField) output.append(','); hasField = true; output.append("\"el\":")
        output.append(el)
        if (hasField) output.append(','); hasField = true; output.append("\"ec\":")
        output.append(ec)
        output.append('}')
    }
}

data class BirLexicalBinder(
    val owner: TypeNode,
    val identity: String,
    val index: Int
) : BirValue {
    override fun writeJson(output: StringBuilder) = writeJson(output, BirLocalBindingOrdinals())
    override fun writeJson(output: StringBuilder, localOrdinals: BirLocalBindingOrdinals) {
        output.append("{")
        var hasField = false
        if (hasField) output.append(','); hasField = true; output.append("\"owner\":")
        owner.writeJson(output, localOrdinals)
        if (hasField) output.append(','); hasField = true; output.append("\"identity\":")
        TypeNodeJson.writeString(identity, output)
        if (hasField) output.append(','); hasField = true; output.append("\"index\":")
        output.append(index)
        output.append('}')
    }
}
