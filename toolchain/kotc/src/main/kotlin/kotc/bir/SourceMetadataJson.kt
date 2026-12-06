// Generated from docs/kotlin-typealias.schema.json; run scripts/generate-ir-model.py.
package kotc.bir

internal object SourceMetadataJson {
    fun encode(value: SourceTypeAlias): String = buildString { write(value, this) }
    fun write(value: SourceTypeAlias, output: StringBuilder) = writeSourceTypeAlias(value, output)
    fun write(value: SourceCallable, output: StringBuilder) = writeSourceCallable(value, output)
    fun write(value: SourceDeclarationAnnotations, output: StringBuilder) = writeSourceDeclarationAnnotations(value, output)

    private fun writeSourceTypeAlias(value: SourceTypeAlias, sb: StringBuilder) {
        sb.append('{')
        sb.append("\"packageName\":")
        TypeNodeJson.writeString(value.packageName, sb)
        sb.append(",\"ownerPath\":")
        sb.append('[')
        value.ownerPath.forEachIndexed { index, item ->
            if (index > 0) sb.append(',')
            TypeNodeJson.writeString(item, sb)
        }
        sb.append(']')
        sb.append(",\"name\":")
        TypeNodeJson.writeString(value.name, sb)
        sb.append(",\"visibility\":")
        TypeNodeJson.writeString(value.visibility, sb)
        sb.append(",\"typeParameters\":")
        sb.append('[')
        value.typeParameters.forEachIndexed { index, item ->
            if (index > 0) sb.append(',')
            writeSourceTypeParameter(item, sb)
        }
        sb.append(']')
        sb.append(",\"underlyingType\":")
        writeSourceType(value.underlyingType, sb)
        sb.append(",\"expandedType\":")
        writeSourceType(value.expandedType, sb)
        sb.append(",\"annotations\":")
        sb.append('[')
        value.annotations.forEachIndexed { index, item ->
            if (index > 0) sb.append(',')
            writeSourceAnnotation(item, sb)
        }
        sb.append(']')
        sb.append('}')
    }

    private fun writeSourceDeclarationAnnotations(value: SourceDeclarationAnnotations, sb: StringBuilder) {
        sb.append('{')
        sb.append("\"sites\":")
        sb.append('[')
        value.sites.forEachIndexed { index, item ->
            if (index > 0) sb.append(',')
            writeSourceAnnotationSite(item, sb)
        }
        sb.append(']')
        value.classifier?.let { child ->
            sb.append(",\"classifier\":")
            writeSourceClassifier(child, sb)
        }
        value.declarationId?.let { child ->
            sb.append(",\"declarationId\":")
            TypeNodeJson.writeString(child, sb)
        }
        value.fieldProperty?.let { child ->
            sb.append(",\"fieldProperty\":")
            writeSourceClassifier(child, sb)
        }
        value.annotationDependencyVisibility?.let { child ->
            sb.append(",\"annotationDependencyVisibility\":")
            TypeNodeJson.writeString(child, sb)
        }
        sb.append('}')
    }

    private fun writeSourceAnnotationSite(value: SourceAnnotationSite, sb: StringBuilder) {
        sb.append('{')
        sb.append("\"site\":")
        TypeNodeJson.writeString(value.site, sb)
        sb.append(",\"annotations\":")
        sb.append('[')
        value.annotations.forEachIndexed { index, item ->
            if (index > 0) sb.append(',')
            writeSourceAnnotation(item, sb)
        }
        sb.append(']')
        value.index?.let { child ->
            sb.append(",\"index\":")
            sb.append(child)
        }
        value.name?.let { child ->
            sb.append(",\"name\":")
            TypeNodeJson.writeString(child, sb)
        }
        value.nativeOrder?.let { child ->
            sb.append(",\"nativeOrder\":")
            sb.append('[')
            child.forEachIndexed { index, item ->
                if (index > 0) sb.append(',')
                sb.append(item)
            }
            sb.append(']')
        }
        value.nativeField?.let { child ->
            sb.append(",\"nativeField\":")
            TypeNodeJson.writeString(child, sb)
        }
        value.nativeExternal?.let { child ->
            sb.append(",\"nativeExternal\":")
            sb.append('[')
            child.forEachIndexed { index, item ->
                if (index > 0) sb.append(',')
                writeSourceExternalAnnotationRow(item, sb)
            }
            sb.append(']')
        }
        value.nativeArgumentOrders?.let { child ->
            sb.append(",\"nativeArgumentOrders\":")
            sb.append('[')
            child.forEachIndexed { index, item ->
                if (index > 0) sb.append(',')
                writeSourceAnnotationArgumentOrder(item, sb)
            }
            sb.append(']')
        }
        sb.append('}')
    }

    private fun writeSourceAnnotationArgumentOrder(value: SourceAnnotationArgumentOrder, sb: StringBuilder) {
        sb.append('{')
        sb.append("\"position\":")
        sb.append(value.position)
        sb.append(",\"indices\":")
        sb.append('[')
        value.indices.forEachIndexed { index, item ->
            if (index > 0) sb.append(',')
            sb.append(item)
        }
        sb.append(']')
        sb.append('}')
    }

    private fun writeSourceExternalAnnotationRow(value: SourceExternalAnnotationRow, sb: StringBuilder) {
        sb.append('{')
        sb.append("\"assembly\":")
        TypeNodeJson.writeString(value.assembly, sb)
        sb.append(",\"type\":")
        TypeNodeJson.writeString(value.type, sb)
        sb.append(",\"occurrence\":")
        sb.append(value.occurrence)
        value.pseudoParameterless?.let { child ->
            sb.append(",\"pseudoParameterless\":")
            sb.append(child)
        }
        value.pseudoArgumentOrder?.let { child ->
            sb.append(",\"pseudoArgumentOrder\":")
            sb.append('[')
            child.forEachIndexed { index, item ->
                if (index > 0) sb.append(',')
                TypeNodeJson.writeString(item, sb)
            }
            sb.append(']')
        }
        value.pseudoResidualArgument?.let { child ->
            sb.append(",\"pseudoResidualArgument\":")
            writeSourceAnnotationArgument(child, sb)
        }
        sb.append('}')
    }

    private fun writeSourceCallable(value: SourceCallable, sb: StringBuilder) {
        sb.append('{')
        sb.append("\"declarationId\":")
        TypeNodeJson.writeString(value.declarationId, sb)
        sb.append(",\"name\":")
        TypeNodeJson.writeString(value.name, sb)
        sb.append(",\"flags\":")
        sb.append(value.flags)
        sb.append(",\"typeParameters\":")
        sb.append('[')
        value.typeParameters.forEachIndexed { index, item ->
            if (index > 0) sb.append(',')
            writeSourceTypeParameter(item, sb)
        }
        sb.append(']')
        sb.append(",\"reifiedParameters\":")
        sb.append('[')
        value.reifiedParameters.forEachIndexed { index, item ->
            if (index > 0) sb.append(',')
            sb.append(item)
        }
        sb.append(']')
        sb.append(",\"contextParameters\":")
        sb.append('[')
        value.contextParameters.forEachIndexed { index, item ->
            if (index > 0) sb.append(',')
            writeSourceValueParameter(item, sb)
        }
        sb.append(']')
        sb.append(",\"valueParameters\":")
        sb.append('[')
        value.valueParameters.forEachIndexed { index, item ->
            if (index > 0) sb.append(',')
            writeSourceValueParameter(item, sb)
        }
        sb.append(']')
        sb.append(",\"returnType\":")
        writeSourceType(value.returnType, sb)
        value.receiverType?.let { child ->
            sb.append(",\"receiverType\":")
            writeSourceType(child, sb)
        }
        value.propertyAccessors?.let { child ->
            sb.append(",\"propertyAccessors\":")
            writeSourcePropertyAccessors(child, sb)
        }
        sb.append('}')
    }

    private fun writeSourcePropertyAccessors(value: SourcePropertyAccessors, sb: StringBuilder) {
        sb.append('{')
        var needsComma = false
        value.getterFlags?.let { child ->
            needsComma = true
            sb.append("\"getterFlags\":")
            sb.append(child)
        }
        value.setterFlags?.let { child ->
            if (needsComma) sb.append(',')
            needsComma = true
            sb.append("\"setterFlags\":")
            sb.append(child)
        }
        value.setterParameter?.let { child ->
            if (needsComma) sb.append(',')
            sb.append("\"setterParameter\":")
            writeSourceValueParameter(child, sb)
        }
        sb.append('}')
    }

    private fun writeSourceValueParameter(value: SourceValueParameter, sb: StringBuilder) {
        sb.append('{')
        sb.append("\"name\":")
        TypeNodeJson.writeString(value.name, sb)
        sb.append(",\"flags\":")
        sb.append(value.flags)
        sb.append(",\"type\":")
        writeSourceType(value.type, sb)
        value.varargElementType?.let { child ->
            sb.append(",\"varargElementType\":")
            writeSourceType(child, sb)
        }
        sb.append('}')
    }

    private fun writeSourceClassifier(value: SourceClassifier, sb: StringBuilder) {
        sb.append('{')
        sb.append("\"packageName\":")
        TypeNodeJson.writeString(value.packageName, sb)
        sb.append(",\"ownerPath\":")
        sb.append('[')
        value.ownerPath.forEachIndexed { index, item ->
            if (index > 0) sb.append(',')
            TypeNodeJson.writeString(item, sb)
        }
        sb.append(']')
        sb.append(",\"name\":")
        TypeNodeJson.writeString(value.name, sb)
        value.declaringAssembly?.let { child ->
            sb.append(",\"declaringAssembly\":")
            TypeNodeJson.writeString(child, sb)
        }
        sb.append('}')
    }

    private fun writeSourceTypeParameter(value: SourceTypeParameter, sb: StringBuilder) {
        sb.append('{')
        sb.append("\"id\":")
        sb.append(value.id)
        sb.append(",\"name\":")
        TypeNodeJson.writeString(value.name, sb)
        sb.append(",\"variance\":")
        TypeNodeJson.writeString(value.variance, sb)
        sb.append(",\"bounds\":")
        sb.append('[')
        value.bounds.forEachIndexed { index, item ->
            if (index > 0) sb.append(',')
            writeSourceType(item, sb)
        }
        sb.append(']')
        sb.append(",\"annotations\":")
        sb.append('[')
        value.annotations.forEachIndexed { index, item ->
            if (index > 0) sb.append(',')
            writeSourceAnnotation(item, sb)
        }
        sb.append(']')
        sb.append('}')
    }

    private fun writeSourceType(value: SourceType, sb: StringBuilder) {
        when (value) {
            is SourceType.ClassType -> {
                sb.append('{')
                sb.append("\"kind\":")
                sb.append("\"class\"")
                sb.append(",\"classifier\":")
                writeSourceClassifier(value.classifier, sb)
                sb.append(",\"nullable\":")
                sb.append(value.nullable)
                sb.append(",\"suspend\":")
                sb.append(value.suspend)
                sb.append(",\"definitelyNotNull\":")
                sb.append(value.definitelyNotNull)
                sb.append(",\"arguments\":")
                sb.append('[')
                value.arguments.forEachIndexed { index, item ->
                    if (index > 0) sb.append(',')
                    writeSourceTypeArgument(item, sb)
                }
                sb.append(']')
                sb.append(",\"annotations\":")
                sb.append('[')
                value.annotations.forEachIndexed { index, item ->
                    if (index > 0) sb.append(',')
                    writeSourceAnnotation(item, sb)
                }
                sb.append(']')
                value.outerType?.let { child ->
                    sb.append(",\"outerType\":")
                    writeSourceType(child, sb)
                }
                value.abbreviatedType?.let { child ->
                    sb.append(",\"abbreviatedType\":")
                    writeSourceType(child, sb)
                }
                value.flexibleUpperBound?.let { child ->
                    sb.append(",\"flexibleUpperBound\":")
                    writeSourceType(child, sb)
                }
                value.flexibleCapabilities?.let { child ->
                    sb.append(",\"flexibleCapabilities\":")
                    TypeNodeJson.writeString(child, sb)
                }
                sb.append('}')
            }
            is SourceType.AliasType -> {
                sb.append('{')
                sb.append("\"kind\":")
                sb.append("\"alias\"")
                sb.append(",\"classifier\":")
                writeSourceClassifier(value.classifier, sb)
                sb.append(",\"nullable\":")
                sb.append(value.nullable)
                sb.append(",\"suspend\":")
                sb.append(value.suspend)
                sb.append(",\"definitelyNotNull\":")
                sb.append(value.definitelyNotNull)
                sb.append(",\"arguments\":")
                sb.append('[')
                value.arguments.forEachIndexed { index, item ->
                    if (index > 0) sb.append(',')
                    writeSourceTypeArgument(item, sb)
                }
                sb.append(']')
                sb.append(",\"annotations\":")
                sb.append('[')
                value.annotations.forEachIndexed { index, item ->
                    if (index > 0) sb.append(',')
                    writeSourceAnnotation(item, sb)
                }
                sb.append(']')
                value.outerType?.let { child ->
                    sb.append(",\"outerType\":")
                    writeSourceType(child, sb)
                }
                value.abbreviatedType?.let { child ->
                    sb.append(",\"abbreviatedType\":")
                    writeSourceType(child, sb)
                }
                value.flexibleUpperBound?.let { child ->
                    sb.append(",\"flexibleUpperBound\":")
                    writeSourceType(child, sb)
                }
                value.flexibleCapabilities?.let { child ->
                    sb.append(",\"flexibleCapabilities\":")
                    TypeNodeJson.writeString(child, sb)
                }
                sb.append('}')
            }
            is SourceType.ParameterType -> {
                sb.append('{')
                sb.append("\"kind\":")
                sb.append("\"parameter\"")
                sb.append(",\"id\":")
                sb.append(value.id)
                sb.append(",\"nullable\":")
                sb.append(value.nullable)
                sb.append(",\"suspend\":")
                sb.append(value.suspend)
                sb.append(",\"definitelyNotNull\":")
                sb.append(value.definitelyNotNull)
                sb.append(",\"arguments\":")
                sb.append('[')
                value.arguments.forEachIndexed { index, item ->
                    if (index > 0) sb.append(',')
                    writeSourceTypeArgument(item, sb)
                }
                sb.append(']')
                sb.append(",\"annotations\":")
                sb.append('[')
                value.annotations.forEachIndexed { index, item ->
                    if (index > 0) sb.append(',')
                    writeSourceAnnotation(item, sb)
                }
                sb.append(']')
                value.outerType?.let { child ->
                    sb.append(",\"outerType\":")
                    writeSourceType(child, sb)
                }
                value.abbreviatedType?.let { child ->
                    sb.append(",\"abbreviatedType\":")
                    writeSourceType(child, sb)
                }
                value.flexibleUpperBound?.let { child ->
                    sb.append(",\"flexibleUpperBound\":")
                    writeSourceType(child, sb)
                }
                value.flexibleCapabilities?.let { child ->
                    sb.append(",\"flexibleCapabilities\":")
                    TypeNodeJson.writeString(child, sb)
                }
                sb.append('}')
            }
        }
    }

    private fun writeSourceTypeArgument(value: SourceTypeArgument, sb: StringBuilder) {
        when (value) {
            is SourceTypeArgument.InvArgument -> {
                sb.append('{')
                sb.append("\"variance\":")
                sb.append("\"inv\"")
                sb.append(",\"type\":")
                writeSourceType(value.type, sb)
                sb.append('}')
            }
            is SourceTypeArgument.InArgument -> {
                sb.append('{')
                sb.append("\"variance\":")
                sb.append("\"in\"")
                sb.append(",\"type\":")
                writeSourceType(value.type, sb)
                sb.append('}')
            }
            is SourceTypeArgument.OutArgument -> {
                sb.append('{')
                sb.append("\"variance\":")
                sb.append("\"out\"")
                sb.append(",\"type\":")
                writeSourceType(value.type, sb)
                sb.append('}')
            }
            SourceTypeArgument.StarArgument -> {
                sb.append('{')
                sb.append("\"variance\":")
                sb.append("\"star\"")
                sb.append('}')
            }
        }
    }

    private fun writeSourceAnnotation(value: SourceAnnotation, sb: StringBuilder) {
        sb.append('{')
        sb.append("\"classifier\":")
        writeSourceClassifier(value.classifier, sb)
        sb.append(",\"arguments\":")
        sb.append('[')
        value.arguments.forEachIndexed { index, item ->
            if (index > 0) sb.append(',')
            writeSourceAnnotationArgument(item, sb)
        }
        sb.append(']')
        sb.append('}')
    }

    private fun writeSourceAnnotationArgument(value: SourceAnnotationArgument, sb: StringBuilder) {
        sb.append('{')
        sb.append("\"name\":")
        TypeNodeJson.writeString(value.name, sb)
        sb.append(",\"value\":")
        writeSourceAnnotationValue(value.value, sb)
        sb.append('}')
    }

    private fun writeSourceAnnotationValue(value: SourceAnnotationValue, sb: StringBuilder) {
        when (value) {
            is SourceAnnotationValue.ByteValue -> {
                sb.append('{')
                sb.append("\"unsigned\":")
                sb.append(value.unsigned)
                sb.append(",\"kind\":")
                sb.append("\"byte\"")
                sb.append(",\"value\":")
                sb.append(value.value)
                sb.append('}')
            }
            is SourceAnnotationValue.CharValue -> {
                sb.append('{')
                sb.append("\"unsigned\":")
                sb.append(value.unsigned)
                sb.append(",\"kind\":")
                sb.append("\"char\"")
                sb.append(",\"value\":")
                sb.append(value.value)
                sb.append('}')
            }
            is SourceAnnotationValue.ShortValue -> {
                sb.append('{')
                sb.append("\"unsigned\":")
                sb.append(value.unsigned)
                sb.append(",\"kind\":")
                sb.append("\"short\"")
                sb.append(",\"value\":")
                sb.append(value.value)
                sb.append('}')
            }
            is SourceAnnotationValue.IntValue -> {
                sb.append('{')
                sb.append("\"unsigned\":")
                sb.append(value.unsigned)
                sb.append(",\"kind\":")
                sb.append("\"int\"")
                sb.append(",\"value\":")
                sb.append(value.value)
                sb.append('}')
            }
            is SourceAnnotationValue.LongValue -> {
                sb.append('{')
                sb.append("\"unsigned\":")
                sb.append(value.unsigned)
                sb.append(",\"kind\":")
                sb.append("\"long\"")
                sb.append(",\"value\":")
                sb.append(value.value)
                sb.append('}')
            }
            is SourceAnnotationValue.BooleanValue -> {
                sb.append('{')
                sb.append("\"unsigned\":")
                sb.append(value.unsigned)
                sb.append(",\"kind\":")
                sb.append("\"boolean\"")
                sb.append(",\"value\":")
                sb.append(value.value)
                sb.append('}')
            }
            is SourceAnnotationValue.StringValue -> {
                sb.append('{')
                sb.append("\"unsigned\":")
                sb.append(value.unsigned)
                sb.append(",\"kind\":")
                sb.append("\"string\"")
                sb.append(",\"value\":")
                LiteralText.writeJson(value.value, sb)
                sb.append('}')
            }
            is SourceAnnotationValue.FloatValue -> {
                sb.append('{')
                sb.append("\"unsigned\":")
                sb.append(value.unsigned)
                sb.append(",\"kind\":")
                sb.append("\"float\"")
                sb.append(",\"bits\":")
                sb.append(value.bits)
                sb.append('}')
            }
            is SourceAnnotationValue.DoubleValue -> {
                sb.append('{')
                sb.append("\"unsigned\":")
                sb.append(value.unsigned)
                sb.append(",\"kind\":")
                sb.append("\"double\"")
                sb.append(",\"bits\":")
                sb.append(value.bits)
                sb.append('}')
            }
            is SourceAnnotationValue.ClassValue -> {
                sb.append('{')
                sb.append("\"unsigned\":")
                sb.append(value.unsigned)
                sb.append(",\"kind\":")
                sb.append("\"class\"")
                sb.append(",\"classifier\":")
                writeSourceClassifier(value.classifier, sb)
                sb.append(",\"arrayDimensions\":")
                sb.append(value.arrayDimensions)
                sb.append('}')
            }
            is SourceAnnotationValue.EnumValue -> {
                sb.append('{')
                sb.append("\"unsigned\":")
                sb.append(value.unsigned)
                sb.append(",\"kind\":")
                sb.append("\"enum\"")
                sb.append(",\"classifier\":")
                writeSourceClassifier(value.classifier, sb)
                sb.append(",\"name\":")
                TypeNodeJson.writeString(value.name, sb)
                sb.append('}')
            }
            is SourceAnnotationValue.AnnotationValue -> {
                sb.append('{')
                sb.append("\"unsigned\":")
                sb.append(value.unsigned)
                sb.append(",\"kind\":")
                sb.append("\"annotation\"")
                sb.append(",\"value\":")
                writeSourceAnnotation(value.value, sb)
                sb.append('}')
            }
            is SourceAnnotationValue.ArrayValue -> {
                sb.append('{')
                sb.append("\"unsigned\":")
                sb.append(value.unsigned)
                sb.append(",\"kind\":")
                sb.append("\"array\"")
                sb.append(",\"value\":")
                sb.append('[')
                value.value.forEachIndexed { index, item ->
                    if (index > 0) sb.append(',')
                    writeSourceAnnotationValue(item, sb)
                }
                sb.append(']')
                sb.append('}')
            }
        }
    }

}
