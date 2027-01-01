@file:OptIn(org.jetbrains.kotlin.ir.symbols.UnsafeDuringIrConstructionAPI::class)

package kotc.backend

import java.io.ByteArrayOutputStream
import java.io.DataOutputStream
import java.security.MessageDigest
import kotc.bir.TypeNode
import kotc.pipeline.ClrKlibScopeCodec
import org.jetbrains.kotlin.ir.declarations.IrClass
import org.jetbrains.kotlin.ir.declarations.IrConstructor
import org.jetbrains.kotlin.ir.declarations.IrFile
import org.jetbrains.kotlin.ir.declarations.IrFunction
import org.jetbrains.kotlin.ir.declarations.IrPackageFragment
import org.jetbrains.kotlin.ir.declarations.IrParameterKind
import org.jetbrains.kotlin.ir.declarations.IrSimpleFunction
import org.jetbrains.kotlin.ir.util.classId
import org.jetbrains.kotlin.ir.util.defaultType
import org.jetbrains.kotlin.ir.util.isAnonymousObject
import org.jetbrains.kotlin.ir.util.isLocal
import org.jetbrains.kotlin.types.Variance

// A key is written in the selected declaration's frame, never the caller's
// substitutions or the order in which BIR declarations happened to be emitted.
internal fun BirEmitter.sourceCallableKey(fn: IrFunction, module: String?, companionReceiver: TypeNode?): String {
	val key = CallableKeyWriter(module ?: ClrKlibScopeCodec.STDLIB_AUTHORITY)
	key.text("dotkt-declaration-v1")
	key.optionalText(module)
	when (val parent = fn.parent) {
		is IrClass -> {
			val classifier = if (parent.isLocal || parent.isAnonymousObject || parent in anonNames) null
				else selectedClassifierIdentity(parent)?.logical ?: parent.classId
			if (classifier == null) {
				key.tag(3)
				key.text(typeName(parent)) // Existing lexical allocation, not a portable classifier path.
			} else {
				key.tag(2)
				key.path(classifier.packageFqName.asString(), classifier.relativeClassName.pathSegments().map { it.asString() })
			}
		}
		is IrPackageFragment -> {
			// Only private top-level callables can share one signature in distinct source files.
			val file = (parent as? IrFile)?.takeIf { visOf(fn) == "private" }
			key.tag(if (file == null) 0 else 1)
			key.text(parent.packageFqName.asString())
			file?.let { key.text(it.fileEntry.name) }
		}
		else -> {
			key.tag(3)
			key.text(semanticOwnerName(fn))
		}
	}
	val accessor = (fn as? IrSimpleFunction)?.correspondingPropertySymbol?.owner
	key.tag(when {
		fn is IrConstructor -> 1
		accessor?.getter === fn -> 2
		accessor?.setter === fn -> 3
		else -> 0
	})
	key.text(fn.name.asString())
	key.flag(fn is IrSimpleFunction && fn.isSuspend)

	// FIR2IR removes the receiver of a companion extension. Its captured
	// association is still part of the selected declaration.
	key.optionalType(companionReceiver)
	key.count(typeArgSubst.values.count { it is TypeNode.Tv && it.scope == "type" })
	key.count(fn.typeParameters.size)
	for (parameter in fn.typeParameters) {
		// The position in this list is the method binder. Its source name is
		// not an overload discriminator; occurrences already carry a frame and slot.
		key.flag(parameter.isReified)
		key.tag(when (parameter.variance) {
			Variance.INVARIANT -> 0
			Variance.IN_VARIANCE -> 1
			Variance.OUT_VARIANCE -> 2
		})
		key.types(declaredTypeParameterBounds(parameter))
	}
	key.count(fn.parameters.size)
	for (parameter in fn.parameters) {
		key.tag(when (parameter.kind) {
			IrParameterKind.DispatchReceiver -> 0
			IrParameterKind.ExtensionReceiver -> 1
			IrParameterKind.Context -> 2
			// birValueParameterType removes the implicit 'out' of vararg.
			// Keep its source role distinct from an authored array slot.
			IrParameterKind.Regular -> if (parameter.varargElementType == null) 3 else 4
		})
		// FIR2IR can retain the ancestor's dispatch type on an inherited
		// abstract obligation. Its selected declaring class owns this receiver.
		key.type(if (parameter.kind == IrParameterKind.DispatchReceiver && ownsInheritedAbstractDeclaration(fn))
			birType((fn.parent as IrClass).defaultType) else birValueParameterType(parameter))
	}
	key.type(birType(fn.returnType))
	return key.finish()
}

// Fixed tags, 32-bit big-endian counts, and byte-counted UTF-8 strings. This
// grammar describes the selected semantic shapes, not their BIR JSON transport.
private class CallableKeyWriter(private val authority: String) {
	private val buffer = ByteArrayOutputStream()
	private val output = DataOutputStream(buffer)

	fun tag(value: Int) = output.writeByte(value)
	fun count(value: Int) = output.writeInt(value)
	fun flag(value: Boolean) = tag(if (value) 1 else 0)
	fun text(value: String) {
		val bytes = value.toByteArray(Charsets.UTF_8)
		count(bytes.size)
		output.write(bytes)
	}
	fun optionalText(value: String?) { flag(value != null); value?.let(::text) }
	fun optionalType(value: TypeNode?) { flag(value != null); value?.let(::type) }
	fun types(values: List<TypeNode>) { count(values.size); values.forEach(::type) }
	fun path(packageName: String, classNames: List<String>) {
		text(packageName)
		count(classNames.size)
		classNames.forEach(::text)
	}
	fun type(value: TypeNode) {
		when (value) {
			is TypeNode.Fqn -> {
				tag(1)
				val kotlinScope = value.kotlinAssembly?.takeUnless { it == authority }
				optionalText(kotlinScope)
				optionalText(value.assembly)
				val classifier = value.classifier
				// An exact foreign CLR spelling is part of that selected reference,
				// not a replacement for a Kotlin declaration's logical path.
				if (value.assembly != null || classifier == null) {
					tag(0)
					text(value.name)
				} else {
					tag(1)
					path(classifier.packageName, classifier.ownerPath + classifier.name)
				}
				types(value.args.orEmpty())
			}
			is TypeNode.Tv -> {
				tag(2)
				tag(when (value.scope) {
					"type" -> 0
					"method" -> 1
					else -> error("Unknown source binder frame '${value.scope}'")
				})
				count(value.i)
				flag(value.definitelyNotNull == true)
			}
			TypeNode.Star -> tag(3)
			is TypeNode.Projection -> {
				tag(4)
				tag(when (value.variance) {
					"in" -> 0
					"out" -> 1
					else -> error("Unknown source projection '${value.variance}'")
				})
				type(value.of)
			}
			is TypeNode.Fn -> {
				tag(5)
				flag(value.suspend)
				flag(value.reflective == true)
				optionalType(value.recv)
				types(value.params)
				type(value.ret)
			}
			is TypeNode.Nullable -> { tag(6); type(value.of) }
			is TypeNode.Oblivious -> { tag(7); type(value.of) }
			is TypeNode.Array -> { tag(8); type(value.elem) }
			is TypeNode.ByRef -> { tag(9); type(value.of) }
		}
	}

	fun finish(): String = "dotkt-declaration-v1:" +
		MessageDigest.getInstance("SHA-256").digest(buffer.toByteArray()).toHexString()
}
