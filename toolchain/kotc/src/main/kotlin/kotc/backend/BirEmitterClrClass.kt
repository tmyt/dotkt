package kotc.backend

import org.jetbrains.kotlin.cli.common.messages.CompilerMessageSeverity
import org.jetbrains.kotlin.descriptors.ClassKind
import org.jetbrains.kotlin.descriptors.Modality
import org.jetbrains.kotlin.ir.IrElement
import org.jetbrains.kotlin.ir.declarations.IrClass
import org.jetbrains.kotlin.ir.declarations.IrDeclarationOrigin
import org.jetbrains.kotlin.ir.declarations.IrFile
import org.jetbrains.kotlin.ir.declarations.IrProperty
import org.jetbrains.kotlin.ir.declarations.IrSimpleFunction
import org.jetbrains.kotlin.ir.declarations.IrTypeParameter
import org.jetbrains.kotlin.ir.expressions.IrConstructorCall
import org.jetbrains.kotlin.ir.expressions.IrGetValue
import org.jetbrains.kotlin.ir.expressions.IrStatementOrigin
import org.jetbrains.kotlin.ir.types.IrSimpleType
import org.jetbrains.kotlin.ir.types.IrType
import org.jetbrains.kotlin.ir.types.IrTypeProjection
import org.jetbrains.kotlin.ir.types.classFqName
import org.jetbrains.kotlin.ir.types.classifierOrNull
import org.jetbrains.kotlin.ir.types.isMarkedNullable
import org.jetbrains.kotlin.ir.util.primaryConstructor
import org.jetbrains.kotlin.ir.visitors.IrVisitorVoid
import org.jetbrains.kotlin.ir.visitors.acceptChildrenVoid
import org.jetbrains.kotlin.ir.visitors.acceptVoid
import org.jetbrains.kotlin.types.Variance

internal fun IrConstructorCall.isClrClassAnnotation(): Boolean =
	type.classFqName?.asString() == "kotlin.clr.ClrClass"

internal fun IrClass.declaresClrClassAbi(): Boolean = annotations.any { it.isClrClassAnnotation() }

internal fun BirEmitter.validateClrClassDeclarations(file: IrFile) {
	file.acceptVoid(object : IrVisitorVoid() {
		override fun visitElement(element: IrElement) { element.acceptChildrenVoid(this) }
		override fun visitClass(declaration: IrClass) {
			if (declaration.declaresClrClassAbi()) validateClrClassDeclaration(declaration)
			declaration.acceptChildrenVoid(this)
		}
	})
}

private fun BirEmitter.validateClrClassDeclaration(type: IrClass) {
	fun reject(node: IrElement, detail: String) {
		hadError = true
		messageCollector?.report(CompilerMessageSeverity.ERROR,
			"malformed @ClrClass declaration: $detail", locationOf(node))
	}

	if (type.parent !is IrFile || type.kind != ClassKind.CLASS || type.modality != Modality.FINAL ||
		type.isData || type.isValue || visOf(type) != "public") {
		reject(type, "requires a public top-level final class without data or value modifiers")
		return
	}
	if (type.superTypes.any { it.classFqName?.asString() != "kotlin.Any" }) {
		reject(type, "requires an implicit Any base and no interfaces")
	}
	for (parameter in type.typeParameters) {
		if (parameter.variance != Variance.INVARIANT || parameter.superTypes.any {
			it.classFqName?.asString() != "kotlin.Any" || !it.isMarkedNullable()
		}) reject(parameter, "type parameters must be invariant and unconstrained")
	}

	val primary = type.primaryConstructor
	if (primary == null || visOf(primary) != "public") {
		reject(type, "requires a public primary constructor")
		return
	}
	val properties = type.declarations.filterIsInstance<IrProperty>().filterNot { it.isFakeOverride }
	val extra = type.declarations.firstOrNull {
		it !== primary && it !in properties && it !is IrProperty && (it !is IrSimpleFunction || !it.isFakeOverride)
	}
	if (extra != null) reject(extra, "additional declarations and initializers are not allowed")

	val propertyParameters = properties.associateWith {
		(it.backingField?.initializer?.expression as? IrGetValue)
			?.takeIf { read -> read.origin == IrStatementOrigin.INITIALIZE_PROPERTY_FROM_PARAMETER }
			?.symbol?.owner
	}
	if (propertyParameters.values.toSet() != primary.parameters.toSet() || properties.size != primary.parameters.size) {
		reject(primary, "every primary-constructor parameter must declare a property")
	}
	for (parameter in primary.parameters) {
		if (parameter.defaultValue != null || parameter.varargElementType != null)
			reject(parameter, "default arguments and varargs are not allowed")
	}
	for (property in properties) {
		val getter = property.getter
		val setter = property.setter
		if (visOf(property) != "public" || property.isDelegated || isClrField(property) ||
			getter?.origin != IrDeclarationOrigin.DEFAULT_PROPERTY_ACCESSOR ||
			(setter != null && (setter.origin != IrDeclarationOrigin.DEFAULT_PROPERTY_ACCESSOR || visOf(setter) != "public")) ||
			listOfNotNull(getter, setter).any { explicitClrNameValue(it) != null }) {
			reject(property, "properties must have public default accessors and ordinary names")
		}
		property.backingField?.type?.let {
			if (nullableTypeParameter(it)) reject(property, "explicitly nullable type parameters are not supported")
		}
	}
}

private fun nullableTypeParameter(type: IrType): Boolean =
	(type.classifierOrNull?.owner is IrTypeParameter && type.isMarkedNullable()) ||
	(type as? IrSimpleType)?.arguments?.filterIsInstance<IrTypeProjection>()?.any { nullableTypeParameter(it.type) } == true
