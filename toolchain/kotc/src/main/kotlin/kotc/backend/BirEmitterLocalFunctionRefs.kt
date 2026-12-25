package kotc.backend

import kotc.bir.*
import org.jetbrains.kotlin.ir.declarations.IrParameterKind
import org.jetbrains.kotlin.ir.declarations.IrSimpleFunction
import org.jetbrains.kotlin.ir.declarations.IrTypeParameter
import org.jetbrains.kotlin.ir.declarations.IrValueParameter
import org.jetbrains.kotlin.ir.expressions.IrFunctionReference
import org.jetbrains.kotlin.ir.types.IrType
import org.jetbrains.kotlin.ir.types.IrTypeSubstitutor
import org.jetbrains.kotlin.ir.types.defaultType

internal fun BirEmitter.localFunctionBoundArguments(node: IrFunctionReference, fn: IrSimpleFunction) =
	localFunctionOwnParams(fn).mapNotNull { parameter ->
		node.arguments.getOrNull(fn.parameters.indexOf(parameter))?.let { parameter to it }
	}

/** Declaration argument order shared by local declarations and their forwarding references. This is Kotlin
 * vocabulary: lexical captures precede the declaration's dispatch/extension receivers, contexts and regulars. */
internal fun BirEmitter.localFunctionOwnParams(fn: IrSimpleFunction) =
	fn.parameters.filter { it.kind == IrParameterKind.DispatchReceiver } +
		listOfNotNull(extensionReceiverParam(fn)) + fn.parameters.filter { isValueParameter(it) }

internal data class LocalFunctionReferenceFrame(
	val parameterTypes: Map<IrValueParameter, IrType>,
	val typeParams: List<IrTypeParameter>,
)

/** Close the target's own Kotlin type parameters at the reference site before describing an adapter's values.
 * Its free frame belongs to the use site: `U := List<T>` captures T, not the declaration's unrelated U. */
internal fun BirEmitter.localFunctionReferenceFrame(
	node: IrFunctionReference,
	fn: IrSimpleFunction,
	local: BirEmitter.LocalFunctionFact,
): LocalFunctionReferenceFrame {
	val actuals = fn.typeParameters.indices.map { checkNotNull(node.typeArguments.getOrNull(it)) }
	val substitution = IrTypeSubstitutor(fn.typeParameters.map { it.symbol }, actuals, true)
	val params = localFunctionOwnParams(fn).associateWith { substitution.substitute(it.type) }
	val lexical = local.typeParams.filter { it !in fn.typeParameters }.map { it.symbol.defaultType }
	val free = freeTypeParams(local.captures.map { it.type } + params.values +
		listOf(node.type) + actuals + lexical)
	return LocalFunctionReferenceFrame(params, free)
}

/** A local reference binds the target's lexical captures and the receiver values explicitly supplied by FIR.
 * Remaining arguments come from the reference's resolved callable type, not the target's unbound signature.
 * Receiver values are evaluated once at reference creation, independently of the mutable captured cells. */
internal fun BirEmitter.localFunctionRef(
	node: IrFunctionReference,
	fn: IrSimpleFunction,
	local: BirEmitter.LocalFunctionFact,
	funcType: TypeNode.Fn,
): BirExpression {
	val ownParams = localFunctionOwnParams(fn)
	val bound = localFunctionBoundArguments(node, fn)
	val resolvedTypeArgs = if (local.typeParams.isEmpty()) null else localFunctionTypeArgs(local, fn, node.typeArguments)
	if (local.captures.isEmpty() && bound.isEmpty())
		return BirLocalFunctionReference(local.id, funcType, resolvedTypeArgs)

	val frame = localFunctionReferenceFrame(node, fn, local)
	val closureTypeArgs = liftedTypeArguments(frame.typeParams)
	val cname = "dotkt\$${synthScope}\$Closure${closureCounter++}"
	val captureOwner = TypeNode.Fqn(cname, closureTypeArgs)
	val boundNames = bound.indices.map { "dotkt\$bound$it" }
	val capPairs = uniqueCaptureNames(local.captures, boundNames.toMutableSet())
	val boundFields = bound.zip(boundNames).associate { (binding, name) ->
		binding.first to closureCaptureStorage(name, birType(frame.parameterTypes.getValue(binding.first)))
	}
	val physicalTypes = listOfNotNull(funcType.recv) + funcType.params
	val remaining = ownParams.filter { it !in boundFields }
	check(remaining.size == physicalTypes.size) { "local callable reference lost its frontend argument binding" }
	val paramSlots = physicalTypes.indices.map { BirLocalBinding("dotkt\$arg$it") }
	val arguments = remaining.zip(paramSlots).toMap()
	val captureFields = capPairs.map { (decl, name) ->
		closureCaptureStorage(name, captureFieldType(decl))
	}
	val fields = captureFields + bound.map { boundFields.getValue(it.first) }
	val callArgs = captureFields.map { it.readClosureCapture(captureOwner) } + ownParams.map { parameter ->
		boundFields[parameter]?.readClosureCapture(captureOwner)
			?: arguments.getValue(parameter).read()
	}
	val sig = capPairs.map { (decl, _) -> captureFieldType(decl) } + ownParams.map { birType(it.type) }
	val call = BirCallLocal(local.id, callArgs, sig = sig, typeArgs = resolvedTypeArgs)
	val body = if (funcType.ret == TypeNode.Fqn("kotlin.Unit")) BirExpressionStatement(call) else BirReturn(call)
	val params = paramSlots.zip(physicalTypes).map { (binding, type) ->
		binding.lambdaParameter(type)
	}
	// The adapter's values and the call's type arguments now share the same enclosing Kotlin frame. bir2cir alone
	// chooses the closure owner and rebinds those free parameters into its physical declaration.
	val synthClass = BirClosureDefinition(cname, fields, params, funcType.ret, listOf(body),
		typeParams = typeParameterDeclarations(frame.typeParams).takeIf { frame.typeParams.isNotEmpty() }, semanticOwner = activeSemanticOwner ?: fileClass)
	val values = local.captures.map { capValueExpr(it) } + bound.map { expr(it.second) }
	return BirNewClosure(TypeNode.Fqn(cname), values, "invoke", funcType, synthClass, typeArgs = closureTypeArgs)
}
